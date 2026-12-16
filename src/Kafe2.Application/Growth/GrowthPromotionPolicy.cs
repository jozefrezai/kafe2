using System.Numerics;

namespace Kafe2.Application.Growth;

public enum CampaignOutcome { Invalid, Disabled, OutsideScope, TimeClosed, Ineligible, Capacity, Budget, NoCharge, Accepted }
public enum AdRateKind { Timed=1, Click=2, ImpressionsPerThousand=3, Purchase=4 }
public sealed record CouponTerms(bool Enabled, Guid CityId, Guid? BranchId, DateTimeOffset StartsUtc, DateTimeOffset EndsUtc,
    bool Stackable, bool FirstPurchaseOnly, long MinimumOrderRial, long? FixedRial, int? BasisPoints, int SiteFundingBasisPoints);
public sealed record CouponQuoteInput(Guid CityId, Guid BranchId, DateTimeOffset UtcNow, long MenuPayableRial,
    long AcceptedServicePayableRial, bool ServiceConsentVerified, bool HasOtherCode, bool IsFirstVerifiedPurchase,
    int AvailableTotalUses, int AvailableCustomerUses, long AvailableCampaignBudgetRial);
public readonly record struct CouponQuote(CampaignOutcome Outcome, long TotalRial=0, long DiscountRial=0,
    long CustomerRial=0, long SiteRial=0, long BranchRial=0);
public sealed record AdChargeInput(bool Enabled, bool Validated, bool AlreadyBilled, AdRateKind Billing, long UnitPriceRial,
    long PreviousValidUnits, long NewValidUnits, long RemainingBudgetRial, DateTimeOffset EventUtc,
    DateTimeOffset StartsUtc, DateTimeOffset EndsUtc, DateTimeOffset? AttributedClickUtc, int AttributionMinutes);
public readonly record struct AdChargeQuote(CampaignOutcome Outcome, long Rial=0);

/// <summary>Quotes only; persistence must acquire the campaign lock and repeat eligibility at checkout.</summary>
public static class GrowthPromotionPolicy
{
    public static CouponQuote QuoteCoupon(CouponTerms terms,CouponQuoteInput input)
    {
        if(terms.CityId==Guid.Empty||terms.BranchId==Guid.Empty||input.CityId==Guid.Empty||input.BranchId==Guid.Empty||
            !Utc(terms.StartsUtc,terms.EndsUtc,input.UtcNow)||terms.EndsUtc<=terms.StartsUtc||terms.MinimumOrderRial<0||
            input.MenuPayableRial<0||input.AcceptedServicePayableRial<0||
            input.AvailableCampaignBudgetRial<0||terms.SiteFundingBasisPoints is <0 or >10000||
            !((terms.FixedRial is >0&&terms.BasisPoints is null)||(terms.FixedRial is null&&terms.BasisPoints is >=1 and <=10000)))
            return new(CampaignOutcome.Invalid);
        if(!terms.Enabled)return new(CampaignOutcome.Disabled);
        if(terms.CityId!=input.CityId||terms.BranchId.HasValue&&terms.BranchId!=input.BranchId)
            return new(CampaignOutcome.OutsideScope);
        if(input.UtcNow<terms.StartsUtc||input.UtcNow>=terms.EndsUtc)return new(CampaignOutcome.TimeClosed);
        if(input.AcceptedServicePayableRial>0&&!input.ServiceConsentVerified||
            input.HasOtherCode&&!terms.Stackable||terms.FirstPurchaseOnly&&!input.IsFirstVerifiedPurchase)
            return new(CampaignOutcome.Ineligible);
        if(input.AvailableTotalUses<=0||input.AvailableCustomerUses<=0)return new(CampaignOutcome.Capacity);
        var gross=(BigInteger)input.MenuPayableRial+input.AcceptedServicePayableRial;
        if(gross>long.MaxValue)return new(CampaignOutcome.Invalid);
        if(gross<=0||gross<terms.MinimumOrderRial)return new(CampaignOutcome.Ineligible);
        var cut=BigInteger.Min(gross,terms.FixedRial is { } fixedRial ? fixedRial : Round(gross,terms.BasisPoints!.Value));
        if(cut<=0)return new(CampaignOutcome.NoCharge);
        if(cut>input.AvailableCampaignBudgetRial)return new(CampaignOutcome.Budget);
        var site=Round(cut,terms.SiteFundingBasisPoints);
        return new(CampaignOutcome.Accepted,(long)gross,(long)cut,(long)(gross-cut),(long)site,(long)(cut-site));
    }

    public static AdChargeQuote QuoteAdvertising(AdChargeInput x)
    {
        if(!Enum.IsDefined(x.Billing)||x.UnitPriceRial<=0||x.PreviousValidUnits<0||x.NewValidUnits<0||
            x.RemainingBudgetRial<0||x.AttributionMinutes<=0||x.EndsUtc<=x.StartsUtc||
            !Utc(x.EventUtc,x.StartsUtc,x.EndsUtc)||(x.AttributedClickUtc is { } click&&click.Offset!=TimeSpan.Zero))
            return new(CampaignOutcome.Invalid);
        if(!x.Enabled)return new(CampaignOutcome.Disabled);
        if(x.EventUtc<x.StartsUtc||x.EventUtc>=x.EndsUtc)return new(CampaignOutcome.TimeClosed);
        if(!x.Validated||x.AlreadyBilled)return new(CampaignOutcome.NoCharge);
        if(x.Billing==AdRateKind.Purchase&&
            (x.AttributedClickUtc is not { } link||link>x.EventUtc||x.EventUtc-link>TimeSpan.FromMinutes(x.AttributionMinutes)))
            return new(CampaignOutcome.Ineligible);
        var units=x.Billing==AdRateKind.ImpressionsPerThousand
            ? ((BigInteger)x.PreviousValidUnits+x.NewValidUnits)/1000-x.PreviousValidUnits/1000
            : new BigInteger(x.NewValidUnits);
        var charge=units*x.UnitPriceRial;
        if(charge==0)return new(CampaignOutcome.NoCharge);
        if(charge>x.RemainingBudgetRial)return new(CampaignOutcome.Budget);
        return new(CampaignOutcome.Accepted,(long)charge);
    }

    private static BigInteger Round(BigInteger nominal,int bps)=>(nominal*bps+5000)/10000;
    private static bool Utc(params DateTimeOffset[] values)=>values.All(x=>x.Offset==TimeSpan.Zero);
}

