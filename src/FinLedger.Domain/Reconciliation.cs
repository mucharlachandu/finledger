namespace FinLedger.Domain;

/// <summary>One line of an external bank statement.</summary>
public sealed record StatementLine(string Reference, decimal Amount, DateOnly ValueDate);

public enum ReconciliationOutcome { Matched, AmountMismatch, MissingInLedger, MissingInStatement }

public sealed record ReconciliationItem(
    string Reference,
    ReconciliationOutcome Outcome,
    decimal? LedgerAmount,
    decimal? StatementAmount,
    string? Note);

public sealed record ReconciliationReport(IReadOnlyList<ReconciliationItem> Items)
{
    public int Matched => Items.Count(i => i.Outcome == ReconciliationOutcome.Matched);
    public int Breaks => Items.Count - Matched;
    public decimal LedgerTotal => Items.Sum(i => i.LedgerAmount ?? 0);
    public decimal StatementTotal => Items.Sum(i => i.StatementAmount ?? 0);
    public decimal Difference => LedgerTotal - StatementTotal;
}

/// <summary>
/// Matches ledger payments to bank statement lines by reference (case-insensitive).
/// Every line ends up in exactly one bucket, so totals always tie out.
/// </summary>
public static class Reconciler
{
    public static ReconciliationReport Reconcile(IEnumerable<Payment> ledger, IEnumerable<StatementLine> statement)
    {
        var items = new List<ReconciliationItem>();
        var statementByRef = statement
            .GroupBy(s => s.Reference.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var payment in ledger.OrderBy(p => p.ReceivedAt))
        {
            if (!statementByRef.TryGetValue(payment.Reference, out var lines) || lines.Count == 0)
            {
                items.Add(new(payment.Reference, ReconciliationOutcome.MissingInStatement, payment.Amount, null,
                    "Recorded in the ledger but not found on the bank statement."));
                continue;
            }

            var line = lines[0];
            lines.RemoveAt(0);
            var outcome = line.Amount == payment.Amount ? ReconciliationOutcome.Matched : ReconciliationOutcome.AmountMismatch;
            items.Add(new(payment.Reference, outcome, payment.Amount, line.Amount,
                outcome == ReconciliationOutcome.Matched ? null : $"Difference of {payment.Amount - line.Amount:0.00}."));
        }

        foreach (var line in statementByRef.Values.SelectMany(l => l))
        {
            items.Add(new(line.Reference, ReconciliationOutcome.MissingInLedger, null, line.Amount,
                "On the bank statement but no matching payment in the ledger."));
        }

        return new ReconciliationReport(items);
    }
}
