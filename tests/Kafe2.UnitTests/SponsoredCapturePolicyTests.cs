using Kafe2.Application.Growth;
using Xunit;

public class SponsoredCapturePolicyTests
{
    private static readonly DateTimeOffset Clock=new(2026,12,14,12,0,0,TimeSpan.Zero);
    private static readonly SponsoredCaptureHold Hold=new(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Clock.AddMinutes(-5),Clock.AddMinutes(5),
        new SponsoredFunding(100000,20000,70000,6000,4000));
    private static SponsoredCaptureEvidence Sample()=>new(Hold.Checkout,Hold.Customer,Hold.Payment,Hold.Coupon,SponsoredProviderStatus.Verified,
        Guid.NewGuid(),Clock.AddSeconds(-1),20000,70000,6000,4000);

    [Fact]
    public void Only_correlated_and_matching_evidence_is_accepted()
    {
        var e=Sample();
        Assert.Equal(SponsoredCaptureOutcome.Accepted,SponsoredCapturePolicy.Check(Hold,e,Clock));
        Assert.Equal(SponsoredCaptureOutcome.Invalid,SponsoredCapturePolicy.Check(Hold,e with {Coupon=Guid.NewGuid()},Clock));
        Assert.Equal(SponsoredCaptureOutcome.Invalid,SponsoredCapturePolicy.Check(Hold,e with {Customer=Guid.NewGuid()},Clock));
        Assert.Equal(SponsoredCaptureOutcome.NeedsReview,SponsoredCapturePolicy.Check(Hold,e with {Gateway=80000},Clock));
        Assert.Equal(SponsoredCaptureOutcome.NeedsReview,SponsoredCapturePolicy.Check(Hold,e with {SiteReserved=4000,BranchReserved=6000},Clock));
    }

    [Fact]
    public void Unknown_declined_and_late_never_count_as_accepted()
    {
        var e=Sample();
        Assert.Equal(SponsoredCaptureOutcome.Waiting,SponsoredCapturePolicy.Check(Hold,e with {Status=SponsoredProviderStatus.Unknown,Receipt=null,ConfirmedUtc=null},Clock));
        Assert.Equal(SponsoredCaptureOutcome.Declined,SponsoredCapturePolicy.Check(Hold,e with {Status=SponsoredProviderStatus.Declined,Receipt=null,ConfirmedUtc=null,Wallet=0,Gateway=0},Clock));
        Assert.Equal(SponsoredCaptureOutcome.NeedsReview,SponsoredCapturePolicy.Check(Hold,e with {Status=SponsoredProviderStatus.Declined},Clock));
        Assert.Equal(SponsoredCaptureOutcome.LateReceipt,SponsoredCapturePolicy.Check(Hold,e with {ConfirmedUtc=Hold.ExpiresUtc},Hold.ExpiresUtc));
    }

    [Fact]
    public void Exact_replay_can_be_reported_after_expiry_but_mismatch_goes_to_review()
    {
        var e=Sample();
        var old=new SponsoredPriorCapture(Hold.Checkout,e.Receipt!.Value);
        Assert.Equal(SponsoredCaptureOutcome.Replayed,SponsoredCapturePolicy.Check(Hold,e,Clock.AddHours(3),old));
        Assert.Equal(SponsoredCaptureOutcome.NeedsReview,SponsoredCapturePolicy.Check(Hold,e with {Receipt=Guid.NewGuid()},Clock,old));
        Assert.Equal(SponsoredCaptureOutcome.NeedsReview,SponsoredCapturePolicy.Check(Hold,e with {Wallet=0},Clock,old));
    }
}

