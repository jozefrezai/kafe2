using System.Buffers.Binary;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(x=>x.StartsWith("KAFE2_",StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("Clean test environment required");
Console.WriteLine("Release SHA256 "+Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(GoogleMapMarketGate).Assembly.Location))));
if(args is ["--isolated-stage-package",var stageRoot])
{
    await IsolatedStagePackage.VerifyAsync(stageRoot);
    return;
}
if(args is ["--anonymous-package", var packageRoot])
{
    await AnonymousPackage.VerifyAsync(packageRoot);
    return;
}
var offline=args is ["--offline-customer"];
var orgOnly=args is ["--org-only"] or ["--org-recovery"];
if(!orgOnly)
await using(var off = new BootstrapHost(null,null))
{
    using var client=Client(off);
    var services=off.Services.GetRequiredService<IServiceProviderIsService>();
    Check(!services.IsService(typeof(KafeDbContext))&&!services.IsService(typeof(OrganizationSessions))&&
        !services.IsService(typeof(ICustomerCodeSender))&&!services.IsService(typeof(CustomerSessions)),"unexpected provider");
    if(args is ["--disabled-entry"])
    {
        using var entry=await client.GetAsync("/enter");
        Check(entry.StatusCode==HttpStatusCode.OK && entry.Content.Headers.ContentType?.MediaType=="text/html" &&
            entry.Headers.CacheControl is {Private:true,NoStore:true} && !entry.Headers.Contains("Set-Cookie"),
            "disabled entry response");
        var html=await entry.Content.ReadAsStringAsync();
        Check(html.Contains("data-ready=\"false\"") &&
            html.Contains("<form hidden method=\"post\" action=\"/ui13/organization/signin\">") &&
            html.Contains("href=\"/login\""),"hidden organization form and customer link");

        using var denied=await client.PostAsJsonAsync("/ui13/organization/signin",new {});
        Check(denied.StatusCode==HttpStatusCode.ServiceUnavailable &&
            denied.Headers.CacheControl is {Private:true,NoStore:true} && !denied.Headers.Contains("Set-Cookie") &&
            denied.Headers.Location is null,"disabled sign-in response");
        var problem=await denied.Content.ReadFromJsonAsync<JsonElement>();
        Check(problem.GetProperty("status").GetInt32()==503 && !problem.TryGetProperty("role",out _) &&
            !problem.TryGetProperty("destination",out _),"disabled sign-in problem details");
        using var floorGet=await client.GetAsync("/ui13/organization/manager/offer-floor");
        using var floorPost=await client.PostAsJsonAsync("/ui13/organization/manager/offer-floor",
            new { requestId=Guid.NewGuid(), expectedRevision=0, minimumPercent=12m });
        foreach(var floor in new[]{floorGet,floorPost})
            Check(floor.StatusCode==HttpStatusCode.ServiceUnavailable &&
                floor.Headers.CacheControl is {Private:true,NoStore:true} && !floor.Headers.Contains("Set-Cookie"),
                "unconfigured floor settings fail closed");
        using var cities=await client.GetAsync("/ui13/organization/marketer/registration/cities");
        using var recruit=await client.PostAsJsonAsync("/ui13/organization/marketer/registration",new {});
        using var consent=await client.PostAsJsonAsync("/ui13/customer/cafe-registration-consent",new {});
        foreach(var guarded in new[]{cities,recruit,consent})
            Check(guarded.StatusCode==HttpStatusCode.ServiceUnavailable &&
                guarded.Headers.CacheControl is {Private:true,NoStore:true} && !guarded.Headers.Contains("Set-Cookie"),
                "unconfigured cafe registration routes fail closed");
        using var ownerPage=await client.GetAsync("/owner/login");
        Check(!(await ownerPage.Content.ReadAsStringAsync()).Contains("/ui13-owner-invitation.js"),
            "owner invitation controls absent without provider");
        using var initialProfile=await client.GetAsync("/api/discovery/cafe-enrollment/profile");
        Check(initialProfile.StatusCode==HttpStatusCode.ServiceUnavailable &&
            initialProfile.Headers.CacheControl is {Private:true,NoStore:true} && !initialProfile.Headers.Contains("Set-Cookie"),
            "initial profile fail closed");
        foreach(var path in new[]{"/phone/challenge","/phone/verify","/mfa/begin","/mfa/complete"})
        {
            using var guarded=await client.PostAsJsonAsync("/api/discovery/cafe-enrollment"+path,new {});
            Check(guarded.StatusCode==HttpStatusCode.ServiceUnavailable &&
                guarded.Headers.CacheControl is {Private:true,NoStore:true} && !guarded.Headers.Contains("Set-Cookie"),
                "unconfigured pending identity route fail closed "+path);
        }
        Check(!(await ownerPage.Content.ReadAsStringAsync()).Contains("data-pending-owner-onboarding"),
            "owner identity feature gate not active");
        foreach(var roleKey in new[]{"manager","marketer"})
        {
            using var commission=await client.GetAsync("/ui13/organization/"+roleKey+"/commission-policy/branches");
            using var commissionWrite=await client.PostAsJsonAsync("/ui13/organization/"+roleKey+"/commission-policy/"+Guid.NewGuid(),new {});
            foreach(var guarded in new[]{commission,commissionWrite})
                Check(guarded.StatusCode==HttpStatusCode.ServiceUnavailable&&
                    guarded.Headers.CacheControl is {Private:true,NoStore:true}&&!guarded.Headers.Contains("Set-Cookie"),
                    "unconfigured commission editing fail closed");
        }
        Console.WriteLine("PASS unconfigured commission editor manager/marketer GET/POST fail closed");
        Console.WriteLine("PASS all four unconfigured pending identity routes 503, no cookies");
        Console.WriteLine("PASS unconfigured pending owner profile 503 and no active entry");
        Console.WriteLine("PASS unconfigured recruitment/consent routes fail closed");
        Console.WriteLine("PASS unconfigured floor GET/POST fail closed");
        Console.WriteLine("PASS unconfigured HTTPS shared entry, customer link, private no-store and 503 without role or cookie");
        return;
    }
    foreach(var role in new[]{"admin","marketer","owner","customer"})
    {
        var page=role=="customer"?"/login":"/"+role+"/login";
        var disabledHtml=await client.GetStringAsync(page);
        Check(disabledHtml.Contains("<input disabled")&&disabledHtml.Contains("<button disabled")&&
            disabledHtml.Contains("href=\"/\"")&&!disabledHtml.Contains("<script",StringComparison.OrdinalIgnoreCase),
            "disabled controls and no active scripts "+page);
        var area=role=="customer"?"/ui13/customer/challenge":"/ui13/organization/"+(role=="admin"?"manager":role)+"/signin";
        using var r=await client.PostAsJsonAsync(area,new {});
        Check(r.StatusCode==HttpStatusCode.ServiceUnavailable&&!r.Headers.Contains("Set-Cookie"),"closed "+area);
        Console.WriteLine($"Unconfigured TestServer HTTPS {page}: disabled, {area} 503, no cookie");
    }
}
var dbName="Kafe2_Test_"+Guid.NewGuid().ToString("N")[..12];
var local=$@"Server=(localdb)\MSSQLLocalDB;Initial Catalog={dbName};Integrated Security=true;Encrypt=True;Connect Timeout=10";
if(args is ["--render-fixture",var output])
{
    Check(System.Text.RegularExpressions.Regex.IsMatch(output,@"\Aartifacts/ui13-step03-b-[a-f0-9]{8}\z")&&!Directory.Exists(output),"fresh fixture output");
    using var synthetic=new SmsFixture();
    await using var forms=new BootstrapHost("true",local,CustomerWiring.Valid(),fixture:synthetic);
    using var client=Client(forms);
    Directory.CreateDirectory(output);
    foreach(var role in new[]{"admin","marketer","owner","customer"})
    {
        var route=role=="customer"?"/login":"/"+role+"/login";
        using var response=await client.GetAsync(route);
        var html=await response.Content.ReadAsStringAsync();
        Check(response.StatusCode==HttpStatusCode.OK&&!response.Headers.Contains("Set-Cookie")&&
            html.Contains(role=="customer"?"id=\"portal-customer-phone\"":"id=\"portal-form\"")&&!html.Contains("<input disabled"),"active synthetic form "+role);
        await File.WriteAllTextAsync(Path.Combine(output,role+".html"),html);
        Console.WriteLine("PASS render-only "+role+"; no SQL call, sign-in or delivery");
    }
    return;
}
if(!orgOnly)await CustomerWiring.Verify(local,args is not ["--customer-resolve"] and not ["--configuration-only"]);
if(args is ["--incomplete-only"] or ["--customer-resolve"])return;
foreach(var (flag,sql) in new (string?,string?)[]{
    (null,local),("true",null),("true","invalid"),("true",local.Replace("Encrypt=True","Encrypt=False")),
    ("true",local+";TrustServerCertificate=True"),("true",local+";Persist Security Info=True"),
    ("true",local+";AttachDbFilename=synthetic.mdf"),("true",local.Replace("Initial Catalog="+dbName+";","")),
    ("true",local.Replace(@"Server=(localdb)\MSSQLLocalDB;",""))})
{
    await using var closed=new BootstrapHost(flag,sql);
    using var c=Client(closed);
    Check((await c.GetStringAsync("/admin/login")).Contains("<input disabled"),"incomplete configuration");
    Check(!closed.Services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(KafeDbContext)),"unexpected database");
}
Console.WriteLine("PASS 9 invalid SQL configurations closed: no provider, including TLS bypass, attachment and missing target");
var recoveryClock=args is ["--org-recovery"]?new RecoveryClock():null;
using var fixture=offline?new SmsFixture():null;
await using var app=new BootstrapHost("true",local,offline?CustomerWiring.Valid():null,clock:recoveryClock,fixture:fixture);
using var browser=Client(app);
var registry=app.Services.GetRequiredService<IServiceProviderIsService>();
Check(registry.IsService(typeof(OrganizationSessions))&&registry.IsService(typeof(KafeDbContext)),"normal registration");
if(!offline)Check(!registry.IsService(typeof(ICustomerCodeSender))&&!registry.IsService(typeof(CustomerSessions))&&
    !registry.IsService(typeof(Ui13CustomerAcceptanceDelivery)),"unexpected sender or customer sessions");
if(!orgOnly&&!offline)
{
Check((await browser.GetStringAsync("/login")).Contains("<input disabled"),"customer availability");
Check((await browser.PostAsJsonAsync("/ui13/customer/challenge",new {})).StatusCode==HttpStatusCode.ServiceUnavailable,"customer challenge");
Console.WriteLine("Customer: no delivery provider or session service, form disabled, challenge 503");
}
using var http=app.CreateClient(new WebApplicationFactoryClientOptions{BaseAddress=new Uri("http://localhost")});
Check((await http.GetStringAsync("/admin/login")).Contains("<input disabled"),"plaintext login page");
Check((await http.GetAsync("/ui13/organization/manager/sessions")).StatusCode==HttpStatusCode.ServiceUnavailable,"plaintext sessions");
if(args is ["--configuration-only"])
{
    Console.WriteLine("PASS HTTP plaintext disabled and no-cookie session route; no SQL call made");
    return;
}
var discovery=await browser.GetFromJsonAsync<JsonElement>("/api/discovery");
Check(!discovery.GetProperty("preview").GetBoolean(),"discovery preview");
Console.WriteLine("HTTP portal disabled; HTTPS guest discovery preview=false");
using var scope=app.Services.CreateScope();
var db=scope.ServiceProvider.GetRequiredService<KafeDbContext>();
var configured=new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(db.Database.GetConnectionString());
Check(configured.InitialCatalog==dbName && configured.DataSource==@"(localdb)\MSSQLLocalDB" &&
    configured.IntegratedSecurity && !configured.TrustServerCertificate,"LocalDB isolation");
var localMaster=new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(local){InitialCatalog="master"};
await using var sqlMaster=new Microsoft.Data.SqlClient.SqlConnection(localMaster.ConnectionString);
await sqlMaster.OpenAsync();
await using var create=sqlMaster.CreateCommand();
create.CommandText="CREATE DATABASE ["+dbName+"]";
await create.ExecuteNonQueryAsync();
Console.WriteLine("Created isolated "+dbName);
try
{
    await db.Database.MigrateAsync();
    if(fixture!=null)await fixture.Verify(browser);
    var protector=scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>();
    var hasher=new PasswordHasher<KafeUser>();
    var names=new[]{"admin","marketer","owner"};
    var accounts=names.Select(path=>new Actor(path,Guid.NewGuid(),Guid.NewGuid().ToString("N").ToUpperInvariant(),
        Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),RandomNumberGenerator.GetBytes(20))).ToArray();
    var city=new City { Id=Guid.NewGuid(),Name="Synthetic-"+Guid.NewGuid().ToString("N") };
    var business=new Business { Id=Guid.NewGuid(),OwnerId=accounts[2].Id,Type=VenueType.Cafe };
    var ownBranch = new Branch {Id=Guid.NewGuid(),BusinessId=business.Id,CityId=city.Id,
        Name="Port Cafe",OwnerAcceptance=ReviewState.Accepted};
    var foreignOwner = new KafeUser {Id=Guid.NewGuid()};
    var foreignBusiness = new Business {Id=Guid.NewGuid(),OwnerId=foreignOwner.Id,Type=VenueType.Cafe};
    var foreignBranch = new Branch {Id=Guid.NewGuid(),BusinessId=foreignBusiness.Id,CityId=city.Id,
        Name="Harbor Cafe",OwnerAcceptance=ReviewState.Accepted};
    db.AddRange(city,business,ownBranch,foreignOwner,foreignBusiness,foreignBranch);
    foreach (var a in accounts)
    {
        var u=new KafeUser { Id=a.Id, UserName=a.Login, NormalizedUserName=a.Login, TwoFactorEnabled=true,
            SecurityStamp=Guid.NewGuid().ToString("N") };
        u.PasswordHash=hasher.HashPassword(u,a.Password);
        db.Add(u);
    }
    await db.SaveChangesAsync();
    foreach (var (a,key) in new[]{ (accounts[0],"Branch.Admission"),(accounts[1],"Branch.RegisterMarketer") })
    {
        var role=new IdentityRole<Guid> { Id=Guid.NewGuid() };
        if(!await db.Set<Permission>().AsNoTracking().AnyAsync(p=>p.Key==key)) db.Add(new Permission{Key=key});
        db.AddRange(role,new RolePermission { RoleId=role.Id,PermissionKey=key },
            new ScopedRoleAssignment {Id=Guid.NewGuid(),RoleId=role.Id,UserId=a.Id,CityId=city.Id});
    }
    await db.SaveChangesAsync();
    foreach (var a in accounts)
    {
        var value=OrganizationSessions.ProtectProvisionedSecret(protector,a.Id,a.Secret);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
            VALUES ({a.Id},{value},-1,0)
            """);
    }


    if(recoveryClock is not null)
    {
        Check(ReferenceEquals(recoveryClock,scope.ServiceProvider.GetRequiredService<TimeProvider>()),"clock injection");
        await OrganizationRecovery.Verify(accounts,db,recoveryClock,()=>Client(app),CodeAt);
        return;
    }
    foreach(var a in accounts)
    {
        using var c=Client(app);
        var key=a.Path=="admin"?"manager":a.Path;
        var area="/ui13/organization/"+key;
        Check((await c.GetStringAsync("/"+a.Path+"/login")).Contains("<script defer"),"active page");
        Check((await c.GetAsync(area+"/sessions")).StatusCode==HttpStatusCode.Unauthorized,"guest");
        var credentials=new {a.Login,a.Password,code=CurrentCode(a.Secret)};
        var other=key=="manager"?"owner":"manager";
        Check((await c.PostAsJsonAsync("/ui13/organization/"+other+"/signin",credentials)).StatusCode==HttpStatusCode.Unauthorized,"role restriction");
        using var signed=await c.PostAsJsonAsync(area+"/signin",credentials);
        Check(signed.StatusCode==HttpStatusCode.NoContent,"sign-in "+a.Path);
        var cookie=signed.Headers.GetValues("Set-Cookie").Single();
        Check(cookie.Contains("httponly",StringComparison.OrdinalIgnoreCase)&&cookie.Contains("secure",StringComparison.OrdinalIgnoreCase),"cookie");
        Check((await c.GetAsync(area+"/sessions")).StatusCode==HttpStatusCode.OK,"session");
        Check((await c.PostAsJsonAsync(area+"/signout",new {})).StatusCode==HttpStatusCode.NoContent,"logout");
        Check((await c.GetAsync(area+"/sessions")).StatusCode==HttpStatusCode.Unauthorized,"closed session");
        Console.WriteLine($"TestServer HTTPS /{a.Path}/login active, other role 401, MFA 204, sessions 200, logout 204, then 401");
    }
}
finally
{
    Check(await db.Database.EnsureDeletedAsync(),"isolated database deletion");
    await using var verify=sqlMaster.CreateCommand();
    verify.CommandText="SELECT DB_ID(@name)";
    verify.Parameters.AddWithValue("@name",dbName);
    Check(await verify.ExecuteScalarAsync() is DBNull,"verify database absence");
    Console.WriteLine("Confirmed DB_ID is NULL for "+dbName);
    Console.WriteLine("Removed this run's isolated LocalDB");
}
static string CurrentCode(byte[] secret) => CodeAt(secret,DateTimeOffset.UtcNow);
static string CodeAt(byte[] secret, DateTimeOffset instant)
{
    Span<byte> data=stackalloc byte[8];
    BinaryPrimitives.WriteInt64BigEndian(data,instant.ToUnixTimeSeconds()/30);
    var hash=HMACSHA1.HashData(secret,data);
    var offset=hash[^1]&15;
    var code=(BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(offset,4))&0x7fffffff)%1000000;
    CryptographicOperations.ZeroMemory(hash);
    return code.ToString("D6",System.Globalization.CultureInfo.InvariantCulture);
}

static void Check(bool ok,string stage){if(!ok)throw new InvalidOperationException(stage);}
static HttpClient Client(BootstrapHost app)
{
    var c=app.CreateClient(new WebApplicationFactoryClientOptions {BaseAddress=new Uri("https://localhost"),AllowAutoRedirect=false});
    c.DefaultRequestHeaders.Add("Origin","https://localhost");
    return c;
}
sealed class BootstrapHost(string? enabled,string? sql,IReadOnlyDictionary<string,string?>? customer=null,TimeProvider? clock=null, SmsFixture? fixture=null):WebApplicationFactory<GoogleMapMarketGate>
{
    protected override IHost CreateHost(IHostBuilder builder)
    {
        var settings=new Dictionary<string,string?>{
            ["NormalPortal:Enabled"]=enabled,["ConnectionStrings:NormalPortal"]=sql};
        foreach(var key in CustomerWiring.Fields)
            settings["NormalPortal:Customer:"+key]=customer?.GetValueOrDefault(key);
        builder.ConfigureHostConfiguration(c=>c.AddInMemoryCollection(settings));
        return base.CreateHost(builder);
    }
    protected override void ConfigureWebHost(IWebHostBuilder b)
    {
        b.UseEnvironment("Production").UseContentRoot(Path.GetFullPath("src/Kafe2.Web"));
        b.ConfigureLogging(l=>l.ClearProviders());
        b.ConfigureServices(s=>{
            s.AddDataProtection().UseEphemeralDataProtectionProvider();
            fixture?.Register(s);
            if(clock is not null)s.AddSingleton<TimeProvider>(clock);
        });
    }
}
sealed record Actor(string Path,Guid Id,string Login,string Password,byte[] Secret);

