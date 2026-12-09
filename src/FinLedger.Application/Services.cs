using System.Net.Mail;
using System.Text.Json;
using FinLedger.Domain;
using Microsoft.EntityFrameworkCore;

namespace FinLedger.Application;

public sealed class AccountService(IAppDbContext db, TimeProvider clock)
{
    public async Task<AccountDto> CreateAsync(CreateAccountRequest request, CancellationToken ct)
    {
        new Validator()
            .Rule(!string.IsNullOrWhiteSpace(request.Name), "name", "Name is required.")
            .Rule(request.Name is null || request.Name.Length <= 200, "name", "Name must be 200 characters or fewer.")
            .Rule(MailAddress.TryCreate(request.BillingEmail, out _), "billingEmail", "A valid billing email is required.")
            .Rule(request.Currency is { Length: 3 } && request.Currency.All(char.IsLetter), "currency", "Currency must be a 3-letter ISO code.")
            .ThrowIfInvalid();

        var account = new Account(request.Name!, request.BillingEmail, request.Currency, clock.GetUtcNow());
        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);
        return account.ToDto();
    }

    public async Task<IReadOnlyList<AccountDto>> ListAsync(CancellationToken ct) =>
        (await db.Accounts.AsNoTracking().OrderBy(a => a.Name).ToListAsync(ct)).Select(a => a.ToDto()).ToList();
}

public sealed class InvoiceService(IAppDbContext db, TieredFeeCalculator fees, TimeProvider clock)
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public FeeQuote QuoteFee(decimal amount)
    {
        new Validator().Rule(amount > 0, "amount", "Amount must be greater than zero.").ThrowIfInvalid();
        return fees.Quote(amount);
    }

    public async Task<InvoiceSummaryDto> CreateAsync(CreateInvoiceRequest request, CancellationToken ct)
    {
        new Validator()
            .Rule(request.Amount > 0, "amount", "Amount must be greater than zero.")
            .Rule(request.Amount <= 10_000_000, "amount", "Amount cannot exceed 10,000,000.")
            .Rule(decimal.Round(request.Amount, 2) == request.Amount, "amount", "Amount can have at most 2 decimal places.")
            .Rule(request.DueDate >= Today, "dueDate", "Due date cannot be in the past.")
            .ThrowIfInvalid();

        var account = await db.Accounts.FindAsync([request.AccountId], ct)
                      ?? throw new NotFoundException("Account", request.AccountId);

        var quote = fees.Quote(request.Amount);
        var number = $"INV-{Today:yyyyMM}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var invoice = new Invoice(account.Id, number, request.Amount, quote.Fee, request.DueDate, clock.GetUtcNow());
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync(ct);
        return invoice.ToSummary(account.Name, Today);
    }

    public async Task<PagedResult<InvoiceSummaryDto>> SearchAsync(InvoiceQuery q, CancellationToken ct)
    {
        var page = Math.Max(1, q.Page);
        var pageSize = Math.Clamp(q.PageSize, 1, 100);
        var today = Today;

        var query = db.Invoices.AsNoTracking().Include(i => i.Account).AsQueryable();
        if (q.AccountId is { } accountId) query = query.Where(i => i.AccountId == accountId);
        if (q.Status is { } status) query = query.Where(i => i.Status == status);
        if (q.OverdueOnly)
            query = query.Where(i => (i.Status == InvoiceStatus.Open || i.Status == InvoiceStatus.PartiallyPaid) && i.DueDate < today);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            // LIKE is case-insensitive in SQLite and SQL Server's default collation; escape wildcards in user input.
            var pattern = "%" + q.Search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(i => EF.Functions.Like(i.Number, pattern, "\\") || EF.Functions.Like(i.Account!.Name, pattern, "\\"));
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(i => i.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<InvoiceSummaryDto>(
            items.Select(i => i.ToSummary(i.Account!.Name, today)).ToList(), page, pageSize, total);
    }

    public async Task<InvoiceDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        var invoice = await db.Invoices.AsNoTracking()
                          .Include(i => i.Account)
                          .Include(i => i.Payments)
                          .FirstOrDefaultAsync(i => i.Id == id, ct)
                      ?? throw new NotFoundException("Invoice", id);

        return new InvoiceDetailDto(
            invoice.ToSummary(invoice.Account!.Name, Today),
            invoice.Account.Currency,
            invoice.CreatedAt,
            invoice.Payments.OrderBy(p => p.ReceivedAt).Select(p => p.ToDto()).ToList());
    }

    public async Task<InvoiceSummaryDto> CancelAsync(Guid id, CancellationToken ct)
    {
        var invoice = await db.Invoices.Include(i => i.Account).FirstOrDefaultAsync(i => i.Id == id, ct)
                      ?? throw new NotFoundException("Invoice", id);
        Guard(invoice.Cancel);
        await db.SaveChangesAsync(ct);
        return invoice.ToSummary(invoice.Account!.Name, Today);
    }

    public async Task<DashboardDto> GetDashboardAsync(CancellationToken ct)
    {
        var today = Today;
        var since = clock.GetUtcNow().AddDays(-30);

        // Amounts are stored as integer cents; aggregate in memory to keep decimal precision exact.
        var open = await db.Invoices.AsNoTracking()
            .Where(i => i.Status == InvoiceStatus.Open || i.Status == InvoiceStatus.PartiallyPaid)
            .ToListAsync(ct);
        var collected = await db.Payments.AsNoTracking().Where(p => p.ReceivedAt >= since).Select(p => p.Amount).ToListAsync(ct);
        var pending = await db.OutboxMessages.CountAsync(m => m.Status == OutboxStatus.Pending, ct);
        var dead = await db.OutboxMessages.CountAsync(m => m.Status == OutboxStatus.DeadLettered, ct);

        var overdue = open.Where(i => i.IsOverdue(today)).ToList();
        return new DashboardDto(open.Count, overdue.Count, open.Sum(i => i.Balance), overdue.Sum(i => i.Balance),
            collected.Sum(), pending, dead);
    }

    internal static void Guard(Action action)
    {
        try { action(); }
        catch (DomainException ex) { throw new ConflictException(ex.Message); }
    }
}

public sealed class PaymentService(IAppDbContext db, TimeProvider clock)
{
    /// <summary>
    /// Records a payment exactly once per idempotency key. A retried request (network timeout, double click)
    /// returns the original payment instead of charging twice. The PaymentRecorded event is written to the
    /// outbox in the same transaction as the payment.
    /// </summary>
    public async Task<RecordPaymentResult> RecordAsync(Guid invoiceId, string? idempotencyKey, RecordPaymentRequest request, CancellationToken ct)
    {
        new Validator()
            .Rule(!string.IsNullOrWhiteSpace(idempotencyKey), "Idempotency-Key", "The Idempotency-Key header is required.")
            .Rule(idempotencyKey is null || idempotencyKey.Length <= 100, "Idempotency-Key", "The Idempotency-Key header must be 100 characters or fewer.")
            .Rule(request.Amount > 0, "amount", "Amount must be greater than zero.")
            .Rule(decimal.Round(request.Amount, 2) == request.Amount, "amount", "Amount can have at most 2 decimal places.")
            .Rule(request.Reference is null || request.Reference.Length <= 64, "reference", "Reference must be 64 characters or fewer.")
            .ThrowIfInvalid();

        var existing = await FindReplayAsync(invoiceId, idempotencyKey!, request, ct);
        if (existing is not null) return existing;

        var invoice = await db.Invoices.Include(i => i.Account).Include(i => i.Payments)
                          .FirstOrDefaultAsync(i => i.Id == invoiceId, ct)
                      ?? throw new NotFoundException("Invoice", invoiceId);

        if (request.Reference is { } reference && await db.Payments.AnyAsync(p => p.Reference == reference, ct))
            throw new ConflictException($"A payment with reference '{reference}' already exists.");

        Payment payment = null!;
        InvoiceService.Guard(() => payment = invoice.ApplyPayment(request.Amount, idempotencyKey!, request.Reference, clock.GetUtcNow()));

        db.OutboxMessages.Add(new OutboxMessage(
            OutboxEventTypes.PaymentRecorded,
            JsonSerializer.Serialize(new PaymentRecordedEvent(payment.Id, invoice.Id, invoice.Number, invoice.AccountId,
                payment.Amount, payment.Reference, invoice.Balance, invoice.Status.ToString())),
            clock.GetUtcNow()));

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("The invoice was changed by another request. Reload it and try again.");
        }
        catch (DbUpdateException)
        {
            // Lost a race with an identical request carrying the same idempotency key.
            existing = await FindReplayAsync(invoiceId, idempotencyKey!, request, ct);
            if (existing is not null) return existing;
            throw;
        }

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return new RecordPaymentResult(payment.ToDto(), invoice.ToSummary(invoice.Account!.Name, today), Replayed: false);
    }

    private async Task<RecordPaymentResult?> FindReplayAsync(Guid invoiceId, string key, RecordPaymentRequest request, CancellationToken ct)
    {
        var previous = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.IdempotencyKey == key, ct);
        if (previous is null) return null;

        if (previous.InvoiceId != invoiceId || previous.Amount != request.Amount)
            throw new ConflictException("This Idempotency-Key was already used for a different payment.");

        var invoice = await db.Invoices.AsNoTracking().Include(i => i.Account).FirstAsync(i => i.Id == invoiceId, ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return new RecordPaymentResult(previous.ToDto(), invoice.ToSummary(invoice.Account!.Name, today), Replayed: true);
    }
}

public sealed class ReconciliationService(IAppDbContext db)
{
    public async Task<ReconciliationReport> ReconcileAsync(ReconcileRequest request, CancellationToken ct)
    {
        var lines = request.StatementLines ?? [];
        var v = PeriodRules(request.From, request.To)
            .Rule(lines.Count <= 10_000, "statementLines", "A statement can have at most 10,000 lines.");
        for (var i = 0; i < lines.Count; i++)
            v.Rule(!string.IsNullOrWhiteSpace(lines[i].Reference), $"statementLines[{i}].reference", "Reference is required.");
        v.ThrowIfInvalid();

        return Reconciler.Reconcile(await LedgerPaymentsAsync(request.From, request.To, ct), lines);
    }

    /// <summary>
    /// Ledger payments in the period, shaped like bank statement lines. Lets operators hand the bank the
    /// ledger's view of a period, and gives the demo a statement that reconciles cleanly.
    /// </summary>
    public async Task<IReadOnlyList<StatementLine>> ExportLedgerAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        PeriodRules(from, to).ThrowIfInvalid();
        return (await LedgerPaymentsAsync(from, to, ct))
            .OrderBy(p => p.ReceivedAt)
            .Select(p => new StatementLine(p.Reference, p.Amount, DateOnly.FromDateTime(p.ReceivedAt.UtcDateTime)))
            .ToList();
    }

    private static Validator PeriodRules(DateOnly from, DateOnly to) => new Validator()
        .Rule(from <= to, "from", "'From' must be on or before 'To'.")
        .Rule(to.DayNumber - from.DayNumber <= 366, "to", "The period cannot be longer than one year.");

    private Task<List<Payment>> LedgerPaymentsAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        return db.Payments.AsNoTracking().Where(p => p.ReceivedAt >= start && p.ReceivedAt < end).ToListAsync(ct);
    }
}

public sealed class OutboxAdminService(IAppDbContext db, TimeProvider clock)
{
    public async Task<IReadOnlyList<OutboxMessageDto>> ListAsync(OutboxStatus? status, CancellationToken ct)
    {
        var query = db.OutboxMessages.AsNoTracking();
        if (status is { } s) query = query.Where(m => m.Status == s);
        var items = await query.OrderByDescending(m => m.OccurredAt).Take(200).ToListAsync(ct);
        return items.Select(m => m.ToDto()).ToList();
    }

    public async Task<OutboxMessageDto> ReplayAsync(Guid id, CancellationToken ct)
    {
        var message = await db.OutboxMessages.FindAsync([id], ct) ?? throw new NotFoundException("Outbox message", id);
        InvoiceService.Guard(() => message.Replay(clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        return message.ToDto();
    }
}
