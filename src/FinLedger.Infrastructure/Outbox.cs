using System.Text.Json;
using FinLedger.Application;
using FinLedger.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FinLedger.Infrastructure;

public sealed class OutboxOptions
{
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);
    public int BatchSize { get; set; } = 20;
    public int MaxAttempts { get; set; } = 5;
    public TimeSpan BaseRetryDelay { get; set; } = TimeSpan.FromSeconds(5);
}

/// <summary>Handles one event type. Handlers must be idempotent: delivery is at-least-once.</summary>
public interface IOutboxHandler
{
    string EventType { get; }
    Task HandleAsync(OutboxMessage message, CancellationToken ct);
}

/// <summary>Delivers due outbox messages. Separate from the hosted service so it can be unit tested directly.</summary>
public sealed class OutboxProcessor(
    AppDbContext db,
    IEnumerable<IOutboxHandler> handlers,
    TimeProvider clock,
    IOptions<OutboxOptions> options,
    ILogger<OutboxProcessor> logger)
{
    private readonly Dictionary<string, IOutboxHandler> _handlers = handlers.ToDictionary(h => h.EventType);

    public async Task<int> ProcessDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var batch = await db.OutboxMessages
            .Where(m => m.Status == OutboxStatus.Pending && m.NextAttemptAt <= now)
            .OrderBy(m => m.OccurredAt)
            .Take(options.Value.BatchSize)
            .ToListAsync(ct);

        foreach (var message in batch)
        {
            try
            {
                if (!_handlers.TryGetValue(message.Type, out var handler))
                    throw new InvalidOperationException($"No handler is registered for event type '{message.Type}'.");

                await handler.HandleAsync(message, ct);
                message.MarkProcessed(clock.GetUtcNow());
                logger.Processed(message.Id, message.Type);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                message.MarkFailed(ex.Message, clock.GetUtcNow(), options.Value.MaxAttempts, options.Value.BaseRetryDelay);
                if (message.Status == OutboxStatus.DeadLettered)
                    logger.DeadLettered(ex, message.Id, message.Attempts);
                else
                    logger.WillRetry(ex, message.Id, message.Attempts, message.NextAttemptAt);
            }

            // Save after each message so one failure never rolls back another message's success.
            await db.SaveChangesAsync(ct);
        }

        return batch.Count;
    }
}

public sealed class OutboxWorker(IServiceScopeFactory scopes, IOptions<OutboxOptions> options, ILogger<OutboxWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.PollInterval);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<OutboxProcessor>().ProcessDueAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.PollFailed(ex);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

/// <summary>Sends a payment receipt to the account's billing email (stored as a Notification in this demo).</summary>
public sealed class PaymentRecordedHandler(AppDbContext db, TimeProvider clock) : IOutboxHandler
{
    public string EventType => OutboxEventTypes.PaymentRecorded;

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        if (await db.Notifications.AnyAsync(n => n.SourceEventId == message.Id, ct)) return; // already sent

        var evt = JsonSerializer.Deserialize<PaymentRecordedEvent>(message.Payload)
                  ?? throw new InvalidOperationException("Payload could not be read.");
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == evt.AccountId, ct)
                      ?? throw new InvalidOperationException($"Account {evt.AccountId} no longer exists.");

        db.Notifications.Add(new Notification(
            message.Id,
            account.BillingEmail,
            $"Payment received for {evt.InvoiceNumber}",
            $"We received {evt.Amount:0.00} {account.Currency} (ref {evt.Reference}). Remaining balance: {evt.RemainingBalance:0.00}.",
            clock.GetUtcNow()));
    }
}

/// <summary>Source-generated, allocation-free log messages.</summary>
internal static partial class OutboxLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Processed outbox message {MessageId} ({Type})")]
    public static partial void Processed(this ILogger logger, Guid messageId, string type);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} failed (attempt {Attempts}); next attempt at {NextAttemptAt}")]
    public static partial void WillRetry(this ILogger logger, Exception exception, Guid messageId, int attempts, DateTimeOffset nextAttemptAt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox message {MessageId} dead-lettered after {Attempts} attempts")]
    public static partial void DeadLettered(this ILogger logger, Exception exception, Guid messageId, int attempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox polling cycle failed")]
    public static partial void PollFailed(this ILogger logger, Exception exception);
}
