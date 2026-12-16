using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CatalogModelTests
{
    [Fact]
    public void SchemaGeneratesBranchScopedRelationshipsAndVersionRules()
    {
        var options = new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=localhost;Database=Kafe2_SchemaOnly;Integrated Security=true")
            .Options;
        using var db = new KafeDbContext(options);
        var sql = db.Database.GenerateCreateScript();
        Assert.Contains("CK_MenuVariant_Stock", sql);
        Assert.Contains("CK_BranchOffer_Review", sql);
        Assert.Contains("CK_CommissionTier_RateAndRange", sql);
        Assert.Contains("WHERE [EffectiveUntilUtc] IS NULL", sql);
        Assert.Contains("FOREIGN KEY ([BranchId], [CategoryId]) REFERENCES [MenuCategories] ([BranchId], [Id])", sql);
    }
}
