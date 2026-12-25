using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CafeRegistrationConsentStoreTests
{
    private static KafeDbContext Context() => new(new DbContextOptionsBuilder<KafeDbContext>()
        .UseSqlServer("Server=offline.invalid;Database=Offline;Integrated Security=true").Options);

    [Fact]
    public void MigrationStoresOnlyUniqueDigestAndPreservesClaimedHistory()
    {
        using var db = Context();
        var migrator = db.GetService<IMigrator>();
        const string previous = "20261222010000_AddZeroDueCheckoutProofs";
        const string current = "20261222020000_AddCafeRegistrationConsents";
        var up = migrator.GenerateScript(previous,current);
        Assert.Contains("TokenDigest binary(32) NOT NULL UNIQUE",up);
        Assert.Contains("WHERE ClaimedById IS NULL AND RevokedUtc IS NULL",up);
        Assert.Contains("BranchId uniqueidentifier NULL REFERENCES dbo.Branches(Id)",up);
        Assert.DoesNotContain("PhoneNumber",up);
        Assert.Contains("Cannot discard claimed cafe registration consents",migrator.GenerateScript(current,previous));
    }

    [Fact]
    public async Task InvalidInputFailsBeforeOpeningAnyConnection()
    {
        await using var db = Context();
        var store = new CafeRegistrationConsentStore(db,TimeProvider.System);
        Assert.Equal(CafeConsentOutcome.Unauthorized,(await store.IssueAsync(null!,null)).Outcome);
        Assert.Equal(CafeConsentOutcome.Unauthorized,(await store.IssueAsync(null!,new string('x',64))).Outcome);
        var city = Guid.NewGuid(); var bearer = OrganizationPortalBearer.Issue(OrganizationPortalRole.Marketer); var code = new string('B',64);
        Assert.Equal(CafeRecruitmentOutcome.Unauthorized,(await store.RegisterAsync(null!,null,code,city,"Cafe","Address",28,50)).Outcome);
        Assert.Equal(CafeRecruitmentOutcome.Invalid,(await store.RegisterAsync(null!,bearer,"bad",city,"Cafe","Address",28,50)).Outcome);
        Assert.Equal(CafeRecruitmentOutcome.Invalid,(await store.RegisterAsync(null!,bearer,code,city,"Cafe","Address",null,50)).Outcome);
        Assert.Equal(CafeRecruitmentOutcome.Invalid,(await store.RegisterAsync(null!,bearer,code,city,"Cafe","Address",91,50)).Outcome);
        Assert.Equal(CafeRecruitmentOutcome.Invalid,(await store.RegisterAsync(null!,bearer,code,city,"Cafe\n","Address",28,50)).Outcome);
    }

    [Fact]
    public void IssuedConsentDoesNotPrintSecret()
    {
        var result = new CafeConsentIssued(CafeConsentOutcome.Issued,new string('A',64),DateTimeOffset.UtcNow);
        Assert.DoesNotContain(result.Code!,result.ToString());
    }
}
