using Kafe2.Application.Finance;
using Kafe2.Application.Growth;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class SponsoredCancellationPolicyTests
{
    private static readonly DateTimeOffset Now=new(2026,12,14,12,0,0,TimeSpan.Zero);
    private static readonly CancellationRates Rates=new(10000,9000,7000,5000);
    private static readonly SponsoredFunding Paid=new(100000,20000,60000,12000,8000);

    [Fact]
    public void Full_refund_is_customer_payment_only_and_valid_coupon_is_reusable()
    {
        var x=SponsoredCancellationPolicy.Quote(Paid,Now.AddDays(2),Now,Now.AddDays(1),true,Rates);
        Assert.Equal(new SponsoredCancellationQuote(SponsoredCancellationOutcome.Ready,80000,12000,8000,true,0),x);
    }

    [Theory]
    [InlineData(3,56000,24000)]
    [InlineData(9,72000,8000)]
    [InlineData(1,40000,40000)]
    public void Partial_refund_uses_legacy_window_on_customer_payment_only(int hours,long refund,long left)
    {
        var x=SponsoredCancellationPolicy.Quote(Paid,Now.AddHours(hours),Now,Now.AddDays(1),true,Rates);
        Assert.Equal(new SponsoredCancellationQuote(SponsoredCancellationOutcome.Ready,refund,12000,8000,true,left),x);
    }

    [Theory]
    [InlineData(false,1)]
    [InlineData(true,0)]
    [InlineData(true,-1)]
    public void Expired_or_disabled_coupon_does_not_become_active(bool enabled,int seconds)
    {
        var x=SponsoredCancellationPolicy.Quote(Paid,Now.AddHours(2),Now,Now.AddSeconds(seconds),enabled,Rates);
        Assert.False(x.CouponReusable);
        Assert.Equal(12000,x.SiteBudgetRial);
        Assert.Equal(8000,x.BranchBudgetRial);
    }

    [Fact]
    public void Rejects_nonmatching_funding_and_no_show_is_not_a_customer_cancellation()
    {
        Assert.Equal(SponsoredCancellationOutcome.Invalid,
            SponsoredCancellationPolicy.Quote(Paid with {Gateway=80000},Now.AddHours(2),Now,Now.AddDays(1),true,Rates).Outcome);
        Assert.Equal(SponsoredCancellationOutcome.TooLate,
            SponsoredCancellationPolicy.Quote(Paid,Now,Now,Now.AddDays(1),true,Rates).Outcome);
    }
}

