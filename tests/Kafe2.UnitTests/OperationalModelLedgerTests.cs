using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class OperationalModelLedgerFactAttribute:FactAttribute
{
    public OperationalModelLedgerFactAttribute()
    {
        if(Environment.GetEnvironmentVariable("KAFE2_OPERATIONAL_LEDGER_DB") is null)Skip="Requires a fresh isolated V3 fixture.";
    }
}

public sealed class OperationalModelLedgerTests
{
    private sealed class Clock(DateTimeOffset now):TimeProvider
    {
        internal DateTimeOffset Now {get;set;}=now;
        public override DateTimeOffset GetUtcNow()=>Now;
    }

    [OperationalModelLedgerFact]
    public async Task BudgetIsDurableAcrossPolicyRevisionsAndConcurrentDispatch()
    {
        var name=Environment.GetEnvironmentVariable("KAFE2_OPERATIONAL_LEDGER_DB");
        if(name is null||name!=Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB")||
            !System.Text.RegularExpressions.Regex.IsMatch(name,@"\AKafe2_Demo_[a-f0-9]{12}\z"))
            throw new InvalidOperationException("Only a dedicated synthetic fixture is allowed.");
        var factory=new KafeRestaurantWebDesignFactory();
        await using var db=factory.CreateDbContext([]);
        var b=(await db.Database.SqlQueryRaw<Guid>("SELECT TOP(1) Id AS [Value] FROM dbo.Branches WHERE BusinessReview=1 AND OwnerAcceptance=1 ORDER BY Id").ToArrayAsync()).Single();
        var now=new DateTimeOffset(2026,12,16,10,0,0,TimeSpan.Zero);
        var clock=new Clock(now);
        var ownerRoute=new RestaurantModelRouteDraft(b,RestaurantModelPurpose.Support,RestaurantModelProvider.OpenAi,
            "fixture-only",Guid.NewGuid(),Guid.NewGuid(),null,0,100,100,100,30);
        var verification=new ModelRouteVerification(Guid.NewGuid(),ownerRoute,true,new string('0',64));
        var ledger=new ModelOperationalBudgetLedger(db,clock);
        var requestId=Guid.NewGuid();
        Assert.Equal(OperationalBudgetDecision.Invalid,(await ledger.ReserveAsync(verification,requestId,1,7)).Decision);
        async Task Configure(int revision,bool enabled,byte purpose)=>
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT v3.ModelOperationalBudgetPolicies(Id,BranchId,Purpose,Revision,Enabled,DailyRial,MonthlyRial,DailyUnits,MonthlyUnits)
                VALUES(NEWID(),{b},{purpose},{revision},{enabled},40,60,10,30);
                """);
        await Configure(1,false,2);
        Assert.Equal(OperationalBudgetDecision.Invalid,(await ledger.ReserveAsync(verification,requestId,1,7)).Decision);
        await Configure(2,true,2);
        Assert.Equal(OperationalBudgetDecision.Invalid,(await ledger.ReserveAsync(verification with{ConnectionVerified=false},requestId,1,7)).Decision);
        Assert.Equal(OperationalBudgetDecision.Invalid,(await ledger.ReserveAsync(verification,requestId,2,7)).Decision);
        async Task<OperationalBudgetResult> Race()
        {
            await using var separate=factory.CreateDbContext([]);
            return await new ModelOperationalBudgetLedger(separate,clock).ReserveAsync(verification,Guid.NewGuid(),1,7);
        }
        var result=await Task.WhenAll(Enumerable.Range(0,6).Select(_=>Race()));
        var first=Assert.Single(result,x=>x.Decision==OperationalBudgetDecision.Reserved).Hold!;
        Assert.Equal(5,result.Count(x=>x.Decision==OperationalBudgetDecision.Exhausted));
        Assert.False(await ledger.ClaimAsync(first with{BranchId=Guid.NewGuid()}));
        Assert.False(await ledger.ClaimAsync(first with{ProviderRevisionId=Guid.NewGuid()}));
        Assert.False(await ledger.ClaimAsync(first with{RequestId=Guid.NewGuid()}));
        async Task<bool> Claim()
        {
            await using var separate=factory.CreateDbContext([]);
            return await new ModelOperationalBudgetLedger(separate,clock).ClaimAsync(first);
        }
        Assert.Single(await Task.WhenAll(Enumerable.Range(0,6).Select(_=>Claim())),x=>x);
        Assert.Equal(OperationalBudgetDecision.Invalid,await ledger.SettleAsync(first,OperationalMeterOutcome.Measured,8,31));
        Assert.Equal(OperationalBudgetDecision.Invalid,await ledger.SettleAsync(first,OperationalMeterOutcome.ExpiredUnsent,null,null));
        Assert.Equal(OperationalBudgetDecision.Settled,await ledger.SettleAsync(first,OperationalMeterOutcome.UnknownCharge,null,null));
        Assert.Equal(OperationalBudgetDecision.Duplicate,await ledger.SettleAsync(first,OperationalMeterOutcome.UnknownCharge,null,null));
        Assert.Equal(OperationalBudgetDecision.Invalid,(await ledger.ReserveAsync(verification,first.RequestId,2,4)).Decision);
        Assert.Equal(OperationalBudgetDecision.Duplicate,(await ledger.ReserveAsync(verification,first.RequestId,1,4)).Decision);
        await Configure(3,true,2);
        var replacement=verification with {ProviderRevisionId=Guid.NewGuid(),Draft=ownerRoute with{Provider=RestaurantModelProvider.OpenRouter}};
        Assert.Equal(OperationalBudgetDecision.Exhausted,(await ledger.ReserveAsync(replacement,Guid.NewGuid(),1,4)).Decision);

        // A new day opens daily capacity; the month still includes earlier spent and held amounts.
        clock.Now=now.AddDays(1);
        var second=(await ledger.ReserveAsync(replacement,Guid.NewGuid(),1,6)).Hold!;
        Assert.NotNull(second);
        clock.Now=now.AddDays(2);
        Assert.Equal(OperationalBudgetDecision.Exhausted,(await ledger.ReserveAsync(replacement,Guid.NewGuid(),1,3)).Decision);
        Assert.False(await ledger.ClaimAsync(second));
        Assert.Equal(OperationalBudgetDecision.Settled,await ledger.SettleAsync(second,OperationalMeterOutcome.ExpiredUnsent,null,null));
        var fallback=await ledger.ReserveAsync(replacement,second.RequestId,2,3);
        Assert.Equal(OperationalBudgetDecision.Reserved,fallback.Decision);
        await Configure(4,false,2);
        Assert.False(await ledger.ClaimAsync(fallback.Hold!));
        Assert.Equal(OperationalBudgetDecision.Invalid,(await ledger.ReserveAsync(verification,Guid.NewGuid(),1,3)).Decision);
        await Configure(1,true,1);
        var independent=verification with {Draft=ownerRoute with {Purpose=RestaurantModelPurpose.Discovery}};
        Assert.Equal(OperationalBudgetDecision.Reserved,(await ledger.ReserveAsync(independent,Guid.NewGuid(),1,3)).Decision);

        var totals=(await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM v3.ModelOperationalBudgetLeases
            WHERE Id={first.Id} AND Outcome=2 AND SpentRial=30 AND UsedUnits=7
            """).ToListAsync()).Single();
        Assert.Equal(1,totals);
        var changedPolicy=await Assert.ThrowsAsync<SqlException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE v3.ModelOperationalBudgetPolicies SET Enabled=1 WHERE BranchId={b} AND Purpose=2 AND Revision=4;
            """));
        Assert.Equal(51306,changedPolicy.Number);
        var rewrite=await Assert.ThrowsAsync<SqlException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE v3.ModelOperationalBudgetLeases SET Outcome=1,UsedUnits=0,SpentRial=0 WHERE Id={first.Id};
            """));
        Assert.Equal(51307,rewrite.Number);
        var e=await Assert.ThrowsAsync<SqlException>(()=>db.GetService<IMigrator>().MigrateAsync("20261216113000_SandboxModelDispatchClaim"));
        Assert.Equal(51305,e.Number);
        Assert.False(await ledger.ClaimAsync(first,requireCurrentProvider:ownerRoute.Provider));
        Assert.Equal(OperationalBudgetDecision.Invalid,
            (await ledger.ReserveAsync(verification,Guid.NewGuid(),2,3,requireDifferentPreviousProvider:true)).Decision);
        Assert.False(await ledger.ClaimAsync(first));
    }
}
