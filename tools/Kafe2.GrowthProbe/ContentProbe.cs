using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class ContentProbe
{
    internal static async Task Run()
    {
        var factory=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>factory.CreateDbContext([]);
        await using var g=Open();
        await using var v1=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(g.Database.GetConnectionString()).Options);
        var cities=await v1.Cities.Select(x=>x.Id).OrderBy(x=>x).Take(2).ToListAsync();
        if(cities.Count!=2)throw new InvalidOperationException("Need two isolated cities.");
        var manager=new KafeUser {Id=Guid.NewGuid()};
        var outsider=new KafeUser {Id=Guid.NewGuid()};
        var role=new IdentityRole<Guid> {Id=Guid.NewGuid()};
        if(!await v1.Set<Permission>().AnyAsync(x=>x.Key=="Content.Publish"))v1.Add(new Permission {Key="Content.Publish"});
        v1.AddRange(manager,outsider,role,new RolePermission {RoleId=role.Id,PermissionKey="Content.Publish"},
            new ScopedRoleAssignment {Id=Guid.NewGuid(),UserId=manager.Id,RoleId=role.Id,CityId=cities[0]});
        await v1.SaveChangesAsync();

        var key="qa-"+Guid.NewGuid().ToString("N");
        const string first="{\"primary\":\"#0A7990\",\"background\":\"#FFFFFF\",\"text\":\"#172027\",\"font\":\"Vazirmatn\",\"radius\":10}";
        const string second="{\"primary\":\"#146350\",\"background\":\"#FFFFFF\",\"text\":\"#142027\",\"font\":\"Vazirmatn\",\"radius\":12}";
        const string invalid="{\"primary\":\"#222222\",\"background\":\"#FFFFFF\",\"text\":\"#111111\",\"customCss\":\"x{}\"}";
        await using(var b=Open())
            Equal(SyntheticContentOutcome.Invalid,(await new SyntheticContentRevisionWriter(b,TimeProvider.System)
                .SaveDraftAsync(manager.Id,cities[0],key,true,invalid)).Outcome);
        await using(var b=Open())
            Equal(SyntheticContentOutcome.Forbidden,(await new SyntheticContentRevisionWriter(b,TimeProvider.System)
                .SaveDraftAsync(manager.Id,cities[1],key,true,first)).Outcome);
        await using(var b=Open())
            Equal(SyntheticContentOutcome.Forbidden,(await new SyntheticContentRevisionWriter(b,TimeProvider.System)
                .SaveDraftAsync(manager.Id,null,key,true,first)).Outcome);
        var old=await Save(first);
        var newer=await Save(second);
        Equal(1,old.Revision!.Value);Equal(2,newer.Revision!.Value);
        Equal(0,await g.Set<GrowthContentRevision>().CountAsync(x=>x.ContentKey==key&&x.Published));
        await using(var b=Open())
            Equal(SyntheticContentOutcome.Forbidden,(await new SyntheticContentRevisionWriter(b,TimeProvider.System)
                .PublishExistingAsync(outsider.Id,newer.Id!.Value)).Outcome);
        await Publish(old.Id!.Value);
        await Publish(newer.Id!.Value);
        await Publish(old.Id!.Value);
        var current=await g.Set<GrowthContentRevision>().AsNoTracking().SingleAsync(x=>x.ContentKey==key&&x.Published);
        Equal(old.Id.Value,current.Id);
        Equal(first,current.PayloadJson);
        Equal(second,(await g.Set<GrowthContentRevision>().AsNoTracking().SingleAsync(x=>x.Id==newer.Id!.Value))!.PayloadJson);

        var seoSlug="fixture-seo-"+Guid.NewGuid().ToString("N");
        Guid seoId;
        await using(var content=Phase())
        {
            var draft=await new SyntheticContentRevisionWriter(content,TimeProvider.System).SaveDraftAsync(manager.Id,cities[0],"seo-"+seoSlug,false,
                "{\"title\":\"Synthetic localized title\",\"description\":\"Synthetic search summary\"}");
            Equal(SyntheticContentOutcome.SavedDraft,draft.Outcome);
            seoId=draft.Id!.Value;
        }
        var site=new GrowthPublicPromotionReader(g,TimeProvider.System);
        Equal<SeoFields?>(null,await site.FindSeoAsync(cities[0],seoSlug));
        await Publish(seoId);
        Equal("Synthetic localized title",(await site.FindSeoAsync(cities[0],seoSlug))!.Title);
        Equal<SeoFields?>(null,await site.FindSeoAsync(cities[1],seoSlug));
        KafeGrowthDbContext Phase()=>factory.CreateDbContext([]);

        Console.WriteLine("PASS: city-scoped editor denied cross-city/global changes and executable settings, two immutable drafts, authorized publish and exact rollback, draft SEO hidden and public scope enforced.");

        async Task<SyntheticContentResult> Save(string body)
        {
            await using var s=Open();
            var v=await new SyntheticContentRevisionWriter(s,TimeProvider.System).SaveDraftAsync(manager.Id,cities[0],key,true,body);
            Equal(SyntheticContentOutcome.SavedDraft,v.Outcome);
            return v;
        }
        async Task Publish(Guid id)
        {
            await using var s=Open();
            Equal(SyntheticContentOutcome.Published,(await new SyntheticContentRevisionWriter(s,TimeProvider.System).PublishExistingAsync(manager.Id,id)).Outcome);
        }
    }

    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

