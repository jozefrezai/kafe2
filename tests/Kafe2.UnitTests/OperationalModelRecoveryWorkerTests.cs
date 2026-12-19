using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class OperationalModelRecoveryWorkerTests
{
    [Fact]
    public void WorkerIsOffByDefaultAndRejectsAnUnverifiedEnvironmentOrDatabase()
    {
        var services=new ServiceCollection();
        const string test=@"Server=(localdb)\MSSQLLocalDB;Database=Kafe2_Demo_a1b2c3d4e5f6;Integrated Security=true";
        Assert.False(OperationalModelRecoveryProbe.TryRegister(services,"Production",test,"1","Kafe2_Demo_a1b2c3d4e5f6",TimeProvider.System));
        Assert.False(OperationalModelRecoveryProbe.TryRegister(services,"V3LocalProbe",test,null,"Kafe2_Demo_a1b2c3d4e5f6",TimeProvider.System));
        Assert.False(OperationalModelRecoveryProbe.TryRegister(services,"V3LocalProbe",test,"1","Kafe2_Demo_123456abcdef",TimeProvider.System));
        Assert.False(OperationalModelRecoveryProbe.TryRegister(services,"V3LocalProbe",
            test+";AttachDbFilename=C:\\not-a-clone.mdf","1","Kafe2_Demo_a1b2c3d4e5f6",TimeProvider.System));
        Assert.Empty(services);
    }

    [OperationalModelLedgerFact]
    public async Task HostedWorkerRecoversOnStartupAndStopsWithoutANetworkProvider()
    {
        var name=Environment.GetEnvironmentVariable("KAFE2_OPERATIONAL_LEDGER_DB");
        Assert.Equal(name,Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB"));
        Assert.Matches(@"\AKafe2_Demo_[a-f0-9]{12}\z",name!);
        var factory=new KafeRestaurantWebDesignFactory();
        await using var db=factory.CreateDbContext([]);
        var branches=await db.Database.SqlQueryRaw<Guid>("SELECT TOP(2) Id AS [Value] FROM dbo.Branches WHERE BusinessReview=1 AND OwnerAcceptance=1 ORDER BY Id").ToArrayAsync();
        Assert.Equal(2,branches.Length);
        var branch=branches[1];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.ModelOperationalBudgetPolicies(Id,BranchId,Purpose,Revision,Enabled,DailyRial,MonthlyRial,DailyUnits,MonthlyUnits)
            VALUES(NEWID(),{branch},2,1,1,200,200,500,500);
            """);
        var oldClock=new Frozen(TimeProvider.System.GetUtcNow().AddMinutes(-4));
        var ledger=new ModelOperationalBudgetLedger(db,oldClock);
        var draft=new RestaurantModelRouteDraft(branch,RestaurantModelPurpose.Support,RestaurantModelProvider.OpenAi,
            "fixture-worker",Guid.NewGuid(),Guid.NewGuid(),null,0,500,200,200,30);
        var v=new ModelRouteVerification(Guid.NewGuid(),draft,true,new string('0',64));
        var unsent=Assert.IsType<ModelBudgetHold>((await ledger.ReserveAsync(v,Guid.NewGuid(),1,50)).Hold);
        var claimed=Assert.IsType<ModelBudgetHold>((await ledger.ReserveAsync(v,Guid.NewGuid(),1,50)).Hold);
        Assert.True(await ledger.ClaimAsync(claimed));
        var b=Host.CreateApplicationBuilder(new HostApplicationBuilderSettings{EnvironmentName="V3LocalProbe"});
        Assert.True(OperationalModelRecoveryProbe.TryRegister(b.Services,b.Environment.EnvironmentName,db.Database.GetConnectionString()!,
            "1",name,TimeProvider.System));
        using var host=b.Build();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await host.StartAsync(timeout.Token);
        try
        {
            while(true)
            {
                var ready=(await db.Database.SqlQuery<int>($"""
                    SELECT COUNT(*) AS [Value] FROM v3.ModelOperationalBudgetLeases
                    WHERE (Id={unsent.Id} AND Outcome=3 AND SpentRial=0) OR (Id={claimed.Id} AND Outcome=2 AND SpentRial=30)
                    """).ToListAsync(timeout.Token)).Single();
                if(ready==2)break;
                await Task.Delay(60,timeout.Token);
            }
        }
        finally
        {
            using var shutdown=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await host.StopAsync(shutdown.Token);
        }
    }

    private sealed class Frozen(DateTimeOffset now):TimeProvider
    {
        public override DateTimeOffset GetUtcNow()=>now;
    }
}
