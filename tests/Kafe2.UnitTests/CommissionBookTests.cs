using Kafe2.Domain.Trading;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CommissionBookTests
{
    private static readonly MoneyBand[] Tiers = [new(0, 5_000_000, 1000),
        new(5_000_001, 10_000_000, 800), new(10_000_001, 20_000_000, 600),
        new(20_000_001, null, 500)];

    [Theory]
    [InlineData(5000000L, 1000)]
    [InlineData(5000001L, 800)]
    [InlineData(10000000L, 800)]
    [InlineData(20000001L, 500)]
    [InlineData(long.MaxValue, 500)]
    public void SelectsSingleTierForTotal(long net, int expected) =>
        Assert.Equal(expected, CommissionBook.SelectFullOrderBand(Tiers, net).BasisPoints);

    [Theory]
    [InlineData(5L)]
    [InlineData(7L)]
    public void RejectsOverlapAndGapEvenWhenTotalWouldMatchFirstTier(long secondStart) =>
        Assert.Throws<ArgumentException>(() => CommissionBook.SelectFullOrderBand([new(0, 5, 1000), new(secondStart, null, 800)], 2));
}
