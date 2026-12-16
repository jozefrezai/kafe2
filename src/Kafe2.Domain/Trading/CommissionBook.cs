namespace Kafe2.Domain.Trading;

public readonly record struct MoneyBand(long FromRial, long? ThroughRial, int BasisPoints);

public static class CommissionBook
{
    // Inputs represent the full set of tiers for one effective schedule.
    public static MoneyBand SelectFullOrderBand(IEnumerable<MoneyBand> bands, long netRial)
    {
        ArgumentNullException.ThrowIfNull(bands);
        ArgumentOutOfRangeException.ThrowIfNegative(netRial);
        var sorted = bands.OrderBy(b => b.FromRial).ToArray();
        if (sorted.Length == 0 || sorted[0].FromRial != 0)
            throw new ArgumentException("Commission schedule must start at zero.", nameof(bands));

        MoneyBand? selected = null;
        for (int i = 0; i < sorted.Length; i++)
        {
            var current = sorted[i];
            if (current.FromRial < 0 || current.BasisPoints is < 0 or > 10000 ||
                (current.ThroughRial is { } max && max < current.FromRial))
                throw new ArgumentException("Invalid commission tier.", nameof(bands));
            bool last = i == sorted.Length - 1;
            if (last && current.ThroughRial is not null)
                throw new ArgumentException("Last tier must cover the unbounded remainder.", nameof(bands));
            if (!last && (current.ThroughRial is not { } upper || upper == long.MaxValue ||
                sorted[i + 1].FromRial != upper + 1))
                throw new ArgumentException("Commission tiers overlap or contain a gap.", nameof(bands));
            if (netRial >= current.FromRial && (current.ThroughRial is null || netRial <= current.ThroughRial))
                selected = current;
        }
        return selected ?? throw new InvalidOperationException("No rate applies to this order.");
    }
}
