namespace FinLedger.Domain;

public enum OutboxStatus { Pending = 0, Processed = 1, DeadLettered = 2 }

/// <summary>
/// Transactional outbox: written in the same database transaction as the business change,
/// then delivered asynchronously with retries, so an event is never lost and never published
/// for a change that was rolled back.
/// </summary>
public class OutboxMessage
{
    private OutboxMessage() { }

    public OutboxMessage(string type, string payload, DateTimeOffset occurredAt)
    {
        Id = Guid.NewGuid();
        Type = type;
        Payload = payload;
        OccurredAt = occurredAt;
        NextAttemptAt = occurredAt;
        Status = OutboxStatus.Pending;
    }

    public Guid Id { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public string Payload { get; private set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; private set; }
    public DateTimeOffset NextAttemptAt { get; private set; }
    public DateTimeOffset? ProcessedAt { get; private set; }
    public int Attempts { get; private set; }
    public string? LastError { get; private set; }
    public OutboxStatus Status { get; private set; }

    public void MarkProcessed(DateTimeOffset now)
    {
        Attempts++;
        Status = OutboxStatus.Processed;
        ProcessedAt = now;
        LastError = null;
    }

    /// <summary>Records a failure and schedules the next attempt with exponential backoff, or dead-letters it.</summary>
    public void MarkFailed(string error, DateTimeOffset now, int maxAttempts, TimeSpan baseDelay)
    {
        Attempts++;
        LastError = error.Length > 2000 ? error[..2000] : error;
        if (Attempts >= maxAttempts)
        {
            Status = OutboxStatus.DeadLettered;
            return;
        }
        NextAttemptAt = now + TimeSpan.FromTicks(baseDelay.Ticks * (1L << (Attempts - 1)));
    }

    /// <summary>Puts a dead-lettered message back in the queue after the underlying problem is fixed.</summary>
    public void Replay(DateTimeOffset now)
    {
        if (Status != OutboxStatus.DeadLettered) throw new DomainException("Only dead-lettered messages can be replayed.");
        Status = OutboxStatus.Pending;
        Attempts = 0;
        NextAttemptAt = now;
    }
}

/// <summary>A receipt sent to the customer; created by the outbox handler for PaymentRecorded events.</summary>
public class Notification
{
    private Notification() { }

    public Notification(Guid sourceEventId, string recipient, string subject, string body, DateTimeOffset sentAt)
    {
        Id = Guid.NewGuid();
        SourceEventId = sourceEventId;
        Recipient = recipient;
        Subject = subject;
        Body = body;
        SentAt = sentAt;
    }

    public Guid Id { get; private set; }

    /// <summary>Unique: makes the handler idempotent if a message is delivered twice.</summary>
    public Guid SourceEventId { get; private set; }
    public string Recipient { get; private set; } = string.Empty;
    public string Subject { get; private set; } = string.Empty;
    public string Body { get; private set; } = string.Empty;
    public DateTimeOffset SentAt { get; private set; }
}
