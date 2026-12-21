using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal static class ModelDispatchLedgerProbe
{
    internal static async Task Run(KafeRestaurantWebDesignFactory factory,Guid branch,Guid otherBranch)
    {
        await using var db=factory.CreateDbContext([]);
        var now=DateTimeOffset.Parse("2026-12-15T10:10:00Z");
        var clock=new FakeClock(now);
        var meter=new SyntheticModelBudget(db,clock,new(900,600));
        var revision=Guid.NewGuid();var prompt=Guid.NewGuid();var request=Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.ModelPromptVersions(Id,Purpose,Revision,TemplateArtifactId,TemplateDigest,CreatedUtc)
            VALUES({prompt},3,81,{Guid.NewGuid()},HASHBYTES('SHA2_256','dispatch-ledger-fixture'),{now});
            INSERT v3.ModelProviderRevisions(Id,BranchId,Purpose,ProviderCode,ModelCode,Revision,Priority,PromptVersionId,
                DailyRialCap,DailyUnitCap,MaxRialPerCall,RetentionDays,SandboxOnly)
            VALUES({revision},{branch},3,'fixture-dispatch-ledger','fixture:dispatch-ledger',1,20,{prompt},90,60,30,30,1);
            """);
        var reserve=await meter.ReserveAsync(branch,3,revision,request,1,7,30);
        Check(reserve.Decision==SyntheticBudgetDecision.Reserved &&
            await meter.ClaimDispatchAsync(otherBranch,3,revision,request,reserve.ReservationId)==SyntheticBudgetDecision.Invalid &&
            await meter.ClaimDispatchAsync(branch,2,revision,request,reserve.ReservationId)==SyntheticBudgetDecision.Invalid &&
            await meter.ClaimDispatchAsync(branch,3,revision,Guid.NewGuid(),reserve.ReservationId)==SyntheticBudgetDecision.Invalid,
            "dispatch ledger refuses a reservation from another branch, purpose or request");
        async Task<SyntheticBudgetDecision> Race()
        {
            await using var separate=factory.CreateDbContext([]);
            return await new SyntheticModelBudget(separate,clock,new(900,600))
                .ClaimDispatchAsync(branch,3,revision,request,reserve.ReservationId);
        }
        var winners=await Task.WhenAll(Enumerable.Range(0,8).Select(_=>Race()));
        Check(winners.Count(x=>x==SyntheticBudgetDecision.DispatchClaimed)==1 &&
            winners.Count(x=>x==SyntheticBudgetDecision.Duplicate)==7 &&
            await Race()==SyntheticBudgetDecision.Duplicate,
            "eight independent LocalDB connections and a fresh instance can claim the held attempt only once");
        var migrator=db.GetService<IMigrator>();
        try
        {
            await migrator.MigrateAsync("20261215104400_CentralTicketOrders");
            throw new InvalidOperationException("Rollback unexpectedly dropped unresolved dispatch.");
        }
        catch(SqlException e) when(e.Number==51296)
        {
            Check(true,"rollback refuses to erase an unresolved durable dispatch mark");
        }
        // Unknown response uses the full held ceiling and cannot be settled twice.
        Check(await meter.SettleAsync(branch,reserve.ReservationId,null,null,SandboxModelOutcome.Unavailable,1)==SyntheticBudgetDecision.Settled &&
            await meter.SettleAsync(branch,reserve.ReservationId,null,null,SandboxModelOutcome.Unavailable,1)==SyntheticBudgetDecision.Duplicate,
            "an unknown simulated dispatch is reconciled once at the reserved upper bound");
        var total=(await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM v3.ModelAttemptEvents
            WHERE RequestKey={reserve.ReservationId} AND Units=7 AND CostRial=30
            """).ToListAsync()).Single();
        await migrator.MigrateAsync("20261215104400_CentralTicketOrders");
        await db.Database.MigrateAsync();
        Check(total==1 && await Race()==SyntheticBudgetDecision.Duplicate,
            "rollback and re-upgrade preserve the settlement and cannot reopen the attempt");
        var expiredId=Guid.NewGuid();
        var expired=await meter.ReserveAsync(branch,3,revision,expiredId,1,5,0);
        var lateMeter=new SyntheticModelBudget(db,new FakeClock(now.AddSeconds(31)),new(900,600));
        Check(expired.Decision==SyntheticBudgetDecision.Reserved &&
            await lateMeter.ClaimDispatchAsync(branch,3,revision,expiredId,expired.ReservationId)==SyntheticBudgetDecision.Invalid,
            "expired reservation cannot be claimed even after reopening the SQL context");
        await meter.SettleAsync(branch,expired.ReservationId,0,0,SandboxModelOutcome.Rejected,1);
    }

    private static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException(label);
        Console.WriteLine("PASS: "+label);
    }
}

