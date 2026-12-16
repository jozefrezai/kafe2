using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class PriceAndRefundPolicyTests
{
    private static MoneyBand[] Flat(int rate) => [new(0, null, rate)];
    private static CancellationRates DefaultCancellation => new(10_000, 9000, 7000, 5000);
    private static long Rial(long toman) => checked(toman * 10);

    [Fact]
    public void ProductExampleOneRefundsSeventyFiveThousandToman()
    {
        var split = PriceAndRefundPolicy.CompleteUniformRateOrder(Rial(400_000), Rial(300_000), Rial(300_000), Flat(1000));
        Assert.Equal(new CompletedOrderSplit(Rial(300_000), Rial(75_000), Rial(225_000), Rial(22_500), Rial(202_500)), split);
    }
    [Fact]
    public void ProductExampleTwoUsesOneTierAcrossAllPayments()
    {
        MoneyBand[] bands = [new(0, Rial(500_000), 1000), new(Rial(500_000) + 1, Rial(1_000_000), 800),
            new(Rial(1_000_000) + 1, null, 600)];
        var total = Rial(400_000) + Rial(240_000) + Rial(160_000);
        var split = PriceAndRefundPolicy.CompleteUniformRateOrder(total, total, total, bands);
        Assert.Equal(Rial(64_000), split.PlatformRial);
        Assert.Equal(Rial(736_000), split.BranchRial);
    }
    [Fact]
    public void ProductExampleThreeDiscountsMenuExtraServiceAndIncrease()
    {
        var nominal = Rial(1_000_000) + Rial(500_000) + Rial(500_000);
        var paid = PriceAndRefundPolicy.ApplyDiscount(nominal, 2000);
        var split = PriceAndRefundPolicy.CompleteUniformRateOrder(nominal, paid, nominal, Flat(800));
        Assert.Equal(new CompletedOrderSplit(Rial(1_600_000), 0, Rial(1_600_000), Rial(128_000), Rial(1_472_000)), split);
    }
    [Fact]
    public void ProductExampleFourNoShowRefundNeedsManualApprovalAndPreservesBranchShare()
    {
        var before = PriceAndRefundPolicy.NoShow(Rial(500_000), 2000, 5000, false);
        var after = PriceAndRefundPolicy.NoShow(Rial(500_000), 2000, 5000, true);
        Assert.Equal(new NoShowSplit(Rial(100_000), Rial(400_000), 0), before);
        Assert.Equal(new NoShowSplit(Rial(100_000), Rial(150_000), Rial(250_000)), after);
    }
    [Theory]
    [InlineData(1441, CancellationWindow.OverTwentyFourHours, 100)]
    [InlineData(1440, CancellationWindow.SixToTwentyFourHours, 90)]
    [InlineData(360, CancellationWindow.SixToTwentyFourHours, 90)]
    [InlineData(359, CancellationWindow.TwoToSixHours, 70)]
    [InlineData(120, CancellationWindow.TwoToSixHours, 70)]
    [InlineData(119, CancellationWindow.UnderTwoHours, 50)]
    [InlineData(0, CancellationWindow.UnderTwoHours, 50)]
    [InlineData(-1, CancellationWindow.AfterStart, 0)]
    public void CancellationBoundariesDoNotOverlap(int minutes, CancellationWindow window, long refund)
    {
        var start = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal((window, refund), PriceAndRefundPolicy.CustomerCancellation(start, start.AddMinutes(-minutes), 100, DefaultCancellation));
    }
    [Fact]
    public void ProportionalMathSurvivesInt64LimitsAndConservesTotal()
    {
        var p = PriceAndRefundPolicy.CompleteUniformRateOrder(long.MaxValue, long.MaxValue, 1, Flat(3333));
        Assert.Equal(1, p.NetRial);
        Assert.Equal(long.MaxValue, p.NetRial + p.WalletReturnRial);
        var noShow = PriceAndRefundPolicy.NoShow(1, 5000, 5000, true);
        Assert.Equal(1, noShow.BranchRial + noShow.PlatformRial + noShow.WalletReturnRial);
    }
}
