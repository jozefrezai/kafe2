using Kafe2.Application.Growth;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class GrowthPromotionPolicyTests
{
    private static readonly DateTimeOffset Now=new(2026,12,14,9,0,0,TimeSpan.Zero);
    private static readonly Guid City=Guid.NewGuid(), Branch=Guid.NewGuid();
    private static CouponTerms Terms=>new(true,City,Branch,Now.AddHours(-1),Now.AddHours(1),false,false,10_000,null,2000,6000);
    private static CouponQuoteInput Order=>new(City,Branch,Now,100_000,20_000,true,false,true,1,1,30_000);
    private static AdChargeInput Impressions=>new(true,true,false,AdRateKind.ImpressionsPerThousand,10000,999,1,10000,
        Now,Now.AddHours(-1),Now.AddHours(1),null,30);

    [Fact]
    public void CouponFundsBalanceAndOptionalServiceNeedsConsent()
    {
        var quote=GrowthPromotionPolicy.QuoteCoupon(Terms,Order);
        Assert.Equal(new CouponQuote(CampaignOutcome.Accepted,120000,24000,96000,14400,9600),quote);
        Assert.Equal(quote.TotalRial,quote.CustomerRial+quote.SiteRial+quote.BranchRial);
        Assert.Equal(CampaignOutcome.Ineligible,GrowthPromotionPolicy.QuoteCoupon(Terms,Order with {ServiceConsentVerified=false}).Outcome);
        Assert.Equal(CampaignOutcome.OutsideScope,GrowthPromotionPolicy.QuoteCoupon(Terms,Order with {CityId=Guid.NewGuid()}).Outcome);
        Assert.Equal(CampaignOutcome.Ineligible,GrowthPromotionPolicy.QuoteCoupon(Terms,Order with {HasOtherCode=true}).Outcome);
        Assert.Equal(CampaignOutcome.Capacity,GrowthPromotionPolicy.QuoteCoupon(Terms,Order with {AvailableCustomerUses=0}).Outcome);
        Assert.Equal(CampaignOutcome.Budget,GrowthPromotionPolicy.QuoteCoupon(Terms,Order with {AvailableCampaignBudgetRial=23999}).Outcome);
        Assert.Equal(CampaignOutcome.TimeClosed,GrowthPromotionPolicy.QuoteCoupon(Terms,Order with {UtcNow=Terms.EndsUtc}).Outcome);
    }

    [Fact]
    public void ImpressionThresholdRequiresFullThousandAndInvalidEventsSpendNothing()
    {
        Assert.Equal(new AdChargeQuote(CampaignOutcome.Accepted,10000),GrowthPromotionPolicy.QuoteAdvertising(Impressions));
        Assert.Equal(CampaignOutcome.NoCharge,GrowthPromotionPolicy.QuoteAdvertising(Impressions with {PreviousValidUnits=998}).Outcome);
        Assert.Equal(CampaignOutcome.NoCharge,GrowthPromotionPolicy.QuoteAdvertising(Impressions with {Validated=false}).Outcome);
        Assert.Equal(CampaignOutcome.NoCharge,GrowthPromotionPolicy.QuoteAdvertising(Impressions with {AlreadyBilled=true}).Outcome);
        Assert.Equal(CampaignOutcome.Disabled,GrowthPromotionPolicy.QuoteAdvertising(Impressions with {Enabled=false}).Outcome);
        Assert.Equal(CampaignOutcome.Budget,GrowthPromotionPolicy.QuoteAdvertising(Impressions with {RemainingBudgetRial=9999}).Outcome);
    }

    [Fact]
    public void AdvertisedSaleMustFallWithinTheVerifiedClickWindow()
    {
        var sale=Impressions with {Billing=AdRateKind.Purchase,AttributedClickUtc=Now.AddMinutes(-30)};
        Assert.Equal(CampaignOutcome.Accepted,GrowthPromotionPolicy.QuoteAdvertising(sale).Outcome);
        Assert.Equal(CampaignOutcome.Ineligible,GrowthPromotionPolicy.QuoteAdvertising(sale with {AttributedClickUtc=Now.AddMinutes(-31)}).Outcome);
        Assert.Equal(CampaignOutcome.Ineligible,GrowthPromotionPolicy.QuoteAdvertising(sale with {AttributedClickUtc=Now.AddSeconds(1)}).Outcome);
    }
}

