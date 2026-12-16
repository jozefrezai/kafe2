using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class V1CommissionBoundaryTests
{
    [Theory]
    [InlineData(4_999_990L, 1_000, 499_999L)]
    [InlineData(5_000_000L, 1_000, 500_000L)]
    [InlineData(5_000_010L, 800, 400_001L)]
    public void FullOrderRateSwitchesAtTheTomanBoundary(long amount, int rate, long platform)
    {
        MoneyBand[] bands = [new(0, 5_000_000, 1_000), new(5_000_001, null, 800)];
        Assert.Equal(rate, CommissionBook.SelectFullOrderBand(bands, amount).BasisPoints);
        var actual = PriceAndRefundPolicy.CompleteUniformRateOrder(amount, amount, amount, bands);
        Assert.Equal(platform, actual.PlatformRial);
        Assert.Equal(amount, actual.PlatformRial + actual.BranchRial);
        Assert.Equal(0, actual.WalletReturnRial);
    }
}

