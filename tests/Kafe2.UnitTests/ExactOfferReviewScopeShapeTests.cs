using System.Data;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

// Provider translation only; this deliberately never opens a SQL connection.
public sealed class ExactOfferReviewScopeShapeTests
{
    [Fact]
    public void NormalOfferReviewUsesExactCanonicalGrantAndAllThreeScopes()
    {
        using var db = new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=offline.invalid;Database=OfflineOnly;Integrated Security=true;Connect Timeout=1").Options);
        var reader = new BranchAccessReader(db);
        var actor = Guid.Parse("11111111-2222-4333-8444-555555555555");
        var branch = Guid.Parse("22222222-3333-4444-8555-666666666666");
        var query = reader.ExactOfferReviewBranchIds(actor);
        var sql = query.ToQueryString();
        Assert.Contains("COLLATE Latin1_General_100_BIN2", sql);
        Assert.Contains("DATALENGTH(", sql);
        Assert.Contains("Offers.Review", sql);
        Assert.Contains("26", sql);
        Assert.Contains("ScopedRoleAssignments", sql);
        Assert.Contains("RolePermissions", sql);
        Assert.Contains("BranchId", sql);
        Assert.Contains("CityId", sql);
        Assert.Contains("UserId", sql);
        Assert.Contains("DISTINCT", sql);
        var oneBranch = query.Where(id => id == branch).ToQueryString();
        Assert.Contains(branch.ToString(), oneBranch, StringComparison.OrdinalIgnoreCase);
        var legacy = reader.ScopedBranchIds(actor, "Offers.Review").ToQueryString();
        Assert.DoesNotContain("COLLATE Latin1_General_100_BIN2", legacy);
        Assert.DoesNotContain("DATALENGTH(", legacy);
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }
}
