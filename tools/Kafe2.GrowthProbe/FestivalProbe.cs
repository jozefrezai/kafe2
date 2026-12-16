using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static class FestivalProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>f.CreateDbContext([]);
        await using var target=Open();
        var branches=await target.Database.SqlQueryRaw<Scope>("""
            SELECT b.Id AS BranchId,b.CityId,business.OwnerId,CAST(CASE WHEN b.BusinessReview=1 AND b.OwnerAcceptance=1 AND b.MapReview=1 THEN 1 ELSE 0 END AS bit) AS IsPublic FROM dbo.Branches b JOIN dbo.Businesses business ON business.Id=b.BusinessId
            ORDER BY b.Id
            """).ToListAsync();
        var first=branches.First(x=>x.IsPublic);
        var outside=branches.First(x=>x.CityId!=first.CityId&&x.OwnerId!=first.OwnerId);
        var now=new DateTimeOffset(2026,12,14,9,0,0,TimeSpan.Zero);
        var clock=new Clock(now);
        var festival=new FestivalCampaign {Id=Guid.NewGuid(),CityId=first.CityId,Slug="fixture-"+Guid.NewGuid().ToString("N"),
            StartsUtc=now.AddMinutes(-60),EndsUtc=now.AddMinutes(60),MinimumOrderRial=1000,CommissionReductionBasisPoints=200,
            BudgetRial=10000,Enabled=true};
        var flag=await target.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.Festivals);
        flag.Enabled=true;flag.Revision++;flag.ChangedUtc=now.AddMinutes(-30);flag.ChangedByUserId=first.OwnerId;
        target.Add(festival);await target.SaveChangesAsync();
        await using(var invalid=Open())
            Equal(SyntheticFestivalOutcome.Forbidden,(await new SyntheticFestivalMembershipWriter(invalid,clock)
                .RequestAsync(outside.OwnerId,festival.Id,outside.BranchId)).Outcome);
        await using(var requested=Open())
            Equal(SyntheticFestivalOutcome.Requested,(await new SyntheticFestivalMembershipWriter(requested,clock)
                .RequestAsync(first.OwnerId,festival.Id,first.BranchId)).Outcome);
        await using(var stranger=Open())
            Equal(SyntheticFestivalOutcome.Forbidden,(await new SyntheticFestivalMembershipWriter(stranger,clock)
                .DecideAsync(outside.OwnerId,festival.Id,first.BranchId,true)).Outcome);
        await using(var provisional=Open())
            Equal(SyntheticFestivalOutcome.Ineligible,(await new SyntheticFestivalMembershipWriter(provisional,clock)
                .CheckAsync(festival.Id,first.BranchId,2000)).Outcome);
        await using(var accepted=Open())
            Equal(SyntheticFestivalOutcome.Approved,(await new SyntheticFestivalMembershipWriter(accepted,clock)
                .DecideAsync(first.OwnerId,festival.Id,first.BranchId,true)).Outcome);
        await using(var replay=Open())
            Equal(SyntheticFestivalOutcome.Replayed,(await new SyntheticFestivalMembershipWriter(replay,clock)
                .DecideAsync(first.OwnerId,festival.Id,first.BranchId,true)).Outcome);
        await using(var current=Open())
        {
            Equal(200,(await new SyntheticFestivalMembershipWriter(current,clock).CheckAsync(festival.Id,first.BranchId,1000)).CommissionReductionBasisPoints);
            Equal(SyntheticFestivalOutcome.Ineligible,(await new SyntheticFestivalMembershipWriter(current,clock)
                .CheckAsync(festival.Id,first.BranchId,999)).Outcome);
        }
        await using(var closed=Open())
            Equal(SyntheticFestivalOutcome.Ineligible,(await new SyntheticFestivalMembershipWriter(closed,new Clock(festival.EndsUtc))
                .CheckAsync(festival.Id,first.BranchId,2000)).Outcome);

        var publicPage=await new GrowthPublicPromotionReader(target,clock).FindFestivalAsync(first.CityId,festival.Slug);
        Equal(first.BranchId,publicPage!.ParticipatingBranches.Single().BranchId);
        Equal<PublicFestivalPage?>(null,await new GrowthPublicPromotionReader(target,new Clock(festival.EndsUtc)).FindFestivalAsync(first.CityId,festival.Slug));

        flag.Enabled=false;flag.Revision++;flag.ChangedUtc=now.AddMinutes(1);await target.SaveChangesAsync();
        Console.WriteLine("PASS: festival denied other city and non-owner, owner approved once, minimum and closing boundaries respected; public listing only while approved and active.");
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private sealed class Scope { public Guid BranchId {get;set;} public Guid CityId {get;set;} public Guid OwnerId {get;set;} public bool IsPublic {get;set;} }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

