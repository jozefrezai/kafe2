using Kafe2.Application.Offers;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class OfferApprovalPolicyEvaluatorTests
{
    private static readonly Guid City = Guid.Parse("951dbc9a-d531-4a56-ac67-77255d11ad28");
    private static readonly Guid OtherCity = Guid.Parse("1bcc4484-d461-4577-9716-0495c098a158");
    private static readonly byte[] Version = [1, 2, 3, 4, 5, 6, 7, 8];
    // All values below are fixtures; none is a production ceiling or fallback.
    private static readonly OfferApprovalPolicy Active = new(City, 7, true, 1_000, 2_500);
    private static OfferApprovalProof Proof() => new(City, 7, Version.ToArray());
    private static OfferApprovalCheck Check(int discount, params OfferApprovalPolicy[] rows) =>
        OfferApprovalPolicyEvaluator.Evaluate(City, discount, Version, Proof(), rows);

    [Theory]
    [InlineData(0, OfferApprovalCheck.OutsideRange)]
    [InlineData(999, OfferApprovalCheck.OutsideRange)]
    [InlineData(1000, OfferApprovalCheck.Eligible)]
    [InlineData(2500, OfferApprovalCheck.Eligible)]
    [InlineData(2501, OfferApprovalCheck.OutsideRange)]
    [InlineData(10000, OfferApprovalCheck.OutsideRange)]
    public void ActualDiscountMustMeetBothExplicitInclusiveBounds(int discount, OfferApprovalCheck expected) =>
        Assert.Equal(expected, Check(discount, Active));

    [Theory]
    [InlineData(1000, null)]
    [InlineData(0, 2500)]
    [InlineData(999, 2500)]
    [InlineData(1500, 1499)]
    [InlineData(1000, 10000)]
    [InlineData(10000, 10000)]
    public void InvalidOrMissingCeilingHasNoFallback(int minimum, int? maximum) =>
        Assert.Equal(OfferApprovalCheck.InvalidPolicy, Check(1000,
            Active with { MinimumBasisPoints = minimum, MaximumBasisPoints = maximum }));

    [Fact]
    public void NoPolicyInactivePolicyAndAmbiguousPolicyDoNotAuthorize()
    {
        Assert.Equal(OfferApprovalCheck.MissingPolicy, Check(1000));
        Assert.Equal(OfferApprovalCheck.InactivePolicy, Check(1000, Active with { Active = false }));
        Assert.Equal(OfferApprovalCheck.AmbiguousPolicy, Check(1000, Active, Active));
        Assert.Equal(OfferApprovalCheck.AmbiguousPolicy, Check(1000, Active, Active with { Revision = 8 }));
        Assert.Equal(OfferApprovalCheck.InvalidPolicy, Check(1000, Active with { CityId = OtherCity }));
        Assert.Equal(OfferApprovalCheck.InvalidPolicy, Check(1000, Active with { CityId = Guid.Empty }));
        Assert.Equal(OfferApprovalCheck.InvalidPolicy, Check(1000, Active with { Revision = 0 }));
    }

    [Fact]
    public void ProofCannotSwitchCityOrSurvivePolicyOrOfferRevision()
    {
        Assert.Equal(OfferApprovalCheck.InvalidProof, OfferApprovalPolicyEvaluator.Evaluate(
            City, 1000, Version, Proof() with { CityId = OtherCity }, [Active]));
        Assert.Equal(OfferApprovalCheck.InvalidProof, OfferApprovalPolicyEvaluator.Evaluate(
            City, 1000, Version, Proof() with { PolicyRevision = 0 }, [Active]));
        Assert.Equal(OfferApprovalCheck.InvalidProof, OfferApprovalPolicyEvaluator.Evaluate(
            City, 1000, Version, Proof() with { OfferVersion = new byte[7] }, [Active]));
        Assert.Equal(OfferApprovalCheck.StalePolicy, Check(1000, Active with { Revision = 8 }));
        Assert.Equal(OfferApprovalCheck.StaleOffer, OfferApprovalPolicyEvaluator.Evaluate(
            City, 1000, [1, 2, 3, 4, 5, 6, 7, 9], Proof(), [Active]));
        Assert.Equal(OfferApprovalCheck.StaleOffer, OfferApprovalPolicyEvaluator.Evaluate(
            City, 1000, [], Proof(), [Active]));
    }

    [Fact]
    public void TightExplicitRangeAndTechnicalUpperBoundCanBeUsedOnlyWhenExplicit()
    {
        Assert.Equal(OfferApprovalCheck.Eligible, Check(1750,
            Active with { MinimumBasisPoints = 1750, MaximumBasisPoints = 1750 }));
        Assert.Equal(OfferApprovalCheck.OutsideRange, Check(1000,
            Active with { MinimumBasisPoints = 1750, MaximumBasisPoints = 1750 }));
        Assert.Equal(OfferApprovalCheck.Eligible, Check(9999, Active with { MaximumBasisPoints = 9999 }));
        Assert.Equal(OfferApprovalCheck.InvalidPolicy, Check(9999, Active with { MaximumBasisPoints = null }));
    }
}
