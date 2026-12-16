namespace Kafe2.Application.Growth;

public enum SponsoredPlanOutcome { Invalid, MoneyMismatch, ZeroCustomerPaymentUnsupported, Ready }
public sealed record SponsoredFunding(long Gross,long Wallet,long Gateway,long SiteSponsor,long BranchSponsor)
{
    public long CustomerDue=>checked(Wallet+Gateway);
    public long Coupon=>checked(SiteSponsor+BranchSponsor);
}
public sealed record SponsoredPlanResult(SponsoredPlanOutcome Outcome,SponsoredFunding? Plan=null);

/// <summary>Pure proposal for a separate sponsored settlement. Does not authorize payment or alter V1 orders.</summary>
public static class SponsoredCheckoutFunding
{
    public static SponsoredPlanResult Freeze(CouponQuote trustedQuote,long requestedWallet)
    {
        if(trustedQuote.Outcome!=CampaignOutcome.Accepted||trustedQuote.TotalRial<=0||trustedQuote.DiscountRial<=0||
            trustedQuote.CustomerRial<0||trustedQuote.SiteRial<0||trustedQuote.BranchRial<0||requestedWallet<0)
            return new(SponsoredPlanOutcome.Invalid);
        try{
            if(checked(trustedQuote.SiteRial+trustedQuote.BranchRial)!=trustedQuote.DiscountRial||
                checked(trustedQuote.CustomerRial+trustedQuote.DiscountRial)!=trustedQuote.TotalRial)
                return new(SponsoredPlanOutcome.MoneyMismatch);
            if(trustedQuote.CustomerRial==0)return new(SponsoredPlanOutcome.ZeroCustomerPaymentUnsupported);
            if(requestedWallet>trustedQuote.CustomerRial)return new(SponsoredPlanOutcome.Invalid);
            return new(SponsoredPlanOutcome.Ready,new(trustedQuote.TotalRial,requestedWallet,
                checked(trustedQuote.CustomerRial-requestedWallet),trustedQuote.SiteRial,trustedQuote.BranchRial));
        }catch(OverflowException){return new(SponsoredPlanOutcome.MoneyMismatch);}
    }

    public static bool Matches(SponsoredFunding plan,long independentlyVerifiedWallet,long independentlyVerifiedGateway,
        long independentlyReservedSite,long independentlyReservedBranch)
    {
        if(plan is null||plan.Gross<=0||plan.Wallet<0||plan.Gateway<0||plan.SiteSponsor<0||plan.BranchSponsor<0||
            plan.Wallet!=independentlyVerifiedWallet||plan.Gateway!=independentlyVerifiedGateway||
            plan.SiteSponsor!=independentlyReservedSite||plan.BranchSponsor!=independentlyReservedBranch)return false;
        try{return plan.CustomerDue>0&&plan.Coupon>0&&checked(plan.CustomerDue+plan.Coupon)==plan.Gross;}
        catch(OverflowException){return false;}
    }
}

