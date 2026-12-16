using Kafe2.Application.Finance;
using Kafe2.Application.Growth;
using Xunit;

namespace Kafe2.UnitTests;

// Phase 08 figures are acceptance fixtures, never default prices.
// Currency is pictured in toman in the requirements, but the application uses integer rial.
public sealed class Phase08AcceptanceAmountsTests
{
    private static readonly DateTimeOffset Clock = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void T0801_ContinuingMarketerShareAndContractCutoff()
    {
        var sale = new MarketerAwardInput(true, Clock.AddDays(-1), Clock.AddDays(1), Clock, true, true,
            640_000, 30_000, 1_000, 94_000);
        Assert.Equal(new MarketerAwardQuote(MarketerAwardStatus.Accepted, 30_000, 64_000), MarketerRewardPolicy.Quote(sale));
        Assert.Equal(new MarketerAwardQuote(MarketerAwardStatus.Accepted, 0, 64_000),
            MarketerRewardPolicy.Quote(sale with { FirstBranchSale = false }));
        Assert.Equal(new MarketerAwardQuote(MarketerAwardStatus.NotDue),
            MarketerRewardPolicy.Quote(sale with { SaleFinalizedUtc = sale.UntilUtc }));
    }

    [Fact]
    public void T0802_GiftIsTwoPercentOfEligibleNetAndBirthdayOffByDefault()
    {
        var sale = new GrowthSaleBasis(Guid.NewGuid(), Guid.NewGuid(), 10_000_000, 200_000, Clock, true, null);
        var terms = new GrowthAwardTerms(true, Clock.AddDays(-1), Clock.AddDays(-1), null, null, 200, 0, null);
        Assert.Equal(new GrowthAwardResult(GrowthAwardOutcome.Awarded, 200_000),
            GrowthAwardPolicy.ForSale(GrowthAwardKind.PlatformClub, terms, sale));
        Assert.Equal(GrowthAwardOutcome.InsufficientFunding,
            GrowthAwardPolicy.ForSale(GrowthAwardKind.PlatformClub, terms, sale with { AuthorizedFundingRial = 199_999 }).Outcome);
        Assert.Equal(new GrowthAwardResult(GrowthAwardOutcome.Disabled),
            GrowthAwardPolicy.Birthday(terms with { Enabled = false, FixedRial = 200_000, BasisPoints = null }, Clock, true, 200_000));
        Assert.NotEqual(GrowthAwardPolicy.BirthdayEvent(1405), GrowthAwardPolicy.BirthdayEvent(1406));
    }

    [Fact]
    public void T0803_ExactCpmAndCpcWithIneligibleEventsExcludingCost()
    {
        var ad = new AdChargeInput(true, true, false, AdRateKind.ImpressionsPerThousand, 1_000_000, 0, 2_000,
            2_000_000, Clock, Clock.AddHours(-1), Clock.AddHours(1), null, 30);
        Assert.Equal(new AdChargeQuote(CampaignOutcome.Accepted, 2_000_000), GrowthPromotionPolicy.QuoteAdvertising(ad));
        var click = ad with { Billing = AdRateKind.Click, UnitPriceRial = 20_000, NewValidUnits = 2 };
        Assert.Equal(new AdChargeQuote(CampaignOutcome.Accepted, 40_000), GrowthPromotionPolicy.QuoteAdvertising(click));
        Assert.Equal(new AdChargeQuote(CampaignOutcome.NoCharge), GrowthPromotionPolicy.QuoteAdvertising(click with { AlreadyBilled = true }));
        Assert.Equal(new AdChargeQuote(CampaignOutcome.TimeClosed),
            GrowthPromotionPolicy.QuoteAdvertising(ad with { Billing = AdRateKind.Timed, EventUtc = ad.EndsUtc }));
        Assert.Equal(new AdChargeQuote(CampaignOutcome.NoCharge), GrowthPromotionPolicy.QuoteAdvertising(ad with
        { Billing = AdRateKind.Purchase, Validated = false, AttributedClickUtc = Clock.AddMinutes(-1), NewValidUnits = 1 }));
    }

    [Fact]
    public void T0804_DiscountedMenuAndExplicitServiceSubtotalBeforeCoupon()
    {
        var menu = PriceAndRefundPolicy.ApplyDiscount(10_000_000, 2_000);
        var service = PriceAndRefundPolicy.ApplyDiscount(5_000_000, 2_000);
        Assert.Equal(8_000_000, menu);
        Assert.Equal(4_000_000, service);
        var branch = Guid.NewGuid();
        var city = Guid.NewGuid();
        var coupon = new CouponTerms(true, city, branch, Clock.AddHours(-1), Clock.AddHours(1), false, false,
            0, 10_000, null, 5_000);
        var order = new CouponQuoteInput(city, branch, Clock, menu, service, true, false, true, 1, 1, 10_000);
        Assert.Equal(12_000_000, GrowthPromotionPolicy.QuoteCoupon(coupon, order).TotalRial);
        Assert.Equal(8_000_000, GrowthPromotionPolicy.QuoteCoupon(coupon,
            order with { AcceptedServicePayableRial = 0, ServiceConsentVerified = false }).TotalRial);
        Assert.Equal(CampaignOutcome.Ineligible, GrowthPromotionPolicy.QuoteCoupon(coupon, order with { ServiceConsentVerified = false }).Outcome);
    }
}
