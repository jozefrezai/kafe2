using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class IntegrationPriorityLocalDbTests
{
    [LocalDbFact]
    public async Task RankedSandboxUsesLatestRowsAndNeverUsesAnotherScopeOrLiveProvider()
    {
        await using var db=Phase02SqlFixture.Context();
        var data=await Phase02SqlFixture.AddOrderAsync(db);
        var city=await db.Branches.Where(b=>b.Id==data.Branch).Select(b=>b.CityId).SingleAsync();
        var now=Phase02SqlFixture.Noon;
        var clock=new Phase02SqlFixture.FixedClock(now);
        const string main="mock-payment", backup="mock-payment-backup";
        IntegrationRevision Row(string provider,int priority,int revision,bool enabled=true,bool branch=true,string env="Sandbox")=>
            new(){Id=Guid.NewGuid(),Kind=IntegrationKind.Payment,ProviderKey=provider,EnvironmentName=env,
                CityId=branch?null:city,BranchId=branch?data.Branch:null,Priority=priority,Revision=revision,
                Enabled=enabled,EffectiveUtc=now,PublicSettingsJson="{\"TimeoutSeconds\":8,\"Options\":{\"AmountUnit\":1}}"};
        db.AddRange(Row(backup,0,1,branch:false),Row(main,20,1),Row(main,0,1,enabled:false,env:"Live"));
        await db.SaveChangesAsync();
        var rank=new SandboxIntegrationRanker(db,clock);
        var result=await rank.ReadAsync(IntegrationKind.Payment,data.Branch);
        Assert.Equal(main,Assert.Single(result).Provider);
        db.Add(Row(backup,1,1));
        await db.SaveChangesAsync();
        result=await rank.ReadAsync(IntegrationKind.Payment,data.Branch);
        Assert.Equal(new[]{1,20},result.Select(r=>r.Priority));
        Assert.All(result,r=>Assert.True(r.Enabled));
        Assert.Equal(main,(await new IntegrationConfigurationWriter(db,clock).ResolveSandboxAsync(IntegrationKind.Payment,data.Branch))!.Provider);
        db.Add(Row(backup,1,2,enabled:false));
        await db.SaveChangesAsync();
        result=await rank.ReadAsync(IntegrationKind.Payment,data.Branch);
        Assert.False(result[0].Enabled);
        Assert.Equal(2,result[0].Revision);
        Assert.Equal(main,result.First(x=>x.Enabled).Provider);
        Assert.Empty(await rank.ReadAsync(IntegrationKind.Payment,Guid.NewGuid()));
    }
}
