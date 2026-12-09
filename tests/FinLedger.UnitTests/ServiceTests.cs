using FinLedger.Application;
using FinLedger.Domain;
using FinLedger.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FinLedger.UnitTests;

/// <summary>Runs services against a real (in-memory) SQLite database so constraints and converters are exercised.</summary>
public sealed class SqliteFixture : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public SqliteFixture()
    {
        _connection.Open();
        using var db = CreateContext();
        db.Database.EnsureCreated();
    }

    public FakeClock Clock { get; } = new(new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero));

    public AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);

    public async Task<Invoice> SeedInvoiceAsync(decimal amount = 1_000, decimal fee = 25)
    {
        await using var db = CreateContext();
        var account = new Account("Acme", "ap@acme.example", "USD", Clock.GetUtcNow());
        var invoice = new Invoice(account.Id, $"INV-{Guid.NewGuid():N}"[..12], amount, fee, new DateOnly(2026, 2, 1), Clock.GetUtcNow());
        db.AddRange(account, invoice);
        await db.SaveChangesAsync();
        return invoice;
    }

    public void Dispose() => _connection.Dispose();
}

public sealed class FakeClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

public class PaymentServiceTests : IDisposable
{
    private readonly SqliteFixture _fx = new();

    [Fact]
    public async Task Records_payment_and_writes_outbox_event_in_the_same_transaction()
    {
        var invoice = await _fx.SeedInvoiceAsync();
        await using var db = _fx.CreateContext();

        var result = await new PaymentService(db, _fx.Clock)
            .RecordAsync(invoice.Id, "key-1", new RecordPaymentRequest(400, "BANK-1"), default);

        Assert.False(result.Replayed);
        Assert.Equal(625, result.Invoice.Balance);
        Assert.Equal(InvoiceStatus.PartiallyPaid, result.Invoice.Status);

        await using var check = _fx.CreateContext();
        var evt = Assert.Single(check.OutboxMessages);
        Assert.Equal(OutboxEventTypes.PaymentRecorded, evt.Type);
        Assert.Contains("BANK-1", evt.Payload);
    }

    [Fact]
    public async Task Retrying_with_the_same_idempotency_key_does_not_charge_twice()
    {
        var invoice = await _fx.SeedInvoiceAsync();
        var request = new RecordPaymentRequest(400, null);

        await using (var db = _fx.CreateContext())
            await new PaymentService(db, _fx.Clock).RecordAsync(invoice.Id, "key-1", request, default);

        RecordPaymentResult replay;
        await using (var db = _fx.CreateContext())
            replay = await new PaymentService(db, _fx.Clock).RecordAsync(invoice.Id, "key-1", request, default);

        Assert.True(replay.Replayed);
        await using var check = _fx.CreateContext();
        Assert.Equal(1, await check.Payments.CountAsync());
        Assert.Equal(400, (await check.Invoices.SingleAsync()).AmountPaid);
        Assert.Equal(1, await check.OutboxMessages.CountAsync());
    }

    [Fact]
    public async Task Reusing_a_key_for_a_different_payment_is_a_conflict()
    {
        var invoice = await _fx.SeedInvoiceAsync();
        await using (var db = _fx.CreateContext())
            await new PaymentService(db, _fx.Clock).RecordAsync(invoice.Id, "key-1", new(400, null), default);

        await using var db2 = _fx.CreateContext();
        await Assert.ThrowsAsync<ConflictException>(() =>
            new PaymentService(db2, _fx.Clock).RecordAsync(invoice.Id, "key-1", new(999, null), default));
    }

    [Fact]
    public async Task Concurrent_update_of_the_same_invoice_is_detected()
    {
        var invoice = await _fx.SeedInvoiceAsync();

        // Two requests load the invoice at the same version...
        await using var first = _fx.CreateContext();
        await using var second = _fx.CreateContext();
        var a = await first.Invoices.Include(i => i.Payments).SingleAsync(i => i.Id == invoice.Id);
        var b = await second.Invoices.Include(i => i.Payments).SingleAsync(i => i.Id == invoice.Id);

        // ...both pay the full balance; only the first may win.
        a.ApplyPayment(a.Balance, "key-a", null, _fx.Clock.GetUtcNow());
        b.ApplyPayment(b.Balance, "key-b", null, _fx.Clock.GetUtcNow());
        await first.SaveChangesAsync();

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    [Fact]
    public async Task Validation_reports_every_problem_at_once()
    {
        await using var db = _fx.CreateContext();

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            new PaymentService(db, _fx.Clock).RecordAsync(Guid.NewGuid(), null, new(-1.005m, null), default));

        Assert.Equal(["The Idempotency-Key header is required."], ex.Errors["Idempotency-Key"]);
        Assert.Equal(2, ex.Errors["amount"].Length);
    }

    [Fact]
    public async Task Money_round_trips_through_the_database_exactly()
    {
        var invoice = await _fx.SeedInvoiceAsync(amount: 12_345.67m, fee: 0.01m);

        await using var db = _fx.CreateContext();
        var loaded = await db.Invoices.SingleAsync(i => i.Id == invoice.Id);

        Assert.Equal(12_345.67m, loaded.Amount);
        Assert.Equal(0.01m, loaded.Fee);
    }

    public void Dispose() => _fx.Dispose();
}

public class OutboxProcessorTests : IDisposable
{
    private readonly SqliteFixture _fx = new();

    private OutboxProcessor CreateProcessor(AppDbContext db, params IOutboxHandler[] handlers) =>
        new(db, handlers, _fx.Clock,
            Options.Create(new OutboxOptions { MaxAttempts = 3, BaseRetryDelay = TimeSpan.FromSeconds(10) }),
            NullLogger<OutboxProcessor>.Instance);

    private async Task<Guid> RecordPaymentAsync()
    {
        var invoice = await _fx.SeedInvoiceAsync();
        await using var db = _fx.CreateContext();
        await new PaymentService(db, _fx.Clock).RecordAsync(invoice.Id, Guid.NewGuid().ToString(), new(100, null), default);
        return (await db.OutboxMessages.SingleAsync()).Id;
    }

    [Fact]
    public async Task Delivers_payment_receipt_once_even_if_processed_twice()
    {
        var messageId = await RecordPaymentAsync();

        await using (var db = _fx.CreateContext())
            await CreateProcessor(db, new PaymentRecordedHandler(db, _fx.Clock)).ProcessDueAsync(default);

        // Simulate at-least-once delivery: the same message is handled again.
        await using (var db = _fx.CreateContext())
        {
            var message = await db.OutboxMessages.SingleAsync();
            await new PaymentRecordedHandler(db, _fx.Clock).HandleAsync(message, default);
            await db.SaveChangesAsync();
        }

        await using var check = _fx.CreateContext();
        var notification = Assert.Single(check.Notifications);
        Assert.Equal("ap@acme.example", notification.Recipient);
        Assert.Equal(messageId, notification.SourceEventId);
        Assert.Equal(OutboxStatus.Processed, (await check.OutboxMessages.SingleAsync()).Status);
    }

    [Fact]
    public async Task Failing_handler_is_retried_with_backoff_then_dead_lettered()
    {
        await RecordPaymentAsync();
        var failing = new FailingHandler();

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await using var db = _fx.CreateContext();
            Assert.Equal(1, await CreateProcessor(db, failing).ProcessDueAsync(default));

            // Not due again until the backoff has elapsed.
            Assert.Equal(0, await CreateProcessor(db, failing).ProcessDueAsync(default));
            _fx.Clock.Now = _fx.Clock.Now.AddMinutes(5);
        }

        await using var check = _fx.CreateContext();
        var message = await check.OutboxMessages.SingleAsync();
        Assert.Equal(OutboxStatus.DeadLettered, message.Status);
        Assert.Equal(3, message.Attempts);
        Assert.Equal("Downstream unavailable", message.LastError);
        Assert.Equal(3, failing.Calls);
    }

    [Fact]
    public async Task Message_without_a_handler_is_not_silently_dropped()
    {
        await RecordPaymentAsync();

        await using var db = _fx.CreateContext();
        await CreateProcessor(db).ProcessDueAsync(default);

        var message = await db.OutboxMessages.SingleAsync();
        Assert.Equal(OutboxStatus.Pending, message.Status);
        Assert.Contains("No handler", message.LastError);
    }

    private sealed class FailingHandler : IOutboxHandler
    {
        public int Calls { get; private set; }
        public string EventType => OutboxEventTypes.PaymentRecorded;

        public Task HandleAsync(OutboxMessage message, CancellationToken ct)
        {
            Calls++;
            throw new InvalidOperationException("Downstream unavailable");
        }
    }

    public void Dispose() => _fx.Dispose();
}
