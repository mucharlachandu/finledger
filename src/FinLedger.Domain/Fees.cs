namespace FinLedger.Domain;

/// <summary>A marginal fee band: the rate applies only to the part of the amount that falls inside the band.</summary>
public sealed record FeeTier(decimal UpTo, decimal Rate);

public sealed class FeeSchedule
{
    public required IReadOnlyList<FeeTier> Tiers { get; init; }
    public decimal MinimumFee { get; init; }
    public decimal MaximumFee { get; init; } = decimal.MaxValue;

    public static FeeSchedule Default { get; } = new()
    {
        Tiers =
        [
            new FeeTier(10_000m, 0.025m),
            new FeeTier(100_000m, 0.015m),
            new FeeTier(decimal.MaxValue, 0.0075m),
        ],
        MinimumFee = 1.00m,
        MaximumFee = 2_500m,
    };
}

public sealed record FeeQuote(decimal Amount, decimal Fee, decimal Total, IReadOnlyList<FeeBreakdownLine> Breakdown);

public sealed record FeeBreakdownLine(decimal From, decimal To, decimal Rate, decimal Fee);

/// <summary>Calculates a tiered (marginal) processing fee, like a tax bracket, with a floor and a cap.</summary>
public sealed class TieredFeeCalculator(FeeSchedule schedule)
{
    public FeeQuote Quote(decimal amount)
    {
        if (amount <= 0) throw new DomainException("Amount must be greater than zero.");

        var breakdown = new List<FeeBreakdownLine>();
        decimal lower = 0, fee = 0;
        foreach (var tier in schedule.Tiers.OrderBy(t => t.UpTo))
        {
            if (amount <= lower) break;
            var upper = Math.Min(amount, tier.UpTo);
            var bandFee = (upper - lower) * tier.Rate;
            breakdown.Add(new FeeBreakdownLine(lower, upper, tier.Rate, Money.Round(bandFee)));
            fee += bandFee;
            lower = tier.UpTo;
        }

        fee = Money.Round(Math.Clamp(fee, schedule.MinimumFee, schedule.MaximumFee));
        return new FeeQuote(Money.Round(amount), fee, Money.Round(amount) + fee, breakdown);
    }
}
