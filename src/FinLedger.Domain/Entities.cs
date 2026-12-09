namespace FinLedger.Domain;

public class Account
{
    private Account() { }

    public Account(string name, string billingEmail, string currency, DateTimeOffset createdAt)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("Account name is required.");
        if (currency is not { Length: 3 }) throw new DomainException("Currency must be a 3-letter ISO code.");
        Id = Guid.NewGuid();
        Name = name.Trim();
        BillingEmail = billingEmail.Trim();
        Currency = currency.ToUpperInvariant();
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string BillingEmail { get; private set; } = string.Empty;
    public string Currency { get; private set; } = "USD";
    public DateTimeOffset CreatedAt { get; private set; }
}

public enum InvoiceStatus { Open = 0, PartiallyPaid = 1, Paid = 2, Cancelled = 3 }

public class Invoice
{
    private readonly List<Payment> _payments = [];

    private Invoice() { }

    public Invoice(Guid accountId, string number, decimal amount, decimal fee, DateOnly dueDate, DateTimeOffset createdAt)
    {
        if (amount <= 0) throw new DomainException("Invoice amount must be greater than zero.");
        if (fee < 0) throw new DomainException("Fee cannot be negative.");
        Id = Guid.NewGuid();
        AccountId = accountId;
        Number = number;
        Amount = Money.Round(amount);
        Fee = Money.Round(fee);
        DueDate = dueDate;
        CreatedAt = createdAt;
        Status = InvoiceStatus.Open;
    }

    public Guid Id { get; private set; }
    public Guid AccountId { get; private set; }
    public Account? Account { get; private set; }
    public string Number { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public decimal Fee { get; private set; }
    public decimal AmountPaid { get; private set; }
    public DateOnly DueDate { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public InvoiceStatus Status { get; private set; }

    /// <summary>Optimistic concurrency token so two concurrent payments cannot both overpay the invoice.</summary>
    public int Version { get; private set; }

    public IReadOnlyCollection<Payment> Payments => _payments;

    public decimal Total => Amount + Fee;
    public decimal Balance => Total - AmountPaid;

    public bool IsOverdue(DateOnly today) => Status is InvoiceStatus.Open or InvoiceStatus.PartiallyPaid && DueDate < today;

    public Payment ApplyPayment(decimal amount, string idempotencyKey, string? reference, DateTimeOffset receivedAt)
    {
        amount = Money.Round(amount);
        if (Status == InvoiceStatus.Cancelled) throw new DomainException("Cannot pay a cancelled invoice.");
        if (Status == InvoiceStatus.Paid) throw new DomainException("Invoice is already paid in full.");
        if (amount <= 0) throw new DomainException("Payment amount must be greater than zero.");
        if (amount > Balance) throw new DomainException($"Payment of {amount:0.00} exceeds the outstanding balance of {Balance:0.00}.");

        var payment = new Payment(Id, amount, idempotencyKey, reference, receivedAt);
        _payments.Add(payment);
        AmountPaid += amount;
        Status = Balance == 0 ? InvoiceStatus.Paid : InvoiceStatus.PartiallyPaid;
        Version++;
        return payment;
    }

    public void Cancel()
    {
        if (AmountPaid > 0) throw new DomainException("Cannot cancel an invoice that has payments applied.");
        Status = InvoiceStatus.Cancelled;
        Version++;
    }
}

public class Payment
{
    private Payment() { }

    internal Payment(Guid invoiceId, decimal amount, string idempotencyKey, string? reference, DateTimeOffset receivedAt)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey)) throw new DomainException("An idempotency key is required.");
        Id = Guid.NewGuid();
        InvoiceId = invoiceId;
        Amount = amount;
        IdempotencyKey = idempotencyKey;
        Reference = string.IsNullOrWhiteSpace(reference) ? $"PAY-{Id.ToString("N")[..10].ToUpperInvariant()}" : reference.Trim();
        ReceivedAt = receivedAt;
    }

    public Guid Id { get; private set; }
    public Guid InvoiceId { get; private set; }
    public decimal Amount { get; private set; }
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string Reference { get; private set; } = string.Empty;
    public DateTimeOffset ReceivedAt { get; private set; }
}

public class DomainException(string message) : Exception(message);

public static class Money
{
    /// <summary>Banker's rounding is avoided on purpose: financial statements round half away from zero.</summary>
    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
