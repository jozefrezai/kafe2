using Kafe2.Application.Growth;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class RiskProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>f.CreateDbContext([]);
        await using var target=Open();
        await using var v1=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        var excluded=await target.Set<AdvertisingFlight>().Select(x=>x.BranchId).Distinct().ToListAsync();
        var branch=await v1.Branches.Where(b=>!excluded.Contains(b.Id)).OrderBy(b=>b.Id).FirstAsync();
        var original=branch.BusinessReview;
        var manager=new KafeUser {Id=Guid.NewGuid()};var outsider=new KafeUser {Id=Guid.NewGuid()};
        var role=new IdentityRole<Guid> {Id=Guid.NewGuid()};
        if(!await v1.Set<Permission>().AnyAsync(x=>x.Key=="Risk.Review"))v1.Add(new Permission {Key="Risk.Review"});
        v1.AddRange(manager,outsider,role,new RolePermission {RoleId=role.Id,PermissionKey="Risk.Review"},
            new ScopedRoleAssignment {Id=Guid.NewGuid(),RoleId=role.Id,UserId=manager.Id,BranchId=branch.Id});
        await v1.SaveChangesAsync();

        var seen=new DateTimeOffset(2026,12,14,9,0,0,TimeSpan.Zero);
        var now=seen.AddHours(16);
        var clock=new Clock(now);
        var placement=new AdvertisingPlacement {Id=Guid.NewGuid(),CityId=branch.CityId,Code="qa-"+Guid.NewGuid().ToString("N")};
        var tariff=new AdvertisingTariff {Id=Guid.NewGuid(),PlacementId=placement.Id,Billing=AdvertisingBilling.Click,Revision=1,
            UnitPriceRial=1,AttributionMinutes=60,EffectiveFromUtc=seen.AddHours(-2)};
        var flight=new AdvertisingFlight {Id=Guid.NewGuid(),TariffId=tariff.Id,BranchId=branch.Id,StartsUtc=seen.AddHours(-1),
            EndsUtc=seen.AddHours(1),BudgetRial=1000};
        var flag=await target.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.RiskMonitoring);
        flag.Enabled=true;flag.Revision++;flag.ChangedUtc=seen.AddMinutes(-60);flag.ChangedByUserId=manager.Id;
        target.AddRange(placement,tariff,flight);
        for(var i=0;i<10;i++)target.Add(new AdvertisingEvent {Id=Guid.NewGuid(),FlightId=flight.Id,EventKey="risk:"+i,
            SeenUtc=seen,Validation=i<4?AdvertisingValidation.Invalid:AdvertisingValidation.Valid,
            ValidationReason=i<4?"fixture-invalid":null});
        await target.SaveChangesAsync();

        var day=DateOnly.FromDateTime(seen.Date);
        await using(var insufficient=Open())
            Equal(RiskSuggestionOutcome.InsufficientEvidence,(await new SyntheticRiskReviewWriter(insufficient,clock)
                .EvaluateAdWindowAsync(branch.Id,day,11,4000)).Suggestion.Outcome);
        await using var one=Open();await using var two=Open();
        var results=await Task.WhenAll(new SyntheticRiskReviewWriter(one,clock).EvaluateAdWindowAsync(branch.Id,day,10,4000),
            new SyntheticRiskReviewWriter(two,clock).EvaluateAdWindowAsync(branch.Id,day,10,4000));
        Equal(RiskSuggestionOutcome.ReviewSuggested,results[0].Suggestion.Outcome);
        Equal(results[0].Id!.Value,results[1].Id!.Value);
        await using(var blocked=Open())
            Equal(false,await new SyntheticRiskReviewWriter(blocked,clock).ReviewAsync(outsider.Id,results[0].Id!.Value));
        await using(var authorized=Open())
            Equal(true,await new SyntheticRiskReviewWriter(authorized,clock).ReviewAsync(manager.Id,results[0].Id!.Value));
        Equal(manager.Id,(await target.Set<GrowthRiskObservation>().AsNoTracking().SingleAsync(x=>x.Id==results[0].Id!.Value)).ReviewedById!.Value);
        Equal(original,(await v1.Branches.AsNoTracking().SingleAsync(x=>x.Id==branch.Id)).BusinessReview);
        flag.Enabled=false;flag.Revision++;flag.ChangedUtc=now.AddMinutes(1);await target.SaveChangesAsync();
        Console.WriteLine("PASS: minimum sample and exact threshold; only one review case under concurrent requests, scoped manager only, no outlet status change.");
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

