using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Requires isolated Windows LocalDB.");
var name="Kafe2_Demo_"+Guid.NewGuid().ToString("N")[..12];
var conn=$@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;TrustServerCertificate=true";
var coreOpt=new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn).Options;
var growthOpt=new DbContextOptionsBuilder<KafeGrowthDbContext>().UseSqlServer(conn,
    sql=>sql.MigrationsHistoryTable("__GrowthMigrationsHistory","v2")).Options;
await using var core=new KafeDbContext(coreOpt);
if(await core.Database.CanConnectAsync())throw new InvalidOperationException("Fresh generated DB already exists.");
int passed=0;
try{
    await core.Database.MigrateAsync();
    await using(var schema=new KafeGrowthDbContext(growthOpt))await schema.Database.MigrateAsync();
    var actor=new KafeUser {Id=Guid.NewGuid()};
    var denied=new KafeUser {Id=Guid.NewGuid()};
    var current=new City {Id=Guid.NewGuid(),Name="Appearance City A"};
    var other=new City {Id=Guid.NewGuid(),Name="Appearance City B"};
    var role=new IdentityRole<Guid> {Id=Guid.NewGuid()};
    core.AddRange(actor,denied,current,other,role);
    if(!await core.Set<Permission>().AnyAsync(p=>p.Key=="Content.Publish"))core.Add(new Permission {Key="Content.Publish"});
    core.AddRange(new RolePermission {RoleId=role.Id,PermissionKey="Content.Publish"},
        new ScopedRoleAssignment {Id=Guid.NewGuid(),UserId=actor.Id,RoleId=role.Id,CityId=current.Id});
    await core.SaveChangesAsync();

    const string key="theme-preview";
    var before=JsonSerializer.Serialize(new{primary="#075985",background="#F8FAFC",text="#0F172A",radius=12});
    var next=JsonSerializer.Serialize(new{primary="#92400E",background="#F8FAFC",text="#0F172A",radius=20});
    var unsafeInput=JsonSerializer.Serialize(new{primary="url(https://invalid.local/x)",background="#F8FAFC",text="#0F172A"});

    Need(await Read(current.Id) is null,"fresh scope has no active appearance");
    Need((await Draft(denied.Id,current.Id,before)).Outcome==SyntheticContentOutcome.Forbidden,"unprivileged actor cannot edit");
    Need((await Draft(actor.Id,other.Id,before)).Outcome==SyntheticContentOutcome.Forbidden,"city-scoped editor cannot edit another city");
    Need((await Draft(actor.Id,null,before)).Outcome==SyntheticContentOutcome.Forbidden,"city-scoped editor cannot edit global appearance");
    Need((await Draft(actor.Id,current.Id,unsafeInput)).Outcome==SyntheticContentOutcome.Invalid,"unsafe color input declined");
    var original=await Draft(actor.Id,current.Id,before);
    Need(original is {Outcome:SyntheticContentOutcome.SavedDraft,Id:not null,Revision:1},"first saved revision");
    Need(await Read(current.Id) is null,"draft invisible to separate reader");
    Need((await Publish(actor.Id,original.Id!.Value)).Outcome==SyntheticContentOutcome.Published &&
         (await Read(current.Id)) is {Revision:1} active1 && active1.PayloadJson==before,"published appearance persists in separate context");
    var variant=await Draft(actor.Id,current.Id,next);
    Need(variant is {Outcome:SyntheticContentOutcome.SavedDraft,Id:not null,Revision:2} &&
        (await Read(current.Id))?.PayloadJson==before,"preview draft does not replace active appearance");
    Need((await Publish(denied.Id,variant.Id!.Value)).Outcome==SyntheticContentOutcome.Forbidden,"unprivileged actor cannot promote a draft");
    Need((await Publish(actor.Id,variant.Id.Value)).Outcome==SyntheticContentOutcome.Published &&
        (await Read(current.Id))?.PayloadJson==next && await Read(other.Id) is null,"new published appearance persists without crossing cities");
    Need((await Publish(actor.Id,original.Id.Value)).Outcome==SyntheticContentOutcome.Published &&
        (await Read(current.Id)) is {Revision:1} reset && reset.PayloadJson==before,"return to previous appearance survives in fresh context");
    Need((await Publish(actor.Id,original.Id.Value)).Outcome==SyntheticContentOutcome.Replayed,"repeat publish does not add another active revision");
    await using(var verify=new KafeGrowthDbContext(growthOpt)){
        var rows=verify.Set<GrowthContentRevision>().AsNoTracking().Where(x=>x.CityId==current.Id&&x.ContentKey==key);
        Need(await rows.CountAsync()==2 && await rows.CountAsync(x=>x.Published)==1,"one active version and prior versions retained");
    }
    Console.WriteLine($"PASS 04-B existing synthetic appearance backend: {passed} checks");
    async Task<PublishedGrowthContent?> Read(Guid city){
        await using var db=new KafeGrowthDbContext(growthOpt);
        return await new GrowthPublishedContentReader(db).ThemeAsync(city,key);
    }
    async Task<SyntheticContentResult> Draft(Guid user,Guid? city,string payload){
        await using var db=new KafeGrowthDbContext(growthOpt);
        return await new SyntheticContentRevisionWriter(db,TimeProvider.System).SaveDraftAsync(user,city,key,true,payload);
    }
    async Task<SyntheticContentResult> Publish(Guid user,Guid version){
        await using var db=new KafeGrowthDbContext(growthOpt);
        return await new SyntheticContentRevisionWriter(db,TimeProvider.System).PublishExistingAsync(user,version);
    }
    void Need(bool condition,string detail){
        if(!condition)throw new InvalidOperationException(detail);
        passed++;
    }
}
finally{
    // This context uses only a generated LocalDB name which was verified absent before migration.
    await core.Database.EnsureDeletedAsync();
    Console.WriteLine("Only this run's generated LocalDB removed.");
}
