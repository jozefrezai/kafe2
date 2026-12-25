using Kafe2.Domain.Trading;

namespace Kafe2.Infrastructure.Persistence;

public enum FloorChange { Forbidden, Invalid, Stale, Unchanged, Append }

public readonly record struct GlobalOfferFloor(int Revision, int MinimumBasisPoints)
{
    public const string Permission = "Offers.Policy";
    public static GlobalOfferFloor Initial { get; } = new(0, new CheckoutPolicy().MinimumDiscountBasisPoints);

    // Caller supplies authenticated server identity and matching persisted grant under the global policy lock.
    public (FloorChange Result, GlobalOfferFloor? Next) Plan(Guid actor, OrganizationPortalRole portal,
        ScopedRoleAssignment? assignment, RolePermission? grant, int expectedRevision, decimal percent)
    {
        if (portal != OrganizationPortalRole.Manager || actor == Guid.Empty ||
            assignment is not { CityId: null, BranchId: null } || assignment.UserId != actor ||
            assignment.RoleId == Guid.Empty || grant is null || grant.RoleId != assignment.RoleId ||
            grant.PermissionKey != Permission)
            return (FloorChange.Forbidden, null);
        if (Revision < 0 || expectedRevision < 0 || MinimumBasisPoints is < 1 or > 10_000 ||
            (Revision == 0 && this != Initial) || percent is <= 0 or > 100 ||
            decimal.Round(percent, 2) != percent)
            return (FloorChange.Invalid, null);
        if (Revision != expectedRevision) return (FloorChange.Stale, null);
        var bps = (int)(percent * 100m);
        if (bps == MinimumBasisPoints) return (FloorChange.Unchanged, null);
        if (Revision == int.MaxValue) return (FloorChange.Invalid, null);
        return (FloorChange.Append, new GlobalOfferFloor(Revision + 1, bps));
    }
}
