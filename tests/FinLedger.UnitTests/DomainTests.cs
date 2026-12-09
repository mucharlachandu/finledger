using FinLedger.Domain;

namespace FinLedger.UnitTests;

public class TieredFeeCalculatorTests
{
    private readonly TieredFeeCalculator _calculator = new(FeeSchedule.Default);

    [Theory]
    [InlineData(20, 1.00)]          // 0.50 raised to the 1.00 minimum
    [InlineData(1_000, 25.00)]      // 2.5% of 1,000
    [InlineData(10_000, 250.00)]    // top of the first band
    [InlineData(20_000, 400.00)]    // 250 + 1.5% of 10,000
    [InlineData(150_000, 1_975.00)] // 250 + 1,350 + 0.75% of 50,000
    [InlineData(1_000_000, 2_500)]  // capped at the maximum
    public void Quote_applies_marginal_rates_floor_and_cap(decimal amount, decimal expectedFee)
    {
        var quote = _calculator.Quote(amount);

        Assert.Equal(expectedFee, quote.Fee);
        Assert.Equal(amount + expectedFee, quote.Total);
    }

    [Fact]
    public void Quote_breakdown_lists_each_band_used()
    {
        var quote = _calculator.Quote(20_000);

        Assert.Collection(quote.Breakdown,
            b => { Assert.Equal(0, b.From); Assert.Equal(10_000, b.To); Assert.Equal(250, b.Fee); },
            b => { Assert.Equal(10_000, b.From); Assert.Equal(20_000, b.To); Assert.Equal(150, b.Fee); });
    }

    [Fact]
    public void Quote_rounds_half_away_from_zero()
    {
        // 2.5% of 100.10 = 2.5025 -> 2.50; 2.5% of 100.30 = 2.5075 -> 2.51
        Assert.Equal(2.50m, _calculator.Quote(100.10m).Fee);
        Assert.Equal(2.51m, _calculator.Quote(100.30m).Fee);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Quote_rejects_non_positive_amounts(decimal amount) =>
        Assert.Throws<DomainException>(() => _calculator.Quote(amount));
}

public class InvoiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    private static Invoice NewInvoice(decimal amount = 1_000, decimal fee = 25) =>
        new(Guid.NewGuid(), "INV-1", amount, fee, new DateOnly(2026, 2, 1), Now);

    [Fact]
    public void Partial_then_final_payment_moves_status_to_paid()
    {
        var invoice = NewInvoice();

        invoice.ApplyPayment(500, "k1", null, Now);
        Assert.Equal(InvoiceStatus.PartiallyPaid, invoice.Status);
        Assert.Equal(525, invoice.Balance);

        invoice.ApplyPayment(525, "k2", null, Now);
        Assert.Equal(InvoiceStatus.Paid, invoice.Status);
        Assert.Equal(0, invoice.Balance);
        Assert.Equal(2, invoice.Payments.Count);
    }

    [Fact]
    public void Overpayment_is_rejected_and_state_is_unchanged()
    {
        var invoice = NewInvoice();

        var ex = Assert.Throws<DomainException>(() => invoice.ApplyPayment(1_025.01m, "k1", null, Now));

        Assert.Contains("exceeds the outstanding balance", ex.Message);
        Assert.Equal(0, invoice.AmountPaid);
        Assert.Equal(InvoiceStatus.Open, invoice.Status);
    }

    [Fact]
    public void Cannot_pay_a_cancelled_invoice()
    {
        var invoice = NewInvoice();
        invoice.Cancel();

        Assert.Throws<DomainException>(() => invoice.ApplyPayment(10, "k1", null, Now));
    }

    [Fact]
    public void Cannot_cancel_an_invoice_with_payments()
    {
        var invoice = NewInvoice();
        invoice.ApplyPayment(10, "k1", null, Now);

        Assert.Throws<DomainException>(invoice.Cancel);
    }

    [Fact]
    public void Each_change_bumps_the_concurrency_version()
    {
        var invoice = NewInvoice();
        invoice.ApplyPayment(10, "k1", null, Now);
        invoice.ApplyPayment(10, "k2", null, Now);

        Assert.Equal(2, invoice.Version);
    }

    [Theory]
    [InlineData("2026-01-31", false)]
    [InlineData("2026-02-01", false)]
    [InlineData("2026-02-02", true)]
    public void Invoice_is_overdue_only_after_the_due_date(string today, bool expected) =>
        Assert.Equal(expected, NewInvoice().IsOverdue(DateOnly.Parse(today)));
}

public class ReconcilerTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    private static List<Payment> Ledger(params (string Ref, decimal Amount)[] payments)
    {
        var invoice = new Invoice(Guid.NewGuid(), "INV-1", 1_000_000, 0, new DateOnly(2026, 3, 1), Now);
        return payments.Select((p, i) => invoice.ApplyPayment(p.Amount, $"key-{i}", p.Ref, Now.AddMinutes(i))).ToList();
    }

    [Fact]
    public void Classifies_matches_mismatches_and_missing_items_on_both_sides()
    {
        var ledger = Ledger(("BANK-1", 100), ("BANK-2", 200), ("BANK-3", 300));
        var statement = new[]
        {
            new StatementLine("bank-1", 100, new DateOnly(2026, 1, 15)),   // case-insensitive match
            new StatementLine("BANK-2", 199.99m, new DateOnly(2026, 1, 15)),
            new StatementLine("BANK-9", 50, new DateOnly(2026, 1, 15)),
        };

        var report = Reconciler.Reconcile(ledger, statement);

        Assert.Equal(ReconciliationOutcome.Matched, Single(report, "BANK-1").Outcome);
        Assert.Equal(ReconciliationOutcome.AmountMismatch, Single(report, "BANK-2").Outcome);
        Assert.Equal(ReconciliationOutcome.MissingInStatement, Single(report, "BANK-3").Outcome);
        Assert.Equal(ReconciliationOutcome.MissingInLedger, Single(report, "BANK-9").Outcome);
        Assert.Equal(1, report.Matched);
        Assert.Equal(3, report.Breaks);
    }

    [Fact]
    public void Totals_always_tie_out_to_the_inputs()
    {
        var ledger = Ledger(("A", 10), ("B", 20));
        var statement = new[] { new StatementLine("A", 10, default), new StatementLine("C", 5, default) };

        var report = Reconciler.Reconcile(ledger, statement);

        Assert.Equal(30, report.LedgerTotal);
        Assert.Equal(15, report.StatementTotal);
        Assert.Equal(15, report.Difference);
    }

    [Fact]
    public void A_duplicated_statement_line_is_reported_once_as_missing_in_ledger()
    {
        var ledger = Ledger(("A", 10));
        var statement = new[] { new StatementLine("A", 10, default), new StatementLine("A", 10, default) };

        var report = Reconciler.Reconcile(ledger, statement);

        Assert.Equal(1, report.Matched);
        Assert.Single(report.Items, i => i.Outcome == ReconciliationOutcome.MissingInLedger);
    }

    private static ReconciliationItem Single(ReconciliationReport report, string reference) =>
        Assert.Single(report.Items, i => string.Equals(i.Reference, reference, StringComparison.OrdinalIgnoreCase));
}

public class OutboxMessageTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Failures_back_off_exponentially_then_dead_letter()
    {
        var message = new OutboxMessage("t", "{}", Now);
        var delay = TimeSpan.FromSeconds(5);

        message.MarkFailed("boom", Now, maxAttempts: 3, delay);
        Assert.Equal(Now.AddSeconds(5), message.NextAttemptAt);

        message.MarkFailed("boom", Now, maxAttempts: 3, delay);
        Assert.Equal(Now.AddSeconds(10), message.NextAttemptAt);

        message.MarkFailed("boom", Now, maxAttempts: 3, delay);
        Assert.Equal(OutboxStatus.DeadLettered, message.Status);
        Assert.Equal(3, message.Attempts);
    }

    [Fact]
    public void Replay_requeues_only_dead_lettered_messages()
    {
        var message = new OutboxMessage("t", "{}", Now);
        Assert.Throws<DomainException>(() => message.Replay(Now));

        message.MarkFailed("boom", Now, maxAttempts: 1, TimeSpan.FromSeconds(1));
        message.Replay(Now.AddMinutes(1));

        Assert.Equal(OutboxStatus.Pending, message.Status);
        Assert.Equal(0, message.Attempts);
        Assert.Equal(Now.AddMinutes(1), message.NextAttemptAt);
    }
}
