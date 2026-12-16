using System.Numerics;

namespace Kafe2.Application.Growth;

public enum AttributionRule { RejectOverlap=1, PreferReferrer=2, PreferMarketer=3, AllowBoth=4 }
public enum AttributionReason { None, ReferrerOnly, MarketerOnly, SamePerson, PolicyRejectsOverlap, ReferrerPreferred, MarketerPreferred, BothAllowed }
public readonly record struct AttributionDecision(Guid? Referrer,Guid? Marketer,AttributionReason Reason);
public enum MarketerAwardStatus { Invalid, Disabled, NotDue, NoFunding, Accepted }
public sealed record MarketerAwardInput(bool Enabled,DateTimeOffset FromUtc,DateTimeOffset UntilUtc,
    DateTimeOffset SaleFinalizedUtc,bool Verified,bool FirstBranchSale,long SiteCommissionRial,long FirstSaleFixedRial,
    int ContinuingBasisPoints,long AuthorizedBudgetRial);
public readonly record struct MarketerAwardQuote(MarketerAwardStatus Status,long FirstSaleRial=0,long ContinuingRial=0);

public static class MarketerRewardPolicy
{
    public static AttributionDecision Attribute(Guid customer,Guid? referrer,Guid? marketer,AttributionRule rule)
    {
        if(customer==Guid.Empty||!Enum.IsDefined(rule))return new(null,null,AttributionReason.None);
        if(referrer==Guid.Empty||referrer==customer)referrer=null;
        if(marketer==Guid.Empty||marketer==customer)marketer=null;
        if(referrer is not { } r)return marketer is { } m?new(null,m,AttributionReason.MarketerOnly):new(null,null,AttributionReason.None);
        if(marketer is not { } market)return new(r,null,AttributionReason.ReferrerOnly);
        if(r==market)return new(null,null,AttributionReason.SamePerson);
        return rule switch
        {
            AttributionRule.PreferReferrer=>new(r,null,AttributionReason.ReferrerPreferred),
            AttributionRule.PreferMarketer=>new(null,market,AttributionReason.MarketerPreferred),
            AttributionRule.AllowBoth=>new(r,market,AttributionReason.BothAllowed),
            _=>new(null,null,AttributionReason.PolicyRejectsOverlap)
        };
    }

    public static MarketerAwardQuote Quote(MarketerAwardInput x)
    {
        if(x.FromUtc.Offset!=TimeSpan.Zero||x.UntilUtc.Offset!=TimeSpan.Zero||x.SaleFinalizedUtc.Offset!=TimeSpan.Zero||
            x.UntilUtc<=x.FromUtc||x.FirstSaleFixedRial<0||x.SiteCommissionRial<0||x.AuthorizedBudgetRial<0||
            x.ContinuingBasisPoints is <0 or >10000)return new(MarketerAwardStatus.Invalid);
        if(!x.Enabled)return new(MarketerAwardStatus.Disabled);
        if(!x.Verified||x.SaleFinalizedUtc<x.FromUtc||x.SaleFinalizedUtc>=x.UntilUtc)return new(MarketerAwardStatus.NotDue);
        var first=x.FirstBranchSale?x.FirstSaleFixedRial:0;
        var continuing=((BigInteger)x.SiteCommissionRial*x.ContinuingBasisPoints+5000)/10000;
        if(first+continuing>x.AuthorizedBudgetRial)return new(MarketerAwardStatus.NoFunding);
        return first==0&&continuing==0?new(MarketerAwardStatus.NotDue):new(MarketerAwardStatus.Accepted,first,(long)continuing);
    }
}

