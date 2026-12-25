using System.Data;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

// Closed provider translation and DTO inspection only; the server is never contacted.
public sealed class NormalPublicMenuCategoryShapeTests
{
    private static readonly Guid Branch = Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ClosedSqlJoinsOnlySameBranchCategoryAndKeepsExistingEligibilityOrderAndCap()
    {
        using var db = new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=offline.invalid;Database=OfflineOnly;Integrated Security=true;Connect Timeout=1").Options);
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
        var method = typeof(NormalPublicMenuReader).GetMethod("Candidates",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(method);
        var query = Assert.IsAssignableFrom<IQueryable<NormalPublicMenuVariant>>(method.Invoke(null, [db, Branch, Now]));
        var sql = query.ToQueryString();
        var item = Alias("MenuItems");
        var variant = Alias("MenuVariants");
        var price = Alias("MenuVariantPrices");
        var category = Alias("MenuCategories");
        Assert.Matches($@"{Regex.Escape(item)}\.\[BranchId\]\s*=\s*{Regex.Escape(variant)}\.\[BranchId\]\s+AND\s+{Regex.Escape(item)}\.\[Id\]\s*=\s*{Regex.Escape(variant)}\.\[ItemId\]", sql);
        Assert.Contains($"{variant}.[Id] = {price}.[VariantId]", sql);
        Assert.Matches($@"{Regex.Escape(item)}\.\[BranchId\]\s*=\s*{Regex.Escape(category)}\.\[BranchId\]\s+AND\s+{Regex.Escape(item)}\.\[CategoryId\]\s*=\s*{Regex.Escape(category)}\.\[Id\]", sql);

        var where = sql[sql.IndexOf("WHERE ", StringComparison.Ordinal)..];
        Assert.Matches($@"{Regex.Escape(item)}\.\[BranchId\]\s*=\s*@\w+", where);
        Assert.Matches($@"{Regex.Escape(item)}\.\[IsActive\]\s*=\s*(?:CAST\(1 AS bit\)|1)", where);
        Assert.Matches($@"{Regex.Escape(price)}\.\[EffectiveFromUtc\]\s*<=\s*@\w+", where);
        Assert.Contains($"{price}.[EffectiveUntilUtc] IS NULL", where);
        Assert.Matches($@"(?:@\w+\s*<\s*{Regex.Escape(price)}\.\[EffectiveUntilUtc\]|{Regex.Escape(price)}\.\[EffectiveUntilUtc\]\s*>\s*@\w+)", where);
        Assert.Matches($@"ORDER BY {Regex.Escape(item)}\.\[Name\]( ASC)?, {Regex.Escape(variant)}\.\[SizeName\]( ASC)?, {Regex.Escape(variant)}\.\[Id\]( ASC)?\s*;?\s*$", where);

        var top = Regex.Match(sql, @"SELECT TOP\((?<value>40|@\w+)\)");
        Assert.True(top.Success, sql);
        if (top.Groups["value"].Value.StartsWith('@'))
            Assert.Matches($@"DECLARE {Regex.Escape(top.Groups["value"].Value)} int = 40;", sql);
        var projection = sql[sql.IndexOf("SELECT ", StringComparison.Ordinal)..sql.IndexOf("FROM ", StringComparison.Ordinal)];
        var columns = Regex.Matches(projection, @"\[[^\]]+\]\.\[[^\]]+\]").Select(m => m.Value)
            .ToHashSet(StringComparer.Ordinal);
        Assert.True(columns.SetEquals(new[] { $"{variant}.[Id]", $"{item}.[Name]", $"{variant}.[SizeName]",
            $"{price}.[PriceRial]", $"{variant}.[StockOnHand]", $"{category}.[Name]" }), projection);
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);

        string Alias(string table)
        {
            var m = Regex.Match(sql, $@"(?:FROM|INNER JOIN) \[{table}\] AS (?<alias>\[[^\]]+\])");
            Assert.True(m.Success, sql);
            return m.Groups["alias"].Value;
        }
    }

    [Fact]
    public void OnlyOneNewPublicFieldContainsTheLiteralCategoryName()
    {
        const string literal = "<b>دسته</b>";
        var row = new NormalPublicMenuVariant(Branch, "Tea", "Cup", 500_000, false, literal);
        var json = JsonSerializer.SerializeToElement(row, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(new[] { "categoryName", "inStock", "name", "priceRial", "size", "variantId" },
            json.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.Equal(literal, json.GetProperty("categoryName").GetString());
        Assert.Equal(500_000L, json.GetProperty("priceRial").GetInt64());
        Assert.False(json.GetProperty("inStock").GetBoolean());
        Assert.DoesNotContain(typeof(PublicMenuVariant).GetProperties(), p => p.Name == "CategoryName");
    }

    [Fact]
    public void ModelRequiresSameBranchCategoryAndDoesNotDuplicateRows()
    {
        using var db = new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=offline.invalid;Database=OfflineOnly;Integrated Security=true;Connect Timeout=1").Options);
        var item = db.Model.FindEntityType(typeof(MenuItem))!;
        var category = db.Model.FindEntityType(typeof(MenuCategory))!;
        var fk = Assert.Single(item.GetForeignKeys(), x => x.PrincipalEntityType.ClrType == typeof(MenuCategory));
        Assert.True(fk.IsRequired);
        Assert.Equal(new[] { "BranchId", "CategoryId" }, fk.Properties.Select(p => p.Name));
        Assert.Equal(new[] { "BranchId", "Id" }, fk.PrincipalKey.Properties.Select(p => p.Name));
        Assert.Contains(category.GetIndexes(), i => i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "BranchId", "Name" }));
        Assert.Equal(120, category.FindProperty(nameof(MenuCategory.Name))!.GetMaxLength());
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }
}
