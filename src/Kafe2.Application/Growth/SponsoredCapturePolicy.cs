namespace Kafe2.Application.Growth;

public enum SponsoredCaptureOutcome { Invalid, Waiting, Declined, NeedsReview, LateReceipt, Accepted, Replayed }
public enum SponsoredProviderStatus { Unknown, Declined, Verified }
public sealed record SponsoredCaptureHold(Guid Checkout,Guid Customer,Guid Payment,Guid Coupon,DateTimeOffset CreatedUtc,DateTimeOffset ExpiresUtc,
    SponsoredFunding Funding);
public sealed record SponsoredCaptureEvidence(Guid Checkout,Guid Customer,Guid Payment,Guid Coupon,SponsoredProviderStatus Status,
    Guid? Receipt,DateTimeOffset? ConfirmedUtc,long Wallet,long Gateway,long SiteReserved,long BranchReserved);
public sealed record SponsoredPriorCapture(Guid Checkout,Guid Receipt);

/// <summary>Guard for the future single-transaction writer. Failures never become a ledger entry here.</summary>
public static class SponsoredCapturePolicy
{
    public static SponsoredCaptureOutcome Check(SponsoredCaptureHold h,SponsoredCaptureEvidence e,DateTimeOffset now,
        SponsoredPriorCapture? prior=null)
    {
        if(h.Checkout==Guid.Empty||h.Customer==Guid.Empty||h.Payment==Guid.Empty||h.Coupon==Guid.Empty||
            now.Offset!=TimeSpan.Zero||h.CreatedUtc.Offset!=TimeSpan.Zero||h.ExpiresUtc.Offset!=TimeSpan.Zero||
            h.ExpiresUtc<=h.CreatedUtc||h.CreatedUtc>now||!Enum.IsDefined(e.Status)||
            h.Checkout!=e.Checkout||h.Customer!=e.Customer||h.Payment!=e.Payment||h.Coupon!=e.Coupon)
            return SponsoredCaptureOutcome.Invalid;
        if(prior is not null)
        {
            if(e.Status==SponsoredProviderStatus.Verified&&prior.Checkout==h.Checkout&&prior.Receipt!=Guid.Empty&&
                e.Receipt==prior.Receipt&&e.ConfirmedUtc is {Offset.Ticks:0} acceptedAt&&acceptedAt>=h.CreatedUtc&&acceptedAt<h.ExpiresUtc&&
                acceptedAt<=now&&SponsoredCheckoutFunding.Matches(h.Funding,e.Wallet,e.Gateway,e.SiteReserved,e.BranchReserved))
                return SponsoredCaptureOutcome.Replayed;
            return SponsoredCaptureOutcome.NeedsReview;
        }
        if(e.Status==SponsoredProviderStatus.Unknown)return SponsoredCaptureOutcome.Waiting;
        if(e.Status==SponsoredProviderStatus.Declined)
            return e.Receipt.HasValue||e.ConfirmedUtc.HasValue||e.Wallet!=0||e.Gateway!=0?SponsoredCaptureOutcome.NeedsReview:SponsoredCaptureOutcome.Declined;
        if(e.Receipt is not { } receipt||receipt==Guid.Empty||e.ConfirmedUtc is not { } at||at.Offset!=TimeSpan.Zero||
            at<h.CreatedUtc||at>now||!SponsoredCheckoutFunding.Matches(h.Funding,e.Wallet,e.Gateway,e.SiteReserved,e.BranchReserved))
            return SponsoredCaptureOutcome.NeedsReview;
        return at>=h.ExpiresUtc?SponsoredCaptureOutcome.LateReceipt:SponsoredCaptureOutcome.Accepted;
    }
}

