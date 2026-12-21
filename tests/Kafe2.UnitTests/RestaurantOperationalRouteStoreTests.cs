using System.Security.Cryptography;
using System.Text;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class RestaurantOperationalRouteStoreTests
{
    private sealed class Clock(DateTimeOffset now):TimeProvider
    {
        public override DateTimeOffset GetUtcNow()=>now;
    }
    private static string Digest(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    [OperationalModelLedgerFact]
    public async Task CurrentPersistedRevisionDeniesStaleApprovalAndSurvivesFreshContexts()
    {
        var name=Environment.GetEnvironmentVariable("KAFE2_OPERATIONAL_LEDGER_DB");
        if(name is null||name!=Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB")||
            !System.Text.RegularExpressions.Regex.IsMatch(name,@"\AKafe2_Demo_[a-f0-9]{12}\z"))
            throw new InvalidOperationException("Only a dedicated synthetic fixture is allowed.");
        var factory=new KafeRestaurantWebDesignFactory();
        await using var db=factory.CreateDbContext([]);
        var b=(await db.Database.SqlQueryRaw<Guid>(
            "SELECT TOP(1) Id AS [Value] FROM dbo.Branches ORDER BY Id").ToArrayAsync()).Single();
        var now=new DateTimeOffset(2026,12,16,11,30,0,TimeSpan.Zero);
        async Task<IReadOnlyList<OperationalDispatchSettings>> Read(RestaurantModelPurpose purpose=RestaurantModelPurpose.OwnerDraft,
            Guid? branch=null,DateTimeOffset? at=null,bool paid=true)
        {
            await using var reopened=factory.CreateDbContext([]);
            return await new RestaurantOperationalRouteStore(reopened,new Clock(at??now))
                .ResolveAsync(branch??b,purpose,true,paid);
        }
        async Task<Guid> Insert(int revision,byte state,bool matching=true)
        {
            var id=Guid.NewGuid();
            var issued=state==2?now.AddMinutes(-1):(DateTimeOffset?)null;
            var until=state==2?now.AddMinutes(1):(DateTimeOffset?)null;
            var promptHash=state==2?Digest("fixture prompt"):null;
            var envelopeHash=state==2?Digest(matching?"fixture opaque":"wrong"):null;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT v3.OperationalModelRoutes(Id,BranchId,Purpose,Provider,Revision,State,Model,PromptRevisionId,
                    Prompt,CloudflareAccount,Priority,DailyUnits,DailyRial,MonthlyRial,PerCallRial,
                    SlotId,LocatorId,Envelope,VerifiedUtc,ValidUntilUtc,PromptSha256,EnvelopeSha256)
                VALUES({id},{b},3,1,{revision},{state},N'fixture',NEWID(),N'fixture prompt',NULL,0,100,10,20,1,
                    NEWID(),NEWID(),N'fixture opaque',{issued},{until},{promptHash},{envelopeHash});
                """);
            return id;
        }
        Assert.Empty(await Read());
        var first=await Insert(1,2);
        Assert.Equal(first,Assert.Single(await Read()).Verification.ProviderRevisionId);
        Assert.Empty(await Read(RestaurantModelPurpose.Support));
        Assert.Empty(await Read(branch:Guid.NewGuid()));
        Assert.Empty(await Read(at:now.AddMinutes(1)));
        Assert.Empty(await Read(paid:false));
        await Insert(2,1);
        Assert.Empty(await Read());
        await Insert(3,2,false);
        Assert.Empty(await Read());
        var latest=await Insert(4,2);
        Assert.Equal(latest,Assert.Single(await Read()).Verification.ProviderRevisionId);
        await Insert(5,3);
        Assert.Empty(await Read());
        var immutable=await Assert.ThrowsAsync<SqlException>(()=>db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE v3.OperationalModelRoutes SET Priority=2 WHERE Id={first}"));
        Assert.Equal(51310,immutable.Number);
        var rollback=await Assert.ThrowsAsync<SqlException>(()=>db.GetService<IMigrator>()
            .MigrateAsync("20261216133000_ModelOperationalBudgetLedger"));
        Assert.Equal(51311,rollback.Number);
        Assert.Empty(await Read());
    }
}
