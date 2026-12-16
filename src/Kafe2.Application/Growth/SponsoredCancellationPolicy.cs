using Kafe2.Application.Finance;

namespace Kafe2.Application.Growth;

public enum SponsoredCancellationOutcome { Invalid, TooLate, Ready }
public sealed record SponsoredCancellationQuote(SponsoredCancellationOutcome Outcome,long CustomerWalletRial=0,
    long SiteBudgetRial=0,long BranchBudgetRial=0,bool CouponReusable=false,long RetainedCustomerRial=0);

/// <summary>Versioned cancellation rule: never refund sponsor funds into the customer's wallet.</summary>
public static class SponsoredCancellationPolicy
{
    public const int Revision=1;
    public static SponsoredCancellationQuote Quote(SponsoredFunding settled,DateTimeOffset reservationBeginsUtc,DateTimeOffset nowUtc,
        DateTimeOffset couponEndsUtc,bool couponStillEnabled,CancellationRates approvedRates)
    {
        if(settled is null||approvedRates is null||reservationBeginsUtc.Offset!=TimeSpan.Zero||nowUtc.Offset!=TimeSpan.Zero||
            couponEndsUtc.Offset!=TimeSpan.Zero||reservationBeginsUtc<=DateTimeOffset.UnixEpoch||nowUtc<=DateTimeOffset.UnixEpoch||
            !SponsoredCheckoutFunding.Matches(settled,settled.Wallet,settled.Gateway,settled.SiteSponsor,settled.BranchSponsor))
            return new(SponsoredCancellationOutcome.Invalid);
        if(nowUtc>=reservationBeginsUtc)return new(SponsoredCancellationOutcome.TooLate);
        try
        {
            var paid=settled.CustomerDue;
            var refund=PriceAndRefundPolicy.CustomerCancellation(reservationBeginsUtc,nowUtc,paid,approvedRates).WalletReturnRial;
            return new(SponsoredCancellationOutcome.Ready,refund,settled.SiteSponsor,settled.BranchSponsor,
                couponStillEnabled&&nowUtc<couponEndsUtc,checked(paid-refund));
        }
        catch(ArgumentOutOfRangeException){return new(SponsoredCancellationOutcome.Invalid);}
    }
}

