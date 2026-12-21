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
    await Register(a.id,30);
    await Register(a.id,90,true);
    await Register(a.id,91);
    await Register(a.id,0);
    await Register(a.id,2,true,VenueType.Restaurant);
    var delegated=await Register(b.id,1);
    await Register(b.id,3);
    var foreign=await Register(owner,3,city:away);
    await Grant(a.id,null,first,"Offers.Draft");
    await Grant(a.id,null,delegated,"Commission.Configure");
    await Grant(a.id,null,delegated,"Offers.Draft");
    await Grant(a.id,null,foreign,"Offers.Draft");
    // Capture only synthetic responses from the ordinary portal registration.
    foreach(var (key,token,days) in new[]{("7",a.cookie,7),("30",a.cookie,30),("90",a.cookie,90),("empty",empty.cookie,30),("other",b.cookie,7)})
    {
        using var req=new HttpRequestMessage(HttpMethod.Get,root+"/operations?days="+days);
        req.Headers.Add("Cookie","__Host-kafe2-ui13-marketer="+token);
        using var res=await client.SendAsync(req);
        res.EnsureSuccessStatusCode();
        await File.WriteAllTextAsync("artifacts/ui13-panels-prep-codex/view05/synthetic-"+key+".json",await res.Content.ReadAsStringAsync());
        Console.WriteLine("Synthetic HTTP 200 "+key);
    }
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


