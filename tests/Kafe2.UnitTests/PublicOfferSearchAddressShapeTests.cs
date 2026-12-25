using System.Data;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

// Closed provider translation only. No SQL server or data access is needed.
public sealed class PublicOfferSearchAddressShapeTests
{
    private static KafeDbContext Context() => new(new DbContextOptionsBuilder<KafeDbContext>()
        .UseSqlServer("Server=offline.invalid;Database=OfflineOnly;Integrated Security=true;Connect Timeout=1").Options);
    private static readonly Guid City = Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static string Sql(KafeDbContext db, string? text, bool includeAddress, VenueType? venue = null)
        => PublicOfferSearch.Candidates(db, new OfferSearch(City, text, OfferSort.Name, null, null, VenueType: venue)
            { IncludePublicAddress = includeAddress }, text, new(2026, 12, 23), new(2026, 12, 22), new(12, 0), 1000).ToQueryString();

    [Theory]
    [InlineData("خیابان ساحلی")]
    [InlineData("کافه'_%[آدرس")]
    public void NormalOptInNormalizesOnlyThreeExistingPublicSearchFields(string text)
    {
        using var db = Context();
        var without = Sql(db, text, false);
        var with = Sql(db, text, true);
        Assert.DoesNotContain("REPLACE(", without);
        Assert.Contains("[b].[Name] LIKE", without);
        Assert.Contains("[b0].[PublicName] LIKE", without);
        Assert.DoesNotContain("[b].[Address] LIKE", without);
        foreach (var field in new[] { "[b].[Name]", "[b0].[PublicName]", "[b].[Address]" })
            Assert.Contains("REPLACE(REPLACE(REPLACE(" + field, with);
        Assert.Contains("ESCAPE", with); // Preserve parameterized literal substring treatment.
        Assert.Contains("N'ي', N'ی'", with);
        Assert.Contains("N'ى', N'ی'", with);
        Assert.Contains("N'ك', N'ک'", with);
        // All interlocks after the single text predicate (including offer/date/floor/order/limit)
        // must be byte-identical. The public branch prefix must also remain byte-identical.
        const string suffix = " AND [b1].[OwnerApproval]";
        var oldEnd = without.IndexOf(suffix, StringComparison.Ordinal);
        var newEnd = with.IndexOf(suffix, StringComparison.Ordinal);
        Assert.True(oldEnd >= 0 && newEnd >= 0);
        Assert.Equal(without[oldEnd..], with[newEnd..]);
        const string prefix = "[b].[Longitude] IS NOT NULL";
        var oldStart = without.IndexOf("WHERE ", StringComparison.Ordinal);
        var newStart = with.IndexOf("WHERE ", StringComparison.Ordinal);
        var oldPrefixEnd = without.IndexOf(prefix, oldStart, StringComparison.Ordinal);
        var newPrefixEnd = with.IndexOf(prefix, newStart, StringComparison.Ordinal);
        Assert.True(oldStart >= 0 && newStart >= 0 && oldPrefixEnd >= 0 && newPrefixEnd >= 0);
        Assert.Equal(without[oldStart..(oldPrefixEnd + prefix.Length)], with[newStart..(newPrefixEnd + prefix.Length)]);
        Assert.Contains("[b].[CityId]", with);
        Assert.Contains("[b].[IsSuspended]", with);
        Assert.Contains("[b1].[StoppedUtc] IS NULL", with);
        Assert.Contains("5001", with);
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void EmptyTextPreservesExactOriginalSql(string? text)
    {
        using var db = Context();
        Assert.Equal(Sql(db, text, false), Sql(db, text, true));
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    [Theory]
    [InlineData("کیان", "كيان")]
    [InlineData("کیان", "كىان")]
    [InlineData("کافه کیان'_%[", "كافه كيان'_%[")]
    public void ArabicVariantsTranslateToExactSameParameterizedQueryOnlyForNormalOptIn(string canonical, string alias)
    {
        using var db = Context();
        Assert.Equal(Sql(db, canonical, true), Sql(db, alias, true));
        Assert.NotEqual(Sql(db, canonical, false), Sql(db, alias, false));
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    [Fact]
    public void DefaultsDoNotOptLegacyCallersIntoAddressAndVenueIsStillScoped()
    {
        using var db = Context();
        Assert.False(new OfferSearch(City, "خیابان", OfferSort.Name, null, null).IncludePublicAddress);
        var withVenue = Sql(db, "خیابان", true, VenueType.Cafe);
        Assert.Contains("[b0].[Type]", withVenue);
        Assert.Contains("REPLACE(REPLACE(REPLACE([b].[Address]", withVenue);
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }
}
