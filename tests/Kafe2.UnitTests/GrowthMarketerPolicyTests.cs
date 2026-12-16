using Kafe2.Application.Growth;
using Xunit;
namespace Kafe2.UnitTests;

public sealed class GrowthMarketerPolicyTests
{
    private static readonly DateTimeOffset Now=new(2026,12,14,9,0,0,TimeSpan.Zero);
    [Fact]
    public void SeparateFirstSaleAndCommissionShareUseTheSameBudgetGuard()
    {
        var x=new MarketerAwardInput(true,Now.AddDays(-1),Now.AddDays(1),Now,true,true,50000,15000,1000,20000);
        Assert.Equal(new MarketerAwardQuote(MarketerAwardStatus.Accepted,15000,5000),MarketerRewardPolicy.Quote(x));
        Assert.Equal(new MarketerAwardQuote(MarketerAwardStatus.Accepted,0,5000),MarketerRewardPolicy.Quote(x with {FirstBranchSale=false}));
        Assert.Equal(MarketerAwardStatus.NoFunding,MarketerRewardPolicy.Quote(x with {AuthorizedBudgetRial=19999}).Status);
        Assert.Equal(MarketerAwardStatus.NotDue,MarketerRewardPolicy.Quote(x with {SaleFinalizedUtc=x.UntilUtc}).Status);
        Assert.Equal(MarketerAwardStatus.NotDue,MarketerRewardPolicy.Quote(x with {Verified=false}).Status);
    }
    [Fact]
    public void SelfAttributionNeverPaysAndOverlapExplainsItsDecision()
    {
        var buyer=Guid.NewGuid();var friend=Guid.NewGuid();var marketer=Guid.NewGuid();
        Assert.Equal(new AttributionDecision(null,marketer,AttributionReason.MarketerOnly),MarketerRewardPolicy.Attribute(buyer,buyer,marketer,AttributionRule.AllowBoth));
        Assert.Equal(new AttributionDecision(null,null,AttributionReason.SamePerson),MarketerRewardPolicy.Attribute(buyer,friend,friend,AttributionRule.AllowBoth));
        Assert.Equal(new AttributionDecision(friend,null,AttributionReason.ReferrerPreferred),MarketerRewardPolicy.Attribute(buyer,friend,marketer,AttributionRule.PreferReferrer));
        Assert.Equal(new AttributionDecision(friend,marketer,AttributionReason.BothAllowed),MarketerRewardPolicy.Attribute(buyer,friend,marketer,AttributionRule.AllowBoth));
    }
}

