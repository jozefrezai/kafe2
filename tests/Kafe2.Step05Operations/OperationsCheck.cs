using System.Buffers.Binary;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;


if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
var name="Kafe2_Test_Step05_"+Guid.NewGuid().ToString("N");
var cs=new SqlConnectionStringBuilder {DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog="master",
    IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
await using var master=new SqlConnection(cs.ConnectionString);
await master.OpenAsync();
await new SqlCommand($"CREATE DATABASE [{name}]",master).ExecuteNonQueryAsync();
try
{
    cs.InitialCatalog=name;
    var clock=new FixedClock(DateTimeOffset.UtcNow);
    var protection=new EphemeralDataProtectionProvider();
    var hashes=new PasswordHasher<KafeUser>();
    var builder=WebApplication.CreateBuilder(new WebApplicationOptions {
        WebRootPath=Path.GetFullPath("src/Kafe2.Web/wwwroot") });
    builder.Logging.ClearProviders();
    builder.WebHost.UseTestServer();
    builder.Services.AddSingleton<TimeProvider>(clock);
    builder.Services.AddSingleton<IDataProtectionProvider>(protection);
    builder.Services.AddSingleton<IPasswordHasher<KafeUser>>(hashes);
    builder.Services.AddDbContext<KafeDbContext>(o=>o.UseSqlServer(cs.ConnectionString));
    builder.Services.AddScoped<OrganizationSessions>();
    await using var app=builder.Build();
    // Invoke the existing ordinary portal registration only inside this in-memory server.
    typeof(MarketerInsightsRange).Assembly.GetType("Kafe2.Web.Ui13OrganizationPortal",true)!
        .GetMethod("Map",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[app,false]);
    const string root="/ui13/organization/marketer";
    await using var scope=app.Services.CreateAsyncScope();
    var db=scope.ServiceProvider.GetRequiredService<KafeDbContext>();
    await db.Database.MigrateAsync();
    var local=Guid.NewGuid();
    var away=Guid.NewGuid();
    var owner=Guid.NewGuid();
    db.AddRange(new City{Id=local,Name="Local",TimeZoneId="Asia/Tehran"},
        new City{Id=away,Name="Away",TimeZoneId="Asia/Tehran"},
        new KafeUser{Id=owner,PhoneNumberConfirmed=true,PhoneNumber="+989000000002"});
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();
    async Task Grant(Guid user,Guid? city,Guid? branch,string key)
    {
        if(!await db.Set<Permission>().AnyAsync(x=>x.Key==key))db.Add(new Permission{Key=key});
        var role=new IdentityRole<Guid>{Id=Guid.NewGuid()};
        db.AddRange(role,new RolePermission{RoleId=role.Id,PermissionKey=key},
            new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=user,CityId=city,BranchId=branch,RoleId=role.Id});
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }
    await app.StartAsync();
    using var client=app.GetTestClient();
    client.BaseAddress=new Uri("https://localhost");
    async Task<(Guid id,string cookie)> Account(bool manager=false)
    {
        var id=Guid.NewGuid();
        var login="OP"+id.ToString("N").ToUpperInvariant();
        var password=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var user=new KafeUser{Id=id,UserName=login,NormalizedUserName=login,TwoFactorEnabled=true,SecurityStamp=Guid.NewGuid().ToString("N")};
        user.PasswordHash=hashes.HashPassword(user,password);
        db.Add(user);
        await db.SaveChangesAsync();
        await Grant(id,local,null,manager?"Branch.Admission":"Branch.RegisterMarketer");
        var secret=RandomNumberGenerator.GetBytes(32);
        var encrypted=OrganizationSessions.ProtectProvisionedSecret(protection,id,secret);
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount) VALUES({id},{encrypted},-1,0)");
        var bytes=new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes,clock.GetUtcNow().ToUnixTimeSeconds()/30);
        var mac=HMACSHA1.HashData(secret,bytes);
        var code=((BinaryPrimitives.ReadInt32BigEndian(mac.AsSpan(mac[^1]&15,4))&int.MaxValue)%1000000).ToString("D6");
        using var request=new HttpRequestMessage(HttpMethod.Post,"/ui13/organization/"+(manager?"manager":"marketer")+"/signin");
        request.Headers.Add("Origin","https://localhost");
        request.Content=JsonContent.Create(new{login,password,code,rememberBrowser=false});
        using var reply=await client.SendAsync(request);
        if((int)reply.StatusCode!=204)throw new Exception("signin "+reply.StatusCode);
        return (id,reply.Headers.GetValues("Set-Cookie").Single().Split(';')[0].Split('=')[1]);
    }
    var a=await Account();
    var b=await Account();
    var empty=await Account();
    var manager=await Account(true);
    async Task<Guid> Register(Guid actor,int days,bool approved=false,VenueType kind=VenueType.Cafe,Guid? city=null)
    {
        var writer=new BranchRegistrationWriter(db,new FixedClock(clock.GetUtcNow().AddDays(-days)));
        var result=await writer.RegisterAsync(actor,new(Guid.NewGuid(),owner,city??local,kind,"Site"+Guid.NewGuid().ToString("N"),"Sample"));
        if(result.BranchId is not Guid id)throw new Exception("registration "+result.Outcome);
        db.ChangeTracker.Clear();
        if(approved)await db.Branches.Where(x=>x.Id==id).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.BusinessReview,ReviewState.Accepted));
        return id;
    }
    var first=await Register(a.id,7,true);
    var correction=await Register(a.id,30);
    var suspended=await Register(a.id,90,true);
    var tooOld=await Register(a.id,91);
    var atEnd=await Register(a.id,0);
    foreach(var (kind,action) in new[]{
        ("branch","BranchRegistered"), ("Branch ","BranchRegistered"),
        ("Branch","branchregistered"), ("Branch","BranchRegistered ")})
    {
        // A genuine old branch, with a matching actor/IDs and in-window faux label.
        // Each spelling variant targets a separate branch so either guard failing is visible.
        var branch=await Register(a.id,91);
        db.Add(new AuditRecord{Id=Guid.NewGuid(),ActorId=a.id,BranchId=branch,TargetId=branch,CorrelationId=Guid.NewGuid(),
            TargetKind=kind,Action=action,RecordedUtc=clock.GetUtcNow().AddDays(-1)});
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }
    await db.Branches.Where(x=>x.Id==correction).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.BusinessReview,ReviewState.NeedsChanges));
    await db.Branches.Where(x=>x.Id==suspended).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.IsSuspended,true));
    db.AddRange(
        new AuditRecord{Id=Guid.NewGuid(),ActorId=a.id,BranchId=first,TargetId=tooOld,CorrelationId=Guid.NewGuid(),
            TargetKind="Branch",Action="BranchRegistered",RecordedUtc=clock.GetUtcNow().AddDays(-1)},
        new AuditRecord{Id=Guid.NewGuid(),ActorId=a.id,BranchId=atEnd,TargetId=atEnd,CorrelationId=Guid.NewGuid(),
            TargetKind="Branch",Action="UnknownActivity",RecordedUtc=clock.GetUtcNow().AddDays(-1)});
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();
    await Register(a.id,2,true,VenueType.Restaurant);
    var delegated=await Register(b.id,1);
    await db.Branches.Where(x=>x.Id==delegated).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.BusinessReview,ReviewState.Rejected));
    await Register(b.id,3);
    var foreign=await Register(owner,3,city:away);
    await Grant(a.id,null,first,"Offers.Draft");
    await Grant(a.id,null,delegated,"Commission.Configure");
    await Grant(a.id,null,delegated,"Offers.Draft");
    await Grant(a.id,null,foreign,"Offers.Draft");
    int passed=0;
    var keys=new[]{"pending","approved","rejected","needsChanges","suspended","unknown"};
    void ExactStates(JsonElement counts,int expectedTotal,int[]? expected,string label)
    {
        if(counts.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(keys.Order(StringComparer.Ordinal)) is false)
            throw new Exception("case-state fields "+label);
        var actual=keys.Select(k=>counts.GetProperty(k).GetInt32()).ToArray();
        if(actual.Any(n=>n<0)||actual.Sum()!=expectedTotal||!actual.SequenceEqual(expected??new int[6]))
            throw new Exception("case-state counts "+label);
    }
    async Task Check(string label,string? token,string query,int status,int days=0,int introduced=0,int approved=0,int assigned=0,
        int[]? introducedStates=null,int[]? assignedStates=null)
    {
        using var req=new HttpRequestMessage(HttpMethod.Get,root+"/operations"+query);
        if(token!=null)req.Headers.Add("Cookie","__Host-kafe2-ui13-marketer="+token);
        using var res=await client.SendAsync(req);
        if((int)res.StatusCode!=status || res.Headers.CacheControl is not {Private:true,NoStore:true})
            throw new Exception(label+" "+res.StatusCode);
        if(status==200)
        {
            var body=await res.Content.ReadFromJsonAsync<JsonElement>();
            var counts=body.GetProperty("registrations");
            var assignment=body.GetProperty("currentAssignments");
            if(!body.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(new[]{"currentAssignments","days","earnings","fromUtc","registrations","settlement","untilUtc"}) ||
                !counts.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(new[]{"byCaseState","currentlyApprovedCount","introducedCount"}) ||
                !assignment.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(new[]{"assignedCount","byCaseState"}))
                throw new Exception("private field contract "+label);
            ExactStates(counts.GetProperty("byCaseState"),introduced,introducedStates,label+" introduced");
            ExactStates(assignment.GetProperty("byCaseState"),assigned,assignedStates,label+" assigned");
            if(body.GetProperty("days").GetInt32()!=days || body.GetProperty("fromUtc").GetDateTimeOffset()!=clock.GetUtcNow().AddDays(-days) ||
                body.GetProperty("untilUtc").GetDateTimeOffset()!=clock.GetUtcNow() ||
                counts.GetProperty("introducedCount").GetInt32()!=introduced ||
                counts.GetProperty("currentlyApprovedCount").GetInt32()!=approved ||
                body.GetProperty("currentAssignments").GetProperty("assignedCount").GetInt32()!=assigned ||
                new[]{"earnings","settlement"}.Any(k=>body.GetProperty(k).GetProperty("status").GetString()!="unavailable" ||
                    body.GetProperty(k).EnumerateObject().Count()!=1))throw new Exception("contract "+label);
        }
        Console.WriteLine($"PASS {++passed} {label} HTTP {status}");
    }
    await Check("anonymous",null,"",401);
    await Check("manager session in marketer cookie",manager.cookie,"",401);
    int[] assignedRejected=[0,0,1,0,0,0];
    int[] monthly=[0,1,0,1,0,0];
    await Check("7 days, overlap and duplicate grants",a.cookie,"?days=7",200,7,1,1,1,[0,1,0,0,0,0],assignedRejected);
    await Check("default 30 custom counts",a.cookie,"",200,30,2,1,1,monthly,assignedRejected);
    await Check("30 days, correction distinct from pending",a.cookie,"?days=30",200,30,2,1,1,monthly,assignedRejected);
    await Check("90 days, distinct suspension; case/spaces, old and unmatched audits excluded",a.cookie,"?days=90",200,90,3,2,1,[0,1,0,1,1,0],assignedRejected);
    await Check("other marketer receives only own pending and rejected cases",b.cookie,"?days=7",200,7,2,0,0,[1,0,1,0,0,0]);
    await Check("empty and no invented balance",empty.cookie,"",200,30);
    foreach(var query in new[]{"?days=14","?days=07","?days=7&days=30","?city=other","?actor=other"})
        await Check("reject "+query,a.cookie,query,400);
    await db.Set<ScopedRoleAssignment>().Where(x=>x.UserId==a.id && x.BranchId==delegated).ExecuteDeleteAsync();
    await Check("delegation removed",a.cookie,"",200,30,2,1,0,monthly);
    await db.Set<ScopedRoleAssignment>().Where(x=>x.UserId==a.id && x.CityId==local).ExecuteDeleteAsync();
    await Check("role removed",a.cookie,"",401);
    async Task Directory(string label,string? token,string suffix,int status,Guid[]? expected=null)
    {
        using var req=new HttpRequestMessage(HttpMethod.Get,root+"/registration/cities"+suffix);
        if(token!=null)req.Headers.Add("Cookie","__Host-kafe2-ui13-marketer="+token);
        using var res=await client.SendAsync(req);
        if((int)res.StatusCode!=status || res.Headers.CacheControl is not {Private:true,NoStore:true})
            throw new Exception(label+" "+res.StatusCode);
        if(status==200)
        {
            var body=await res.Content.ReadFromJsonAsync<JsonElement>();
            if(body.GetProperty("truncated").GetBoolean() ||
                body.GetProperty("cities").EnumerateArray().Any(c=>c.GetProperty("name").GetString()=="بوشهر نمونه" ||
                    c.EnumerateObject().Count()!=2) ||
                !body.GetProperty("cities").EnumerateArray().Select(c=>c.GetProperty("id").GetGuid()).Order()
                    .SequenceEqual((expected??[]).Order()))
                throw new Exception("registration city scope "+label);
        }
        Console.WriteLine($"PASS {++passed} {label} HTTP {status}");
    }
    await Directory("registration directory anonymous",null,"",401);
    await Directory("registration directory manager token",manager.cookie,"",401);
    await Directory("registration directory city scoped",b.cookie,"",200,[local]);
    await Directory("registration directory query injection",b.cookie,"?city=away",400);
    await Grant(empty.id,null,first,"Branch.RegisterMarketer");
    await db.Set<ScopedRoleAssignment>().Where(x=>x.UserId==empty.id&&x.CityId==local).ExecuteDeleteAsync();
    await Directory("registration denied to branch-only marketer",empty.cookie,"",403);
    if(!await db.Cities.AnyAsync(c=>c.Name=="بوشهر نمونه"))
    {
        db.Add(new City{Id=Guid.NewGuid(),Name="بوشهر نمونه",TimeZoneId="Asia/Tehran"});
        await db.SaveChangesAsync();db.ChangeTracker.Clear();
    }
    await Grant(b.id,null,null,"Branch.RegisterMarketer");
    var eligible=await db.Cities.Where(c=>c.Name!="بوشهر نمونه").Select(c=>c.Id).ToArrayAsync();
    await Directory("registration directory global excludes demo",b.cookie,"",200,eligible);
    await app.StopAsync();
}
catch(Exception ex)
{
    Console.WriteLine(ex.GetBaseException().GetType().Name+" "+ex.GetBaseException().Message.Split('\n')[0]);
    Environment.ExitCode=1;
}
finally
{
    await new SqlCommand($"DROP DATABASE [{name}]",master).ExecuteNonQueryAsync();
    if(await new SqlCommand($"SELECT DB_ID('{name}')",master).ExecuteScalarAsync() is not DBNull)throw new Exception("Cleanup");
    Console.WriteLine("Disposable LocalDB absence verified");
}
sealed class FixedClock(DateTimeOffset now):TimeProvider
{
    public override DateTimeOffset GetUtcNow()=>now;
}

