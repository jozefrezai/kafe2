using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class GlobalOfferFloorStoreTests
{
    private static KafeDbContext Context() => new(new DbContextOptionsBuilder<KafeDbContext>()
        .UseSqlServer("Server=offline.invalid;Database=Offline;Integrated Security=true").Options);

    [Fact]
    public void MigrationGeneratesGuardedHistoryScriptsOffline()
    {
        using var db = Context();
        const string previous = "20261220230000_AddUi13ManagerLayouts";
        const string current = "20261222000000_AddGlobalOfferFloorRevisions";
        var migrator = db.GetService<IMigrator>();
        var up = migrator.GenerateScript(previous, current);
        Assert.Contains("CREATE TABLE dbo.GlobalOfferFloorRevisions", up);
        Assert.Contains("UNIQUE (ChangedById, RequestId)", up);
        Assert.Contains("BETWEEN 1 AND 10000", up);
        Assert.Contains("INSTEAD OF UPDATE, DELETE", up);
        Assert.DoesNotContain("CityId", up);
        var down = migrator.GenerateScript(current, previous);
        Assert.Contains("Cannot discard offer floor history", down);
        Assert.Contains("DROP TABLE dbo.GlobalOfferFloorRevisions", down);
    }

    [Fact]
    public async Task MutationReadWithoutTransactionFailsBeforeConnection()
    {
        await using var db = Context();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new GlobalOfferFloorStore(db, TimeProvider.System).ReadForMutationAsync());
    }

    [Fact]
    public async Task WrongPortalAndEmptyRequestFailBeforeOpeningConnection()
    {
        await using var db = Context();
        var store = new GlobalOfferFloorStore(db, TimeProvider.System);
        var actor = new OrganizationSessionPrincipal(Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(1));
        Assert.Equal(FloorWrite.Forbidden, (await store.AppendAsync(actor, OrganizationPortalRole.Owner,
            Guid.NewGuid(), 0, 12m)).Status);
        Assert.Equal(FloorWrite.Invalid, (await store.AppendAsync(actor, OrganizationPortalRole.Manager,
            Guid.Empty, 0, 12m)).Status);
        Assert.Equal(FloorWrite.Invalid, (await store.AppendAsync(actor, OrganizationPortalRole.Manager,
            Guid.NewGuid(), 0, 12.001m)).Status);
        var sessions = new OrganizationSessions(db, TimeProvider.System,
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(),
            new Microsoft.AspNetCore.Identity.PasswordHasher<KafeUser>());
        Assert.Equal(FloorWrite.Unauthorized, (await store.AppendForManagerAsync(sessions, null,
            Guid.NewGuid(), 0, 12m)).Status);
        Assert.Equal(FloorWrite.Unauthorized, (await store.AppendForManagerAsync(sessions, new string('x', 64),
            Guid.NewGuid(), 0, 12m)).Status);
    }
}
