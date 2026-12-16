using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class PublishedHelpProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>f.CreateDbContext([]);
        await using var target=Open();
        await using var v1=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        var pending=await target.Set<BranchMediaAsset>().Where(a=>a.Review==VenueMediaReview.Pending).OrderBy(a=>a.Id).FirstAsync();
        var branch=await v1.Branches.AsNoTracking().SingleAsync(b=>b.Id==pending.BranchId);
        var manager=new KafeUser {Id=Guid.NewGuid()};var outsider=new KafeUser {Id=Guid.NewGuid()};var role=new IdentityRole<Guid> {Id=Guid.NewGuid()};
        foreach(var name in new[]{"Content.Publish","Media.Review"})
        {
            if(!await v1.Set<Permission>().AnyAsync(x=>x.Key==name))v1.Add(new Permission {Key=name});
            v1.Add(new RolePermission {RoleId=role.Id,PermissionKey=name});
        }
        v1.AddRange(manager,outsider,role,new ScopedRoleAssignment {Id=Guid.NewGuid(),RoleId=role.Id,UserId=manager.Id,CityId=branch.CityId});
        await v1.SaveChangesAsync();

        var faq="faq-"+Guid.NewGuid().ToString("N");
        var expected="Synthetic answer";
        var first=await Draft(faq,"{\"title\":\"Synthetic Q\",\"body\":\"Synthetic answer\"}");
        _=await Draft(faq,"{\"title\":\"Synthetic Q\",\"body\":\"Unpublished answer\"}");
        var phone=await Draft("support-phone","{\"title\":\"Synthetic support\",\"body\":\"+15550100999\"}");
        await Publish(first.Id!.Value);await Publish(phone.Id!.Value);
        var directory=await new GrowthPublishedContentReader(target).HelpAsync(branch.CityId);
        Equal("+15550100999",directory.ConfiguredSupportPhone!);
        Equal(expected,directory.Faq.Single(x=>x.Question=="Synthetic Q").Answer);
        Equal(false,(await new GrowthVenueDiscoveryReader(target).MediaAsync(branch.Id)).Any(m=>m.Id==pending.Id));
        await using(var invalid=Open())
            Equal(SyntheticVenueMediaOutcome.Forbidden,await new SyntheticVenueMediaReviewWriter(invalid,TimeProvider.System).DecideAsync(outsider.Id,pending.Id,true));
        await using(var approved=Open())
            Equal(SyntheticVenueMediaOutcome.Approved,await new SyntheticVenueMediaReviewWriter(approved,TimeProvider.System).DecideAsync(manager.Id,pending.Id,true));
        Equal(true,(await new GrowthVenueDiscoveryReader(target).MediaAsync(branch.Id)).Any(m=>m.Id==pending.Id));
        Console.WriteLine("PASS: public support returned only published FAQ and configured synthetic phone; pending media hidden until scoped manager approved it.");

        async Task<SyntheticContentResult> Draft(string key,string json)
        {
            await using var worker=Open();
            var value=await new SyntheticContentRevisionWriter(worker,TimeProvider.System).SaveDraftAsync(manager.Id,branch.CityId,key,false,json);
            Equal(SyntheticContentOutcome.SavedDraft,value.Outcome);
            return value;
        }
        async Task Publish(Guid id)
        {
            await using var worker=Open();
            Equal(SyntheticContentOutcome.Published,(await new SyntheticContentRevisionWriter(worker,TimeProvider.System).PublishExistingAsync(manager.Id,id)).Outcome);
        }
    }

    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

