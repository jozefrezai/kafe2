using Kafe2.Application.Growth;
using Xunit;

public class SponsoredCheckoutFundingTests
{
    [Fact]
    public void Separates_customer_funding_and_sponsors()
    {
        var result=SponsoredCheckoutFunding.Freeze(new(CampaignOutcome.Accepted,100000,10000,90000,6000,4000),20000);
        Assert.Equal(SponsoredPlanOutcome.Ready,result.Outcome);
        Assert.Equal(new SponsoredFunding(100000,20000,70000,6000,4000),result.Plan);
        Assert.True(SponsoredCheckoutFunding.Matches(result.Plan!,20000,70000,6000,4000));
    }

    [Theory]
    [InlineData(99_999,10_000,90_000,6000,4000,0,SponsoredPlanOutcome.MoneyMismatch)]
    [InlineData(100_000,10_000,90_000,6000,3999,0,SponsoredPlanOutcome.MoneyMismatch)]
    [InlineData(100_000,10_000,90_000,6000,4000,90_001,SponsoredPlanOutcome.Invalid)]
    [InlineData(10_000,10_000,0,6000,4000,0,SponsoredPlanOutcome.ZeroCustomerPaymentUnsupported)]
    [InlineData(1,1,1,long.MaxValue,1,0,SponsoredPlanOutcome.MoneyMismatch)]
    public void Rejects_inconsistent_or_unsupported_amounts(long gross,long discount,long due,long site,long branch,long wallet,SponsoredPlanOutcome expected)
    {
        var actual=SponsoredCheckoutFunding.Freeze(new(CampaignOutcome.Accepted,gross,discount,due,site,branch),wallet);
        Assert.Equal(expected,actual.Outcome);
        Assert.Null(actual.Plan);
    }

    [Fact]
    public void DoesNotSubstitute_sponsor_funds_for_customer_money_or_the_wrong_sponsor()
    {
        var plan=new SponsoredFunding(100000,20000,70000,6000,4000);
        Assert.False(SponsoredCheckoutFunding.Matches(plan,20000,80000,0,0));
        Assert.False(SponsoredCheckoutFunding.Matches(plan,20000,70000,5000,5000));
        Assert.False(SponsoredCheckoutFunding.Matches(plan,19999,70001,6000,4000));
    }

    [Fact]
    public void Reads_only_accepted_server_quotes()
    {
        var result=SponsoredCheckoutFunding.Freeze(new(CampaignOutcome.Budget,100000,10000,90000,6000,4000),0);
        Assert.Equal(SponsoredPlanOutcome.Invalid,result.Outcome);
    }
}

