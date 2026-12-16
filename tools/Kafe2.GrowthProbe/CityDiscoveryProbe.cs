using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class CityDiscoveryProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        await using var target=f.CreateDbContext([]);
        KafeDbContext V1()=>new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        await using var setup=V1();
        var global=new KafeUser {Id=Guid.NewGuid()};var outsider=new KafeUser {Id=Guid.NewGuid()};
        var role=new IdentityRole<Guid> {Id=Guid.NewGuid()};
        if(!await setup.Set<Permission>().AnyAsync(x=>x.Key=="Regions.Configure"))setup.Add(new Permission {Key="Regions.Configure"});
        setup.AddRange(global,outsider,role,new RolePermission {RoleId=role.Id,PermissionKey="Regions.Configure"},
            new ScopedRoleAssignment {Id=Guid.NewGuid(),RoleId=role.Id,UserId=global.Id});
        await setup.SaveChangesAsync();

        var title="Synthetic city "+Guid.NewGuid().ToString("N");
        await using(var b=V1())
            Equal(SyntheticCityOutcome.Forbidden,(await new SyntheticCityDirectoryWriter(b).CreateAsync(outsider.Id,title,"Asia/Tehran")).Outcome);
        await using var first=V1();await using var second=V1();
        var created=await Task.WhenAll(new SyntheticCityDirectoryWriter(first).CreateAsync(global.Id,title,"Asia/Tehran"),
            new SyntheticCityDirectoryWriter(second).CreateAsync(global.Id,title,"Asia/Tehran"));
        Equal(1,created.Count(p=>p.Outcome==SyntheticCityOutcome.Created));
        Equal(1,created.Count(p=>p.Outcome==SyntheticCityOutcome.Replayed));
        var city=created[0].CityId!.Value;
        Equal(city,created[1].CityId!.Value);
        var venue=new Business {Id=Guid.NewGuid(),OwnerId=global.Id,Type=VenueType.Cafe};
        var a=Branch("Synthetic visible",true);
        var b2=Branch("Synthetic missing amenity",true);
        var draft=Branch("Synthetic unapproved",false);
        setup.AddRange(venue,a,b2,draft);await setup.SaveChangesAsync();
        var area=new LocalArea {Id=Guid.NewGuid(),CityId=city,Kind=LocalAreaKind.Neighborhood,Name="Synthetic neighborhood",Slug="qa-area",Enabled=true};
        var one=new VenueFacility {Id=Guid.NewGuid(),Key="qa-"+Guid.NewGuid().ToString("N"),Name="Fixture 1",Enabled=true};
        var two=new VenueFacility {Id=Guid.NewGuid(),Key="qa-"+Guid.NewGuid().ToString("N"),Name="Fixture 2",Enabled=true};
        var approved=new BranchMediaAsset {Id=Guid.NewGuid(),BranchId=a.Id,Kind=VenueMediaKind.Photo,Review=VenueMediaReview.Approved,
            StorageKey="private-"+Guid.NewGuid().ToString("N"),Position=0,ReviewedById=global.Id,ReviewedUtc=DateTimeOffset.UtcNow};
        var pending=new BranchMediaAsset {Id=Guid.NewGuid(),BranchId=a.Id,Kind=VenueMediaKind.Panorama,Review=VenueMediaReview.Pending,
            StorageKey="private-"+Guid.NewGuid().ToString("N"),Position=1};
        target.AddRange(area,one,two,approved,pending);
        foreach(var b in new[]{a,b2,draft})
        {
            target.Add(new BranchGeoProfile {BranchId=b.Id,CityId=city,AreaId=area.Id,ProfileSlug=b.Id.ToString("N")});
            target.Add(new BranchFacility {BranchId=b.Id,FacilityId=one.Id});
        }
        target.AddRange(new BranchFacility {BranchId=a.Id,FacilityId=two.Id},new BranchFacility {BranchId=draft.Id,FacilityId=two.Id});
        await target.SaveChangesAsync();
        var reader=new GrowthVenueDiscoveryReader(target);
        Equal(a.Id,(await reader.SearchAsync(city,area.Id,[one.Id,two.Id])).Single().Id);
        Equal(2,(await reader.SearchAsync(city,area.Id,[one.Id])).Count);
        Equal(approved.Id,(await reader.MediaAsync(a.Id)).Single().Id);
        Equal(0,(await reader.MediaAsync(draft.Id)).Count);
        Console.WriteLine("PASS: new city configured without source changes, two facility filters combine, private/unapproved branches and media excluded.");

        Branch Branch(string name,bool valid)=>new(){Id=Guid.NewGuid(),BusinessId=venue.Id,CityId=city,Name=name,
            Latitude=28.9m,Longitude=50.8m,BusinessReview=valid?ReviewState.Accepted:ReviewState.Pending,
            OwnerAcceptance=ReviewState.Accepted,MapReview=ReviewState.Accepted};
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

