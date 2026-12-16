using System.Numerics;

namespace Kafe2.Application.Growth;

public enum GrowthAwardKind { PlatformClub=1, BranchClub=2, ReferralSender=3, ReferralRecipient=4, Birthday=5 }
public enum GrowthAwardOutcome { Disabled, BeforeActivation, UnverifiedSale, WrongOrder, MinimumNotMet, InsufficientFunding, Invalid, Awarded }

public sealed record GrowthAwardTerms(bool Enabled, DateTimeOffset? EnabledFromUtc, DateTimeOffset EffectiveFromUtc,
    DateTimeOffset? EffectiveUntilUtc, long? FixedRial, int? BasisPoints, long MinimumRial, long? CapRial);
public sealed record GrowthSaleBasis(Guid PurchaseId, Guid BuyerId, long EligibleNetRial, long AuthorizedFundingRial,
    DateTimeOffset FinalizedUtc, bool ConfirmedAndClosed, Guid? FirstEligiblePurchaseId);
public readonly record struct GrowthAwardResult(GrowthAwardOutcome Outcome, long Rial=0);

/// <summary>Pure reward policy. The persisted sale and sponsor authorization must be supplied by a trusted server service.</summary>
public static class GrowthAwardPolicy
{
    public static GrowthAwardResult ForSale(GrowthAwardKind kind, GrowthAwardTerms terms, GrowthSaleBasis sale)
    {
        if(kind is not (GrowthAwardKind.PlatformClub or GrowthAwardKind.BranchClub or GrowthAwardKind.ReferralSender or GrowthAwardKind.ReferralRecipient) ||
            sale.PurchaseId==Guid.Empty || sale.BuyerId==Guid.Empty || sale.EligibleNetRial<0 || sale.AuthorizedFundingRial<0 ||
            sale.FinalizedUtc.Offset!=TimeSpan.Zero || !Valid(terms))
            return new(GrowthAwardOutcome.Invalid);
        if(!terms.Enabled || terms.EnabledFromUtc is null)return new(GrowthAwardOutcome.Disabled);
        if(sale.FinalizedUtc<terms.EnabledFromUtc || sale.FinalizedUtc<terms.EffectiveFromUtc ||
            (terms.EffectiveUntilUtc is { } until && sale.FinalizedUtc>=until))
            return new(GrowthAwardOutcome.BeforeActivation);
        if(!sale.ConfirmedAndClosed)return new(GrowthAwardOutcome.UnverifiedSale);
        if(kind is GrowthAwardKind.ReferralSender or GrowthAwardKind.ReferralRecipient &&
            sale.FirstEligiblePurchaseId!=sale.PurchaseId)return new(GrowthAwardOutcome.WrongOrder);
        if(sale.EligibleNetRial<=0 || sale.EligibleNetRial<terms.MinimumRial)return new(GrowthAwardOutcome.MinimumNotMet);
        return Limit(terms,sale.EligibleNetRial,sale.AuthorizedFundingRial);
    }

    // The local date is determined by the trusted scheduling service and the period by the configured calendar.
    public static GrowthAwardResult Birthday(GrowthAwardTerms terms, DateTimeOffset observedUtc,
        bool isBirthdayInConfiguredCalendar, long authorizedFundingRial)
    {
        if(!Valid(terms)||observedUtc.Offset!=TimeSpan.Zero||terms.FixedRial is null||authorizedFundingRial<0)
            return new(GrowthAwardOutcome.Invalid);
        if(!terms.Enabled||terms.EnabledFromUtc is null)return new(GrowthAwardOutcome.Disabled);
        if(observedUtc<terms.EnabledFromUtc||observedUtc<terms.EffectiveFromUtc||
            (terms.EffectiveUntilUtc is { } until&&observedUtc>=until))
            return new(GrowthAwardOutcome.BeforeActivation);
        if(!isBirthdayInConfiguredCalendar)return new(GrowthAwardOutcome.WrongOrder);
        return Limit(terms,0,authorizedFundingRial);
    }

    public static string SaleEvent(Guid closingDocument, GrowthAwardKind kind)
    {
        if(closingDocument==Guid.Empty||kind is not (GrowthAwardKind.PlatformClub or GrowthAwardKind.BranchClub or
            GrowthAwardKind.ReferralSender or GrowthAwardKind.ReferralRecipient))throw new ArgumentOutOfRangeException(nameof(kind));
        // Independent award types use explicit event namespaces. Database uniqueness additionally includes program and beneficiary.
        return $"growth:v1:closed:{closingDocument:N}:{(int)kind}";
    }

    public static string BirthdayEvent(int calendarPeriod)
    {
        if(calendarPeriod is <1 or >9999)throw new ArgumentOutOfRangeException(nameof(calendarPeriod));
        return $"growth:v1:birthday:{calendarPeriod:D4}";
    }

    private static bool Valid(GrowthAwardTerms terms) =>
        terms.MinimumRial>=0 && (terms.CapRial is null or >0) &&
        terms.EffectiveFromUtc.Offset==TimeSpan.Zero &&
        (terms.EnabledFromUtc is null||terms.EnabledFromUtc.Value.Offset==TimeSpan.Zero) &&
        (terms.EffectiveUntilUtc is null||terms.EffectiveUntilUtc.Value.Offset==TimeSpan.Zero&&terms.EffectiveUntilUtc>terms.EffectiveFromUtc) &&
        ((terms.FixedRial is >0&&terms.BasisPoints is null)||(terms.FixedRial is null&&terms.BasisPoints is >=1 and <=10_000));

    private static GrowthAwardResult Limit(GrowthAwardTerms terms, long amount, long budget)
    {
        var figure=terms.FixedRial is { } fixedRial ? new BigInteger(fixedRial) :
            ((BigInteger)amount*terms.BasisPoints!.Value+5000)/10000;
        if(terms.CapRial is { } cap)figure=BigInteger.Min(figure,cap);
        if(figure<=0)return new(GrowthAwardOutcome.MinimumNotMet);
        return figure>budget?new(GrowthAwardOutcome.InsufficientFunding):new(GrowthAwardOutcome.Awarded,checked((long)figure));
    }
}

