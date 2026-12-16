using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class AudienceProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        await using var target=f.CreateDbContext([]);
        await using var v1=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        var city=await v1.Cities.Select(c=>c.Id).OrderBy(x=>x).FirstAsync();
        var customer=new KafeUser {Id=Guid.NewGuid()};var proprietor=new KafeUser {Id=Guid.NewGuid()};
        var venue=new Business {Id=Guid.NewGuid(),OwnerId=proprietor.Id,Type=VenueType.Cafe};
        var near=Make("Synthetic near",28.9001m);
        var far=Make("Synthetic far",29.1m);
        var invisible=Make("Synthetic hidden",28.9m);invisible.BusinessReview=ReviewState.Pending;
        v1.AddRange(customer,proprietor,venue,near,far,invisible);
        await v1.SaveChangesAsync();

        var area=new LocalArea {Id=Guid.NewGuid(),CityId=city,Kind=LocalAreaKind.Neighborhood,Name="Synthetic private preference",
            Slug="qa-radius-"+Guid.NewGuid().ToString("N"),Enabled=true,
            BoundaryGeoJson=JsonSerializer.Serialize(new{type="Point",coordinates=new[]{50.8m,28.9m}})};
        target.AddRange(area,new CustomerGrowthPreferences {CustomerId=customer.Id,SavedAreaId=area.Id,RadiusMeters=100,DailyNoticeLimit=2});
        await target.SaveChangesAsync();
        var eligibility=new GrowthAudienceReader(target);
        Equal(GrowthAudienceMatch.StoredRadius,await eligibility.MatchBranchAsync(customer.Id,near.Id));
        Equal(GrowthAudienceMatch.None,await eligibility.MatchBranchAsync(customer.Id,far.Id));
        Equal(GrowthAudienceMatch.None,await eligibility.MatchBranchAsync(customer.Id,invisible.Id));
        v1.Add(new FavoriteBranch {CustomerId=customer.Id,BranchId=far.Id,AddedUtc=DateTimeOffset.UtcNow});
        await v1.SaveChangesAsync();
        Equal(GrowthAudienceMatch.Favorite,await eligibility.MatchBranchAsync(customer.Id,far.Id));
        Equal(GrowthAudienceMatch.None,await eligibility.MatchBranchAsync(proprietor.Id,near.Id));
        Console.WriteLine("PASS: APPROVED branches only; stored area radius applied without live location, explicit favorites accepted independently.");

        Branch Make(string name,decimal latitude)=>new()
        {Id=Guid.NewGuid(),BusinessId=venue.Id,CityId=city,Name=name,Latitude=latitude,Longitude=50.8m,
            BusinessReview=ReviewState.Accepted,OwnerAcceptance=ReviewState.Accepted,MapReview=ReviewState.Accepted};
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

