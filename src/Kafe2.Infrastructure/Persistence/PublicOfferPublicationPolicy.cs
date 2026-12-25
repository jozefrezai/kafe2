namespace Kafe2.Infrastructure.Persistence;

/// <summary>Business discount validity is independent of readiness to publish a zero-due order.
/// The temporary interlock is source-only: no configurable switch bypasses normal checkout acceptance.</summary>
public static class PublicOfferPublicationPolicy
{
    public const int FullDiscountBasisPoints = 10_000;

    // Release only after normal authenticated zero-due checkout, capacity, stock,
    // financial proof and downstream lifecycle are accepted on one exact version.
    public static bool ZeroDueNormalCheckoutAccepted => false;
    public static int HighestPubliclyEligibleBasisPoints =>
        ZeroDueNormalCheckoutAccepted ? FullDiscountBasisPoints : FullDiscountBasisPoints - 1;

    public static bool IsBusinessValid(int minimumBasisPoints,int discountBasisPoints) =>
        minimumBasisPoints is >= 1 and <= FullDiscountBasisPoints &&
        discountBasisPoints >= minimumBasisPoints && discountBasisPoints <= FullDiscountBasisPoints;

    public static bool CanPublish(int minimumBasisPoints,int discountBasisPoints) =>
        IsBusinessValid(minimumBasisPoints,discountBasisPoints) &&
        discountBasisPoints <= HighestPubliclyEligibleBasisPoints;
}
