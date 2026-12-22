using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class GlobalOfferFloorTests
{
    private readonly Guid actor = Guid.NewGuid();
    private readonly RolePermission grant = new() { RoleId = Guid.NewGuid(), PermissionKey = "Offers.Policy" };
    private ScopedRoleAssignment Global() => new() { Id = Guid.NewGuid(), UserId = actor, RoleId = grant.RoleId };
    private const OrganizationPortalRole Manager = OrganizationPortalRole.Manager;

    [Fact]
    public void OnlyGlobalPolicyManagerCanAppend()
    {
        var initial = GlobalOfferFloor.Initial;
        var assignment = Global();
        void Denied(OrganizationPortalRole portal, ScopedRoleAssignment? scope, RolePermission? permission)
        {
            var result = initial.Plan(actor, portal, scope, permission, 0, 12m);
            Assert.Equal(FloorChange.Forbidden, result.Result);
            Assert.Null(result.Next);
        }
        Denied(OrganizationPortalRole.Owner, assignment, grant);
        Denied(OrganizationPortalRole.Marketer, assignment, grant);
        Denied(Manager, null, grant);
        Denied(Manager, assignment, null);
        Denied(Manager, assignment, new RolePermission { RoleId = grant.RoleId, PermissionKey = "Offers.Review" });
        Denied(Manager, assignment, new RolePermission { RoleId = Guid.NewGuid(), PermissionKey = grant.PermissionKey });
        assignment.CityId = Guid.NewGuid();
        Denied(Manager, assignment, grant);
        assignment.CityId = null;
        assignment.BranchId = Guid.NewGuid();
        Denied(Manager, assignment, grant);
        assignment.BranchId = null;
        assignment.UserId = Guid.NewGuid();
        Denied(Manager, assignment, grant);
    }

    [Fact]
    public void RevisionsPreserveHistoryAndCheckStalenessBeforeNoOp()
    {
        var initial = GlobalOfferFloor.Initial;
        var change = initial.Plan(actor, Manager, Global(), grant, 0, 12.50m);
        Assert.Equal(FloorChange.Append, change.Result);
        var next = Assert.IsType<GlobalOfferFloor>(change.Next);
        Assert.Equal(new GlobalOfferFloor(1, 1250), next);
        Assert.Equal(new GlobalOfferFloor(0, 1000), initial);
        Assert.Equal(FloorChange.Stale, next.Plan(actor, Manager, Global(), grant, 0, 12.5m).Result);
        Assert.Equal(FloorChange.Stale, next.Plan(actor, Manager, Global(), grant, 0, 13m).Result);
        Assert.Equal(FloorChange.Unchanged, next.Plan(actor, Manager, Global(), grant, 1, 12.5m).Result);
        Assert.Equal(FloorChange.Invalid, new GlobalOfferFloor(int.MaxValue, 1250)
            .Plan(actor, Manager, Global(), grant, int.MaxValue, 13m).Result);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("-1", 0)]
    [InlineData("12.501", 0)]
    [InlineData("100.01", 0)]
    [InlineData("0.01", 1)]
    [InlineData("99.99", 9999)]
    [InlineData("100", 10000)]
    public void ExactBasisPoints(string input, int expected)
    {
        var percent = decimal.Parse(input, System.Globalization.CultureInfo.InvariantCulture);
        var result = GlobalOfferFloor.Initial.Plan(actor, Manager, Global(), grant, 0, percent);
        Assert.Equal(expected == 0 ? FloorChange.Invalid : FloorChange.Append, result.Result);
        Assert.Equal(expected == 0 ? (GlobalOfferFloor?)null : new GlobalOfferFloor(1, expected), result.Next);
    }
}
