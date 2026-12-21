using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class OperationalModelRecoveryTests
{
    private sealed class Clock(DateTimeOffset now):TimeProvider
    {
        internal DateTimeOffset Now {get;set;}=now;
        public override DateTimeOffset GetUtcNow()=>Now;
    }

    [OperationalModelLedgerFact]
    public async Task ReopensUnsentOnlyAndClosesUnknownOnceAcrossIndependentConnections()
    {
        var name=Environment.GetEnvironmentVariable("KAFE2_OPERATIONAL_LEDGER_DB");
        Assert.Equal(name,Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB"));
        Assert.Matches(@"\AKafe2_Demo_[a-f0-9]{12}\z",name!);
        var factory=new KafeRestaurantWebDesignFactory();
        await using var db=factory.CreateDbContext([]);
        var branches=await db.Database.SqlQueryRaw<Guid>("SELECT TOP(2) Id AS [Value] FROM dbo.Branches WHERE BusinessReview=1 AND OwnerAcceptance=1 ORDER BY Id").ToArrayAsync();
        Assert.Equal(2,branches.Length);
        var branch=branches[1]; // Independent of the dispatch integration fixture on the first branch.
        var other=branches[0];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.ModelOperationalBudgetPolicies(Id,BranchId,Purpose,Revision,Enabled,DailyRial,MonthlyRial,DailyUnits,MonthlyUnits)
            VALUES(NEWID(),{branch},3,1,1,90,90,500,500);
            """);
        var draft=new RestaurantModelRouteDraft(branch,RestaurantModelPurpose.OwnerDraft,RestaurantModelProvider.OpenAi,
            "fixture-recovery",Guid.NewGuid(),Guid.NewGuid(),null,0,500,90,90,30);
        var verification=new ModelRouteVerification(Guid.NewGuid(),draft,true,new string('0',64));
        var origin=new DateTimeOffset(2026,12,16,10,0,0,TimeSpan.Zero);
        var clock=new Clock(origin);
        var ledger=new ModelOperationalBudgetLedger(db,clock);
        async Task<ModelBudgetHold> Reserve()=>Assert.IsType<ModelBudgetHold>((await ledger.ReserveAsync(verification,Guid.NewGuid(),1,50)).Hold);
        var lost=await Reserve();
        var claimed=await Reserve();
        Assert.True(await ledger.ClaimAsync(claimed));
        var completed=await Reserve();
        Assert.True(await ledger.ClaimAsync(completed));
        Assert.Equal(OperationalBudgetDecision.Settled,await ledger.SettleAsync(completed,OperationalMeterOutcome.Measured,20,30));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>ledger.RecoverStaleAsync(branch,draft.Purpose,101));
        clock.Now=origin.AddSeconds(30);
        Assert.Equal(default,await ledger.RecoverStaleAsync(branch,draft.Purpose,100));
        clock.Now=origin.AddSeconds(31);
        Assert.Equal(default,await ledger.RecoverStaleAsync(branch,RestaurantModelPurpose.Support,100));
        Assert.Equal(default,await ledger.RecoverStaleAsync(other,RestaurantModelPurpose.OwnerDraft,100));
        Assert.Equal(new OperationalRecoveryBatch(1,0),await ledger.RecoverStaleAsync(branch,draft.Purpose,1));
        Assert.Equal(OperationalBudgetDecision.Reserved,(await ledger.ReserveAsync(verification,lost.RequestId,2,50)).Decision);
        clock.Now=origin.AddSeconds(92);
        async Task<OperationalRecoveryBatch> Recover()
        {
            await using var fresh=factory.CreateDbContext([]);
            return await new ModelOperationalBudgetLedger(fresh,clock).RecoverStaleAsync(branch,draft.Purpose,1);
        }
        var batches=await Task.WhenAll(Enumerable.Range(0,6).Select(_=>Recover()));
        Assert.Equal(1,batches.Sum(x=>x.ReleasedUnsent));
        Assert.Equal(1,batches.Sum(x=>x.RetainedUnknown));
        Assert.False(await ledger.ClaimAsync(claimed));
        Assert.Equal(OperationalBudgetDecision.Invalid,(await ledger.ReserveAsync(verification,claimed.RequestId,2,50)).Decision);
        Assert.Equal(OperationalBudgetDecision.Duplicate,await ledger.SettleAsync(claimed,OperationalMeterOutcome.Measured,1,1));
        var durable=(await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM v3.ModelOperationalBudgetLeases WHERE BranchId={branch} AND Purpose=3 AND
            ((Id={claimed.Id} AND Outcome=2 AND UsedUnits=50 AND SpentRial=30)
             OR (Id={lost.Id} AND Outcome=3 AND UsedUnits=0 AND SpentRial=0)
             OR (Id={completed.Id} AND Outcome=1 AND UsedUnits=20 AND SpentRial=30))
            """).ToListAsync()).Single();
        Assert.Equal(3,durable);
    }
}
