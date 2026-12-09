using FinLedger.Domain;

namespace FinLedger.Application;

public sealed record CreateAccountRequest(string Name, string BillingEmail, string Currency);

public sealed record AccountDto(Guid Id, string Name, string BillingEmail, string Currency, DateTimeOffset CreatedAt);

public sealed record CreateInvoiceRequest(Guid AccountId, decimal Amount, DateOnly DueDate);

public sealed record InvoiceQuery(
    string? Search = null,
    InvoiceStatus? Status = null,
    Guid? AccountId = null,
    bool OverdueOnly = false,
    int Page = 1,
    int PageSize = 20);

public sealed record InvoiceSummaryDto(
    Guid Id,
    string Number,
    Guid AccountId,
    string AccountName,
    decimal Amount,
    decimal Fee,
    decimal Total,
    decimal AmountPaid,
    decimal Balance,
    DateOnly DueDate,
    InvoiceStatus Status,
    bool IsOverdue);

public sealed record PaymentDto(Guid Id, Guid InvoiceId, decimal Amount, string Reference, DateTimeOffset ReceivedAt);

public sealed record InvoiceDetailDto(InvoiceSummaryDto Invoice, string Currency, DateTimeOffset CreatedAt, IReadOnlyList<PaymentDto> Payments);

public sealed record RecordPaymentRequest(decimal Amount, string? Reference);

/// <param name="Replayed">True when the idempotency key was seen before and the original payment is returned.</param>
public sealed record RecordPaymentResult(PaymentDto Payment, InvoiceSummaryDto Invoice, bool Replayed);

public sealed record ReconcileRequest(DateOnly From, DateOnly To, IReadOnlyList<StatementLine> StatementLines);

public sealed record DashboardDto(
    int OpenInvoices,
    int OverdueInvoices,
    decimal OutstandingBalance,
    decimal OverdueBalance,
    decimal CollectedLast30Days,
    int PendingEvents,
    int DeadLetteredEvents);

public sealed record OutboxMessageDto(
    Guid Id,
    string Type,
    OutboxStatus Status,
    int Attempts,
    DateTimeOffset OccurredAt,
    DateTimeOffset NextAttemptAt,
    DateTimeOffset? ProcessedAt,
    string? LastError);

internal static class Mapping
{
    public static InvoiceSummaryDto ToSummary(this Invoice i, string accountName, DateOnly today) => new(
        i.Id, i.Number, i.AccountId, accountName, i.Amount, i.Fee, i.Total, i.AmountPaid, i.Balance,
        i.DueDate, i.Status, i.IsOverdue(today));

    public static PaymentDto ToDto(this Payment p) => new(p.Id, p.InvoiceId, p.Amount, p.Reference, p.ReceivedAt);

    public static AccountDto ToDto(this Account a) => new(a.Id, a.Name, a.BillingEmail, a.Currency, a.CreatedAt);

    public static OutboxMessageDto ToDto(this OutboxMessage m) =>
        new(m.Id, m.Type, m.Status, m.Attempts, m.OccurredAt, m.NextAttemptAt, m.ProcessedAt, m.LastError);
}
