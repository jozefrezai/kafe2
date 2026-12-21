namespace Kafe2.Application.Offers;

public enum OfferApprovalCheck
{
    Eligible,
    InvalidProof,
    MissingPolicy,
    AmbiguousPolicy,
    InvalidPolicy,
    InactivePolicy,
    StalePolicy,
    StaleOffer,
    OutsideRange
}

/// <summary>One persisted, authoritative candidate for the offer's actual city, never provided by the caller.</summary>
public readonly record struct OfferApprovalPolicy(Guid CityId, long Revision, bool Active,
    int MinimumBasisPoints, int? MaximumBasisPoints);

/// <summary>Expected identity/version only. Does not confer a permission or choose policy/rates.</summary>
public readonly record struct OfferApprovalProof(Guid CityId, long PolicyRevision, ReadOnlyMemory<byte> OfferVersion);

public static class OfferApprovalPolicyEvaluator
{
    private const int InitialFloorBps = 1_000;
    private const int CheckoutExclusiveUpperBoundBps = 10_000;
    private const int SqlRowVersionByteLength = 8;

    public static OfferApprovalCheck Evaluate(Guid actualCityId, int actualDiscountBasisPoints,
        ReadOnlySpan<byte> actualOfferVersion, OfferApprovalProof proof,
        IReadOnlyList<OfferApprovalPolicy> authoritativeCityCandidates)
    {
        ArgumentNullException.ThrowIfNull(authoritativeCityCandidates);
        if (actualCityId == Guid.Empty || proof.CityId != actualCityId || proof.PolicyRevision <= 0 ||
            proof.OfferVersion.Length != SqlRowVersionByteLength)
            return OfferApprovalCheck.InvalidProof;
        if (authoritativeCityCandidates.Count == 0) return OfferApprovalCheck.MissingPolicy;
        if (authoritativeCityCandidates.Count != 1) return OfferApprovalCheck.AmbiguousPolicy;

        var policy = authoritativeCityCandidates[0];
        if (policy.CityId != actualCityId || policy.Revision <= 0)
            return OfferApprovalCheck.InvalidPolicy;
        if (!policy.Active) return OfferApprovalCheck.InactivePolicy;
        if (policy.MaximumBasisPoints is not int maximum || policy.MinimumBasisPoints < InitialFloorBps ||
            maximum < policy.MinimumBasisPoints || maximum >= CheckoutExclusiveUpperBoundBps)
            return OfferApprovalCheck.InvalidPolicy;
        if (policy.Revision != proof.PolicyRevision) return OfferApprovalCheck.StalePolicy;
        if (actualOfferVersion.Length != SqlRowVersionByteLength || !actualOfferVersion.SequenceEqual(proof.OfferVersion.Span))
            return OfferApprovalCheck.StaleOffer;
        return actualDiscountBasisPoints >= policy.MinimumBasisPoints && actualDiscountBasisPoints <= maximum
            ? OfferApprovalCheck.Eligible : OfferApprovalCheck.OutsideRange;
    }
}
