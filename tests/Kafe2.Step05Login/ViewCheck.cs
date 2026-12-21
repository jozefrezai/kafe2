using System.Diagnostics;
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
    await using var app=builder.Build(); app.UseStaticFiles();
    // Invoke the existing ordinary portal registration only inside this in-memory server.
    typeof(MarketerInsightsRange).Assembly.GetType("Kafe2.Web.Ui13OrganizationPortal",true)!
        .GetMethod("Map",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[app,false]);
    const string area="/ui13/organization";
    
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
    async Task<(Guid id,string login,string password,string code)> Account(bool manager=false,bool isOwner=false)
    {
        var id=isOwner?owner:Guid.NewGuid();
        var login="OP"+id.ToString("N").ToUpperInvariant();
        var password=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var user=new KafeUser{Id=id,UserName=login,NormalizedUserName=login,TwoFactorEnabled=true,SecurityStamp=Guid.NewGuid().ToString("N")};
        user.PasswordHash=hashes.HashPassword(user,password);
        if(isOwner){user.PhoneNumberConfirmed=true;user.PhoneNumber="+989000000002";user.ConcurrencyStamp=await db.Set<KafeUser>().Where(x=>x.Id==id).Select(x=>x.ConcurrencyStamp).SingleAsync();db.Update(user);}else db.Add(user);
        await db.SaveChangesAsync();
        if(!isOwner)await Grant(id,local,null,manager?"Branch.Admission":"Branch.RegisterMarketer");
        var secret=RandomNumberGenerator.GetBytes(32);
        var encrypted=OrganizationSessions.ProtectProvisionedSecret(protection,id,secret);
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount) VALUES({id},{encrypted},-1,0)");
        var bytes=new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes,clock.GetUtcNow().ToUnixTimeSeconds()/30);
        var mac=HMACSHA1.HashData(secret,bytes);
        var code=((BinaryPrimitives.ReadInt32BigEndian(mac.AsSpan(mac[^1]&15,4))&int.MaxValue)%1000000).ToString("D6");
        return (id,login,password,code);
    }
    var a=await Account();
    var b=await Account();
    var host=await Account(isOwner:true);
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
    await db.Branches.Where(x=>x.Id==correction).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.BusinessReview,ReviewState.NeedsChanges));
    await db.Branches.Where(x=>x.Id==suspended).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.IsSuspended,true));
    await Register(a.id,91);
    await Register(a.id,0);
    await Register(a.id,2,true,VenueType.Restaurant);
    var delegated=await Register(b.id,1);
    await db.Branches.Where(x=>x.Id==delegated).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.BusinessReview,ReviewState.Rejected));
    await Register(b.id,3);
    var foreign=await Register(owner,3,city:away);
    await Grant(a.id,null,first,"Offers.Draft");
    // Keep the writer session separate from the browser's login/logout scenarios.
    var delegator=await Account(manager:true);
    await Grant(delegator.id,local,null,"Roles.AssignMarketer");
    if(!await db.Set<Permission>().AnyAsync(p=>p.Key=="Commission.Configure"))
    {
        db.Add(new Permission{Key="Commission.Configure"});
        await db.SaveChangesAsync();
    }
    using var managerClient=app.GetTestClient();
    managerClient.BaseAddress=new Uri("https://localhost");
    managerClient.DefaultRequestHeaders.Add("Origin","https://localhost");
    const string managerArea=area+"/manager";
    using(var signIn=await managerClient.PostAsJsonAsync(managerArea+"/signin",
        new {delegator.login,delegator.password,delegator.code,rememberBrowser=false}))
    {
        if(signIn.StatusCode!=System.Net.HttpStatusCode.NoContent ||
            !signIn.Headers.TryGetValues("Set-Cookie",out var cookies))
            throw new InvalidOperationException("Synthetic delegation manager sign-in failed.");
        var session=cookies.Single(x=>x.StartsWith("__Host-kafe2-ui13-manager=",StringComparison.Ordinal));
        managerClient.DefaultRequestHeaders.Add("Cookie",session.Split(';')[0]);
    }
    async Task ChangeDelegation(bool granted)
    {
        foreach(var permission in new[]{"Commission.Configure","Offers.Draft"})
        {
            var requestId=Guid.NewGuid();
            using var response=await managerClient.PostAsJsonAsync(managerArea+"/marketer-assignments/delegation",
                new {requestId,branchId=delegated,userName=a.login,permission,granted,confirm=true});
            if(response.StatusCode!=System.Net.HttpStatusCode.OK ||
                (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("replay").ValueKind!=JsonValueKind.False)
                throw new InvalidOperationException("Expected a fresh manager delegation command.");
            var action=granted?"Ui13MarketerDelegationGranted":"Ui13MarketerDelegationRevoked";
            if(await db.Set<AuditRecord>().CountAsync(x=>x.CorrelationId==requestId && x.ActorId==delegator.id &&
                x.TargetId==a.id && x.BranchId==delegated && x.Action==action && x.ReasonCode==permission)!=1)
                throw new InvalidOperationException("Expected a committed manager delegation audit.");
        }
        if(await db.Set<ScopedRoleAssignment>().CountAsync(x=>x.UserId==a.id && x.BranchId==delegated)!=(granted?2:0))
            throw new InvalidOperationException("Unexpected persisted marketer delegation count.");
    }
    await ChangeDelegation(true);
    await Grant(a.id,null,foreign,"Offers.Draft");
    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(80));
    var relay=client;
    var assets=typeof(MarketerInsightsRange).Assembly.GetType("Kafe2.Web.Ui13OrganizationPortal",true)!.GetMethod("IsAsset",BindingFlags.NonPublic|BindingFlags.Static)!;
    var allowed=(bool)assets.Invoke(null,[new PathString("/ui13-marketer-operations.js")])!;
    Console.WriteLine("Marketer asset allowed "+allowed);var settings=new ProcessStartInfo("node"){RedirectStandardInput=true,RedirectStandardOutput=true,
            UseShellExecute=false,CreateNoWindow=true};
        settings.ArgumentList.Add("tests/Kafe2.Step05Login/login.cjs");
        using var browser=Process.Start(settings)??throw new InvalidOperationException("Browser did not start");
        try{
            await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{accounts=new[]{manager,host,a}
                .Select(x=>new{x.login,x.password,x.code})}));
            await browser.StandardInput.FlushAsync();
            while(await browser.StandardOutput.ReadLineAsync(deadline.Token) is { } line)
            {
                if(line.StartsWith("PASS ",StringComparison.Ordinal)){Console.WriteLine(line);continue;}
                if(!line.StartsWith("REQ ",StringComparison.Ordinal))throw new InvalidOperationException("Unknown browser command.");
                var message=JsonSerializer.Deserialize<BrowserMessage>(line[4..],new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                if(message.Race)
                {
                    await ChangeDelegation(false);
                    await browser.StandardInput.WriteLineAsync("{\"ok\":true}");
                }
                else
                {
                    var path=message.Url??"";
                    var pathOnly = path.Split('?',2)[0];
                    if(path.Length>500||path.StartsWith("//",StringComparison.Ordinal)||
                        !(path.StartsWith(area+"/",StringComparison.Ordinal)||path.StartsWith("/fonts/",StringComparison.Ordinal)||
                          pathOnly is "/owner/login" or "/marketer/login" or "/ui13-marketer-operations.js" or "/admin/login" or "/ui13-organization.js" or "/ui13-manager-admission.js" or "/discovery.css" or "/ops-panels.css" or "/typography.css" or "/cafe-icon.svg") ||
                        message.Method is not ("GET" or "POST") || message.Body?.Length>4096)
                        throw new InvalidOperationException($"Not a local synthetic browser request: {message.Method} {pathOnly}");
                    using var request=new HttpRequestMessage(new HttpMethod(message.Method),path);
                    if(message.Origin is not null)request.Headers.TryAddWithoutValidation("Origin",message.Origin);
                    if(message.Cookie is not null)request.Headers.TryAddWithoutValidation("Cookie",message.Cookie);
                    if(message.Body is not null)request.Content=new StringContent(message.Body,System.Text.Encoding.UTF8,"application/json");
                    using var response=await relay.SendAsync(request,deadline.Token);
                    var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    foreach(var header in response.Headers.Concat(response.Content.Headers))
                        if(header.Key is "Set-Cookie" or "Cache-Control" or "Content-Type" or "Content-Security-Policy" or "X-Content-Type-Options")
                            headers.Add(header.Key,string.Join(", ",header.Value));
                    await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{status=(int)response.StatusCode,headers,
                        body=Convert.ToBase64String(await response.Content.ReadAsByteArrayAsync(deadline.Token))}));
                }
                await browser.StandardInput.FlushAsync();
            }
            await browser.WaitForExitAsync(deadline.Token);
            if(browser.ExitCode!=0)throw new InvalidOperationException("Browser test failed.");
        }
        finally{if(!browser.HasExited){browser.Kill(entireProcessTree:true);await browser.WaitForExitAsync();}}
    
    if(!allowed)throw new Exception("asset");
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



sealed record BrowserMessage(string? Url,string? Method,string? Body,string? Origin,string? Cookie,bool Race);

