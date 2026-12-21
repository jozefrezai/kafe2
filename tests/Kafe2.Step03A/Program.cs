using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Kafe2.Application.Auth;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

if (Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k => k.StartsWith("KAFE2_",StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("Run from a clean shell without KAFE2 overrides.");
var dll = typeof(GoogleMapMarketGate).Assembly.Location;
var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dll)));
var reference = Environment.GetEnvironmentVariable("UI13_REFERENCE_RELEASE") ?? "src/Kafe2.Web/bin/Release/net10.0/Kafe2.Web.dll";
Check(hash == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(reference))), "Release mismatch");
Console.WriteLine("Normal Release SHA256 " + hash);
if(args is ["--03b-templates"]){await Step03B.Templates(); return;}
var name = "Kafe2_Demo_" + Guid.NewGuid().ToString("N")[..12];
Console.WriteLine("Fresh LocalDB " + name);
var seed = new ProcessStartInfo("dotnet") {UseShellExecute=false,CreateNoWindow=true};
seed.ArgumentList.Add("tools/Kafe2.Demo/bin/Release/net10.0/Kafe2.Demo.dll");
seed.ArgumentList.Add("--seed-only");
seed.Environment["KAFE2_DEMO_DATABASE"]=name;
using var setup=Process.Start(seed)!;
await setup.WaitForExitAsync();
Check(setup.ExitCode == 0,"Catalog seeding failed");
var connection = $@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;TrustServerCertificate=true";
var options=new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options;
var protector=new EphemeralDataProtectionProvider();
var sender=new TestSender();
var otpKey=RandomNumberGenerator.GetBytes(32);
var identityKey=RandomNumberGenerator.GetBytes(32);
await using var db = new KafeDbContext(options);
try
{
    Check(await db.Cities.AnyAsync(c=>c.Name=="بوشهر نمونه"),"Catalog fixture missing");
    var hasher=new PasswordHasher<KafeUser>();
    var names=args is ["--single-portal"] ? new[]{"admin","marketer","owner","multiple","none"} : new[]{"admin","marketer","owner"};
    string FixtureLogin(string path) => path switch
    {
        "admin" when args is ["--single-portal"] => "Admin",
        "marketer" when args is ["--single-portal"] => "b",
        _ => Guid.NewGuid().ToString("N").ToUpperInvariant()
    };
    var accounts=names.Select(path=>new Actor(path,Guid.NewGuid(),FixtureLogin(path),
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
        var u=new KafeUser { Id=a.Id, UserName=a.Login, NormalizedUserName=a.Login.ToUpperInvariant(), TwoFactorEnabled=true,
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
        if(args is ["--single-portal"])
            db.Add(new ScopedRoleAssignment {Id=Guid.NewGuid(),RoleId=role.Id,UserId=accounts[3].Id,CityId=city.Id});
    }
    if(args is ["--single-portal"])
    {
        // Organizational membership without any portal grant or accepted branch.
        var memberRole=new IdentityRole<Guid> { Id=Guid.NewGuid() };
        db.AddRange(memberRole,new IdentityUserRole<Guid> {
            RoleId=memberRole.Id,UserId=accounts.Single(a=>a.Path=="none").Id });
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

    if(args is ["--single-portal"])
    {
        Check(accounts[0].Login=="Admin" && accounts[1].Login=="b" &&
            accounts[0].Password!=accounts[1].Password && !accounts[0].Secret.SequenceEqual(accounts[1].Secret),
            "single-portal identities use independent disposable credentials");
        await using var singleHost=new NormalFactory(connection,protector,sender,otpKey,identityKey);
        using (var pageClient=singleHost.CreateClient(new WebApplicationFactoryClientOptions {
            BaseAddress=new Uri("https://localhost"),AllowAutoRedirect=false}))
        {
            using var entry=await pageClient.GetAsync("/enter");
            Check(entry.StatusCode==HttpStatusCode.OK && entry.Headers.CacheControl is {Private:true,NoStore:true} &&
                (await entry.Content.ReadAsStringAsync()).Contains("data-ready=\"true\""),"HTTPS shared entry");
            using var raw=await pageClient.GetAsync("/ui13-enter.html");
            Check(raw.StatusCode==HttpStatusCode.NotFound,"no static entry template");
        }
        const string endpoint="/ui13/organization/signin";
        foreach(var actor in accounts)
        {
            using var browser=singleHost.CreateClient(new WebApplicationFactoryClientOptions {
                BaseAddress=new Uri("https://localhost"),AllowAutoRedirect=false,HandleCookies=true});
            browser.DefaultRequestHeaders.Add("Origin","https://localhost");
            async Task Denied(object input)
            {
                using var refused=await browser.PostAsJsonAsync(endpoint,input);
                Check(refused.StatusCode==HttpStatusCode.Unauthorized && !refused.Headers.Contains("Set-Cookie") &&
                    (await refused.Content.ReadAsByteArrayAsync()).Length==0,"generic denial without cookie or role");
            }
            var proof=new {actor.Login,actor.Password,code=CurrentCode(actor.Secret)};
            if(actor.Path is "multiple" or "none")
            {
                await Denied(proof);
                Check(!await db.Database.SqlQuery<int>($"SELECT 1 AS [Value] FROM dbo.OrganizationSessions WHERE UserId={actor.Id}").AnyAsync(),
                    $"{actor.Path} account has no issued session");
                continue;
            }
            if(actor.Path=="admin")
            {
                await Denied(new {actor.Login});
                await Denied(new {Login=Guid.NewGuid().ToString("N"),actor.Password,proof.code});
                await Denied(new {actor.Login,Password="wrong",proof.code});
            }
            var key=actor.Path=="admin"?"manager":actor.Path;
            using var accepted=await browser.PostAsJsonAsync(endpoint,proof);
            Check(accepted.StatusCode==HttpStatusCode.OK &&
                (await accepted.Content.ReadFromJsonAsync<Dictionary<string,string>>()) is {Count:1} body &&
                body["role"]==key,"single role returned after both factors");
            var issued=accepted.Headers.GetValues("Set-Cookie").Single().ToLowerInvariant();
            Check(issued.StartsWith("__host-kafe2-ui13-"+key+"=") && issued.Contains("secure") &&
                issued.Contains("httponly") && issued.Contains("samesite=strict"),"secure role cookie");
            using var active=await browser.GetAsync("/ui13/organization/"+key+"/sessions");
            Check(active.StatusCode==HttpStatusCode.OK,"role session accepted");
            await Denied(proof);
        }
        Console.WriteLine("PASS single portal, generic denial, replay, zero and multiple eligible roles");
        return;
    }

    if(args is ["--03c-shared-client"])
    {
        await using var sessionHost=new NormalFactory(connection,protector,sender,otpKey,identityKey);
        await Sessions03C.VerifySharedClient(sessionHost,accounts,sender,CurrentCode);
        return;
    }
    if(args is ["--03c-sessions"])
    {
        var testClock=new SessionTestClock();
        await using var sessionHost=new NormalFactory(connection,protector,sender,otpKey,identityKey,testClock);
        await Sessions03C.Verify(sessionHost,accounts,sender,testClock,CodeAt);
        return;
    }
    await using var auth = new NormalFactory(connection,protector,sender,otpKey,identityKey);
    if(args is ["--03e"])
    {
        await Invitation03E.Verify(()=>new NormalFactory(connection,protector,sender,otpKey,identityKey),
            db,accounts[1],city.Id,ownBranch.Id,CurrentCode);
        await using var legacy = new NormalFactory(connection,protector,sender,otpKey,identityKey);
        await Step03E.Verify(auth,legacy,accounts[2],ownBranch,foreignBranch,CurrentCode);
        return;
    }
    if(args is ["--03b"])
    {
        var output=Directory.CreateDirectory("artifacts/ui13-step03-b-"+Guid.NewGuid().ToString("N")[..8]);
        Console.WriteLine(output.FullName);
        await Step03B.Verify(auth,db,accounts,CurrentCode,output.FullName);
        return;
    }
    var failures=0;
    foreach (var role in new[]{"admin","marketer","owner","customer"})
    {
        try
        {
            using var client=auth.CreateClient(new WebApplicationFactoryClientOptions {
                BaseAddress=new Uri("https://localhost"),AllowAutoRedirect=false,HandleCookies=true});
            client.DefaultRequestHeaders.Add("Origin","https://localhost");
            var customer=role=="customer";
            var path=customer?"/login":$"/{role}/login";
            var area=customer?"/ui13/customer":"/ui13/organization/"+(role=="admin"?"manager":role);
            var page=await client.GetStringAsync(path);
            Check(page.Contains(customer?"ui13-customer.js":"ui13-organization.js"),"inactive page");
            Check((await client.GetAsync(area+"/sessions")).StatusCode==HttpStatusCode.Unauthorized,"initial state");
            HttpResponseMessage login;
            if(customer)
            {
                var mobile=TestSender.Mobile;
                var challenge=await client.PostAsJsonAsync(area+"/challenge",new {mobile});
                Check(challenge.StatusCode==HttpStatusCode.OK,"challenge "+challenge.StatusCode);
                var id=(await challenge.Content.ReadFromJsonAsync<Dictionary<string,Guid>>())!["challengeId"];
                Check(sender.Id==id && sender.Code!=null,"delivery mismatch");
                login=await client.PostAsJsonAsync(area+"/signin",new {challengeId=id,mobile,code=sender.Code});
            }
            else
            {
                var actor=accounts.Single(a=>a.Path==role);
                login=await client.PostAsJsonAsync(area+"/signin",new {actor.Login,actor.Password,code=CurrentCode(actor.Secret)});
            }
            Check(login.StatusCode==HttpStatusCode.NoContent,"signin "+login.StatusCode);
            var cookie=login.Headers.GetValues("Set-Cookie").Single();
            Check(cookie.Contains("secure",StringComparison.OrdinalIgnoreCase)&&cookie.Contains("httponly",StringComparison.OrdinalIgnoreCase),"cookie flags");
            var sessions=await client.GetAsync(area+"/sessions");
            Check(sessions.StatusCode==HttpStatusCode.OK && (await sessions.Content.ReadAsStringAsync()).Contains("\"isCurrent\":true"),"current session "+sessions.StatusCode);
            var logout=await client.PostAsJsonAsync(area+"/signout",new {});
            Check(logout.StatusCode==HttpStatusCode.NoContent,"logout "+logout.StatusCode);
            Check((await client.GetAsync(area+"/sessions")).StatusCode==HttpStatusCode.Unauthorized,"signed out");
            await using var verify = new KafeDbContext(options);
            var token=cookie.Split(';')[0].Split('=',2)[1];
            if(customer)
                Check(await new CustomerSessions(verify,TimeProvider.System,new CustomerOtpCodes(verify,TimeProvider.System,sender,otpKey),identityKey).AuthenticateAsync(token,default)==null,"revocation");
            else
                Check(await new OrganizationSessions(verify,TimeProvider.System,protector,hasher).AuthenticateAsync(token,default)==null,"revocation");
            Console.WriteLine($"PASS in-process HTTPS {path}: anonymous 401, signin 204, current session 200, signout 204, anonymous 401, revoked in store");
        }
        catch(Exception e){Console.WriteLine($"FAIL {role} {e.GetType().Name} "+(e is CheckFailed?e.Message:"")); failures++;}
    }
    await using var guest = new NormalFactory(connection,protector,sender,otpKey,identityKey);
    guest.UseKestrel(k=>k.Listen(IPAddress.Loopback,0));
    using var web=guest.CreateClient();
    var origin=web.BaseAddress!;
    Check(origin.IsLoopback && origin.Scheme=="http","guest loopback");
    var runner=new ProcessStartInfo("node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
    runner.ArgumentList.Add("tests/Kafe2.Step03A/guest.cjs");
    runner.ArgumentList.Add(origin.GetLeftPart(UriPartial.Authority));
    using var node=Process.Start(runner)!;
    var stdout=node.StandardOutput.ReadToEndAsync();
    var stderr=node.StandardError.ReadToEndAsync();
    await node.WaitForExitAsync();
    Console.Write(await stdout);
    Console.Write(await stderr);
    Check(node.ExitCode==0 && failures==0,"incomplete tests");
}
finally
{
    await db.Database.EnsureDeletedAsync();
    Console.WriteLine("Removed this run's generated LocalDB");
}
static void Check(bool pass,string message){if(!pass)throw new CheckFailed(message);}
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
sealed record Actor(string Path,Guid Id,string Login,string Password,byte[] Secret);

sealed class CheckFailed(string message):Exception(message);
sealed class TestSender:ICustomerCodeSender
{
    public const string Mobile="+12025550179";
    public string? Code;
    public Guid Id;
    public Task SendAsync(Guid deliveryId,string destination,string code,CancellationToken ct)
    {
        if(destination!=Mobile)throw new InvalidOperationException();
        Id=deliveryId;Code=code;
        return Task.CompletedTask;
    }
}
sealed class NormalFactory(string connection,IDataProtectionProvider protector,TestSender sender,byte[] otp,byte[] identity,TimeProvider? testClock=null)
    :WebApplicationFactory<GoogleMapMarketGate>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production").UseContentRoot(Path.GetFullPath("src/Kafe2.Web"));
        builder.ConfigureLogging(l=>l.ClearProviders());
        builder.ConfigureServices(s=>{
            s.AddDbContext<KafeDbContext>(o=>o.UseSqlServer(connection));
            s.AddSingleton(protector);
            var clock=testClock??TimeProvider.System;
            s.AddSingleton(clock);
            s.AddScoped<IPasswordHasher<KafeUser>,PasswordHasher<KafeUser>>();
            s.AddScoped<OrganizationSessions>();
            s.AddSingleton<ICustomerCodeSender>(sender);
            s.AddScoped<CustomerOtpCodes>(p=>new(p.GetRequiredService<KafeDbContext>(),clock,sender,otp));
            s.AddScoped<CustomerSessions>(p=>new(p.GetRequiredService<KafeDbContext>(),clock,p.GetRequiredService<CustomerOtpCodes>(),identity));
        });
    }
}
