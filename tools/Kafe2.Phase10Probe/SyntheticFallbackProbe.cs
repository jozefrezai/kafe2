using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;

internal static class SyntheticFallbackProbe
{
    internal static async Task Run(KafeRestaurantWebDbContext v3,KafeDbContext core,TimeProvider clock,Guid branch,
        Guid prompt,RestaurantModelCompareRequest request,string safeChoice)
    {
        var free=Guid.NewGuid();var paid=Guid.NewGuid();
        await v3.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.ModelProviderRevisions(Id,BranchId,Purpose,ProviderCode,ModelCode,Revision,Priority,PromptVersionId,
                DailyRialCap,DailyUnitCap,MaxRialPerCall,RetentionDays,SandboxOnly)
            VALUES({free},{branch},1,'aaa-local-free','sandbox/free',1,9,{prompt},0,300,0,30,1),
                  ({paid},{branch},1,'aaa-local-paid','sandbox/paid',1,0,{prompt},80,300,60,30,1);
            """);
        var budget=new TrustedModelBudget(500,2000);
        var paymentCount=await core.Set<PurchasePayment>().CountAsync();
        var adapter=new FakeAdapter((c,_)=>c.Id==free
            ?Task.FromException<SyntheticReply>(new TimeoutException())
            :Task.FromResult(new SyntheticReply(safeChoice,5,20)));
        var service=new RestaurantSyntheticModelFallback(v3,core,clock,budget,adapter);
        var requestId=Guid.NewGuid();
        var result=await service.TryCompareAsync(branch,requestId,request,preferFree:true);
        Check(result.State==SyntheticSuggestionState.Compared && result.Offers.Single().IndicativeRial==6_400_000 &&
            adapter.Seen.SequenceEqual([free,paid]),"provider timeout tries a second synthetic adapter and verifies server price");
        Check((await service.TryCompareAsync(branch,requestId,request,true)).State==SyntheticSuggestionState.Duplicate &&
            adapter.Seen.Count==2,"replayed request does not invoke any synthetic provider again");

        var stopped=new FakeAdapter((_,_)=>throw new InvalidOperationException("adapter must not be used"));
        var budgetLimited=new RestaurantSyntheticModelFallback(v3,core,clock,new(0,2000),stopped);
        Check((await budgetLimited.TryCompareAsync(branch,Guid.NewGuid(),request)).State==SyntheticSuggestionState.BudgetExceeded &&
            (await service.TryCompareAsync(branch,Guid.NewGuid(),request with {CityId=Guid.NewGuid()})).State==SyntheticSuggestionState.Invalid &&
            stopped.Seen.Count==0 && adapter.Seen.Count==2,"budget and branch scope are both checked before executing an adapter");

        var invalid=new FakeAdapter((c,_)=>Task.FromResult(c.Id==free
             ?new SyntheticReply("""{"action":"issue-refund"}""",3,0)
             :new SyntheticReply(safeChoice,5,20)));
        var masked=new RestaurantSyntheticModelFallback(v3,core,clock,budget,invalid);
        Check((await masked.TryCompareAsync(branch,Guid.NewGuid(),request,true)).State==SyntheticSuggestionState.Compared &&
            invalid.Seen.SequenceEqual([free,paid]),"untrusted action is rejected and backup stays advisory only");

        var factory=new KafeRestaurantWebDesignFactory();
        await using var a=factory.CreateDbContext([]);
        await using var b=factory.CreateDbContext([]);
        var left=new SyntheticModelBudget(a,clock,budget);
        var right=new SyntheticModelBudget(b,clock,budget);
        // Keep the 60 per-call cap intact. Forty remaining daily units of this budget can authorize only one request.
        var holds=await Task.WhenAll(left.ReserveAsync(branch,1,paid,Guid.NewGuid(),1,12,30),
            right.ReserveAsync(branch,1,paid,Guid.NewGuid(),1,12,30));
        var active=holds.Single(x=>x.Decision==SyntheticBudgetDecision.Reserved);
        Check(holds.Count(x=>x.Decision==SyntheticBudgetDecision.BudgetExceeded)==1,
            "concurrent calls cannot overbook the same remaining synthetic budget");
        Check(await left.SettleAsync(branch,active.ReservationId,null,null,SandboxModelOutcome.Unavailable,1)==SyntheticBudgetDecision.Settled &&
            await right.SettleAsync(branch,active.ReservationId,0,0,SandboxModelOutcome.Succeeded,null)==SyntheticBudgetDecision.Duplicate,
            "unknown usage accounts for the upper bound once, a repeated settlement cannot release it");
        var totals=(await v3.Database.SqlQuery<Usage>($"""
            SELECT SpentRial,ReservedRial,UsedUnits,ReservedUnits FROM v3.ModelUsageDays
            WHERE ProviderRevisionId={paid} AND UtcDay={DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)}
            """).ToListAsync()).Single();
        Check(totals.SpentRial==70 && totals.ReservedRial==0 && totals.ReservedUnits==0 &&
            await core.Set<PurchasePayment>().CountAsync()==paymentCount,
            "actual and conservative synthetic charges reconcile without creating a reservation payment");
    }
    private sealed record Usage(long SpentRial,long ReservedRial,long UsedUnits,long ReservedUnits);
    private sealed class FakeAdapter(Func<SyntheticCandidate,CancellationToken,Task<SyntheticReply>> call):IRestaurantSyntheticAdapter
    {
        internal List<Guid> Seen {get;}=[];
        public Task<SyntheticReply> TryAsync(SyntheticCandidate candidate,CancellationToken ct)
        { Seen.Add(candidate.Id); return call(candidate,ct); }
    }
    private static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException(label);
        Console.WriteLine("PASS: "+label);
    }
}