using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

if (!OperatingSystem.IsWindows() || args is not [var database, var marker, var playwright, var rawPort] ||
    !Regex.IsMatch(database, @"\AKafe2_Demo_[a-f0-9]{12}\z") ||
    !Guid.TryParseExact(marker, "D", out var deployment) || deployment == Guid.Empty ||
    !int.TryParse(rawPort, out var port) || port is <5220 or >5239)
    throw new InvalidOperationException("A fresh marked synthetic LocalDB and a loopback port are required.");
var root = Directory.GetCurrentDirectory();
foreach (var (file, keys) in new[] { ("artifacts/V3-web-baseline.json", new[]{"Fixture","Source"}),
    ("artifacts/V2/phase08-demo-running.json", new[]{"database"}) })
{
    using var state = JsonDocument.Parse(File.ReadAllText(file));
    if (keys.Any(key => string.Equals(state.RootElement.GetProperty(key).GetString(), database, StringComparison.OrdinalIgnoreCase)))
        throw new InvalidOperationException("Refusing to touch baseline or demo data.");
}
var mode=Environment.GetEnvironmentVariable("KAFE2_UI13_PROOF_MODE");
var directAuth=mode=="direct-auth";
var localBrowserReview=mode is "direct" or "direct-auth";
using var rsa=RSA.Create(2048);
var request=new CertificateRequest(localBrowserReview?"CN=localhost":"CN=127.0.0.1",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
var san=new SubjectAlternativeNameBuilder();
if(localBrowserReview) san.AddDnsName("localhost"); else san.AddIpAddress(IPAddress.Loopback);
request.CertificateExtensions.Add(san.Build());
request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") },true));
using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddMinutes(localBrowserReview?7:20));
using var certificateStore=new X509Store(StoreName.Root,StoreLocation.CurrentUser);
using var publicCertificate=X509CertificateLoader.LoadCertificate(cert.Export(X509ContentType.Cert));
var temporaryTrustAdded=false;
var output=Path.GetFullPath("artifacts/ui13-step03-role-positive");
Directory.CreateDirectory(output);
var pfx=Path.Combine(output, Guid.NewGuid().ToString("N")+".pfx");
var password=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
IHost? app=null;
Task? run=null;
try
{
    await File.WriteAllBytesAsync(pfx,cert.Export(X509ContentType.Pfx,password));
    var variables=new Dictionary<string,string?>{
        ["ASPNETCORE_ENVIRONMENT"]="AuthorizedClientAcceptance",["DOTNET_ENVIRONMENT"]="AuthorizedClientAcceptance",
        ["KAFE2_AUTHORIZED_CLIENT_ACCEPTANCE"]="1",["KAFE2_UI13_ROLE_BROWSER"]="1",
        ["KAFE2_UI13_LOCAL_BROWSER_REVIEW"]=localBrowserReview?"1":null,
        ["KAFE2_AUTHORIZED_CLIENT_DATABASE"]=database,["KAFE2_V3_WEB_LOCALDB"]=database,
        ["KAFE2_AUTHORIZED_CLIENT_MARKER"]=marker,["KAFE2_AUTHORIZED_CLIENT_PORT"]=rawPort,
        ["KAFE2_AUTHORIZED_CLIENT_CERTIFICATE"]=pfx,["KAFE2_AUTHORIZED_CLIENT_CERT_PASSWORD"]=password,
        ["KAFE2_AUTHORIZED_CLIENT_CERT_SHA256"]=cert.GetCertHashString(HashAlgorithmName.SHA256),
        ["KAFE2_WEB_SANDBOX"]=null,["KAFE2_PHASE10_WEB_ACCEPTANCE"]=null,["ASPNETCORE_URLS"]=null,
        ["ASPNETCORE_LOGGING__LOGLEVEL__DEFAULT"]="Warning"
    };
    foreach (var (key,value) in variables) Environment.SetEnvironmentVariable(key,value);
    var built=new TaskCompletionSource<IHost>(TaskCreationOptions.RunContinuationsAsynchronously);
    using var listener=DiagnosticListener.AllListeners.Subscribe(new HostWitness(built));
    var executable=Assembly.Load("Kafe2.Web").EntryPoint!;
    run=Task.Run(async () => {
        var call = executable.Invoke(null, new object[]{new[]{"--contentRoot",Path.Combine(root,"src/Kafe2.Web"),
            "--applicationName","Kafe2.Web","--Logging:LogLevel:Default","Warning"}});
        if (call is Task task) await task;
    });
    var first=await Task.WhenAny(built.Task,run).WaitAsync(TimeSpan.FromSeconds(15));
    if(first==run){await run;throw new InvalidOperationException("Guarded host returned before startup.");}
    app=await built.Task;
    var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using var started=app.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.Register(ready.SetResult);
    await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
    using var scope=app.Services.CreateScope();
    var db=scope.ServiceProvider.GetRequiredService<KafeDbContext>();
    if (await db.Database.GetAppliedMigrationsAsync() is { } migrations && migrations.Any()) throw new InvalidOperationException("Use only a fresh synthetic fixture.");
    await db.Database.MigrateAsync();
    if(localBrowserReview && !directAuth)
    {
        certificateStore.Open(OpenFlags.ReadWrite|OpenFlags.OpenExistingOnly);
        if(certificateStore.Certificates.Find(X509FindType.FindByThumbprint,publicCertificate.Thumbprint,false).Count!=0)
            throw new InvalidOperationException("The generated certificate must be unique.");
        Console.WriteLine("TEMPORARY_LOCALHOST_CERT " + publicCertificate.Thumbprint);
        certificateStore.Add(publicCertificate);
        temporaryTrustAdded=true;
        Console.WriteLine($"READY for browser review: https://localhost:{port}/login (up to 180 seconds)");
        await Task.Delay(TimeSpan.FromSeconds(180));
        return;
    }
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
    if(directAuth)
    {
        certificateStore.Open(OpenFlags.ReadWrite|OpenFlags.OpenExistingOnly);
        if(certificateStore.Certificates.Find(X509FindType.FindByThumbprint,publicCertificate.Thumbprint,false).Count!=0)
            throw new InvalidOperationException("The generated certificate must be unique.");
        Console.WriteLine("TEMPORARY_LOCALHOST_CERT " + publicCertificate.Thumbprint);
        certificateStore.Add(publicCertificate);
        temporaryTrustAdded=true;
        var directDelivery=app.Services.GetRequiredService<Kafe2.Web.Ui13CustomerAcceptanceDelivery>();
        // The current-user-only local pipe is not exposed over HTTP, persists nothing,
        // and serves only the newly seeded synthetic accounts during this review.
        var pipeName="Kafe2-Ui13-Browser-"+Guid.NewGuid().ToString("N");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(180));
        var oneUse=new HashSet<string>(StringComparer.Ordinal);
        Console.WriteLine($"READY for authenticated browser review: https://localhost:{port}/login; PIPE {pipeName}");
        try
        {
            while(!limit.IsCancellationRequested)
            {
                using var pipe=new NamedPipeServerStream(pipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(limit.Token);
                using var reader=new StreamReader(pipe,leaveOpen:true);
                await using var writer=new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};
                var command=await reader.ReadLineAsync(limit.Token);
                if(command=="done") break;
                var account=accounts.SingleOrDefault(a=>a.Path==command);
                if(account is not null && oneUse.Add(account.Path))
                {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new{account.Login,account.Password,Code=CurrentCode(account.Secret)}));
                }
                else if(command is { Length:40 } && command.StartsWith("otp ",StringComparison.Ordinal) &&
                    Guid.TryParseExact(command[4..],"D",out var id) && directDelivery.Take(id) is { } otp)
                {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new{Code=otp}));
                }
                else if(command=="customer") await writer.WriteLineAsync("""{"Mobile":"+12025550183"}""");
                else await writer.WriteLineAsync("{}");
            }
        }
        catch(OperationCanceledException) when(limit.IsCancellationRequested) { }
        finally { foreach(var account in accounts) CryptographicOperations.ZeroMemory(account.Secret); }
        return;
    }
    var recoveryOnly=mode=="recovery";
    var switchOnly=mode=="switch";
    Actor? dual=null;
    if(switchOnly)
    {
        dual=new("admin",Guid.NewGuid(),Guid.NewGuid().ToString("N").ToUpperInvariant(),
            Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),RandomNumberGenerator.GetBytes(20));
        var user=new KafeUser {Id=dual.Id,UserName=dual.Login,NormalizedUserName=dual.Login,
            TwoFactorEnabled=true,SecurityStamp=Guid.NewGuid().ToString("N")};
        user.PasswordHash=hasher.HashPassword(user,dual.Password);
        db.Add(user);
        await db.SaveChangesAsync();
        var grants=await db.Set<ScopedRoleAssignment>().AsNoTracking()
            .Where(a=>a.UserId==accounts[0].Id||a.UserId==accounts[1].Id).ToListAsync();
        db.AddRange(grants.Select(g=>new ScopedRoleAssignment {Id=Guid.NewGuid(),UserId=dual.Id,RoleId=g.RoleId,CityId=g.CityId,BranchId=g.BranchId}));
        await db.SaveChangesAsync();
        var protectedSecret=OrganizationSessions.ProtectProvisionedSecret(protector,dual.Id,dual.Secret);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
            VALUES ({dual.Id},{protectedSecret},-1,0)
            """);
    }
    var recoveryAccounts=accounts.Select((a,i)=>new RecoveryActor(
        new Actor(a.Path, Guid.NewGuid(), Guid.NewGuid().ToString("N").ToUpperInvariant(),
            Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),RandomNumberGenerator.GetBytes(20)),
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),Convert.ToHexString(RandomNumberGenerator.GetBytes(24)))).ToArray();
    foreach(var item in recoveryAccounts)
    {
        var a=item.Account;
        var user=new KafeUser { Id=a.Id, UserName=a.Login,NormalizedUserName=a.Login,TwoFactorEnabled=true,
            SecurityStamp=Guid.NewGuid().ToString("N") };
        user.PasswordHash=hasher.HashPassword(user,a.Password);
        db.Add(user);
        var sourceId=accounts.Single(x=>x.Path==a.Path).Id;
        var assignments=await db.Set<ScopedRoleAssignment>().AsNoTracking()
            .Where(s=>s.UserId==sourceId).ToListAsync();
        foreach(var grant in assignments) db.Add(new ScopedRoleAssignment
            { Id=Guid.NewGuid(),UserId=a.Id,RoleId=grant.RoleId,CityId=grant.CityId,BranchId=grant.BranchId });
        if(a.Path=="owner")
        {
            var owned=new Business { Id=Guid.NewGuid(),OwnerId=a.Id,Type=VenueType.Cafe };
            db.AddRange(owned,new Branch { Id=Guid.NewGuid(),BusinessId=owned.Id,CityId=city.Id,OwnerAcceptance=ReviewState.Accepted });
        }
        db.Add(new IdentityUserToken<Guid> { UserId=a.Id,LoginProvider="KAFE2.Organization",Name="PasswordRecovery.v1",
            Value=Convert.ToHexString(SHA256.HashData(Convert.FromHexString(item.BackupCode))) });
    }
    await db.SaveChangesAsync();
    foreach(var item in recoveryAccounts)
    {
        var a=item.Account;
        var value=OrganizationSessions.ProtectProvisionedSecret(protector,a.Id,a.Secret);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
            VALUES ({a.Id},{value},-1,0)
            """);
    }
    var start=new ProcessStartInfo("node"){RedirectStandardInput=true,UseShellExecute=false,CreateNoWindow=true};
    start.ArgumentList.Add(Path.Combine(root,"tools","Test-Ui13Step03PositiveLogin.cjs"));
    start.Environment["KAFE2_PLAYWRIGHT_CORE"]=Path.GetFullPath(playwright);
    start.Environment["UI13_PORT"]=rawPort;
    start.Environment["UI13_RECOVERY_ONLY"]=recoveryOnly?"1":"0";
    var branchOnly=Environment.GetEnvironmentVariable("KAFE2_UI13_PROOF_MODE")=="branch";
    start.Environment["UI13_SWITCH_ONLY"]=switchOnly?"1":"0";
    start.Environment["UI13_VISUAL_ONLY"]=mode=="visual"?"1":"0";
    start.Environment["UI13_BRANCH_FOREIGN"]=foreignBranch.Id.ToString("D");
    start.Environment["UI13_PIN"]=Convert.ToBase64String(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()));
    using var browser=Process.Start(start) ?? throw new InvalidOperationException("Browser test failed to launch.");
    // Send credentials only into the local child process pipe. Never add them to arguments, files or logs.
    if(dual is not null)
    {
        await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{dual.Login,dual.Password,Secret=Convert.ToBase64String(dual.Secret)}));
        CryptographicOperations.ZeroMemory(dual.Secret);
    }
    else await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(accounts.Select((a,i)=>new
        {a.Path,a.Login,a.Password, Secret=Convert.ToBase64String(a.Secret), RecoveryLogin=recoveryAccounts[i].Account.Login, RecoveryPassword=recoveryAccounts[i].Account.Password, RecoverySecret=Convert.ToBase64String(recoveryAccounts[i].Account.Secret), recoveryAccounts[i].BackupCode, recoveryAccounts[i].NewPassword})));
    browser.StandardInput.Close();
    try { await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(75)); }
    catch (TimeoutException) { if(!browser.HasExited) browser.Kill(entireProcessTree:true); throw; }
    foreach (var a in accounts) CryptographicOperations.ZeroMemory(a.Secret);
    if (browser.ExitCode != 0) { Environment.ExitCode=browser.ExitCode; return; }
    if(recoveryOnly) foreach(var item in recoveryAccounts)
    {
        CryptographicOperations.ZeroMemory(item.Account.Secret);
        var account=await db.Users.AsNoTracking().SingleAsync(u=>u.Id==item.Account.Id);
        if (hasher.VerifyHashedPassword(account,account.PasswordHash!,item.NewPassword)==PasswordVerificationResult.Failed ||
            hasher.VerifyHashedPassword(account,account.PasswordHash!,item.Account.Password)!=PasswordVerificationResult.Failed ||
            await db.Set<IdentityUserToken<Guid>>().AsNoTracking().AnyAsync(t=>t.UserId==account.Id&&t.Name=="PasswordRecovery.v1") ||
            await db.Set<AuditRecord>().AsNoTracking().CountAsync(a=>a.TargetId==account.Id&&a.Action=="Organization.PasswordRecovered")!=1)
            throw new InvalidOperationException("Recovery persistence and audit proof did not pass.");
    }
    if(recoveryOnly) Console.WriteLine("PASS recovery database: three new password hashes, old passwords rejected, backup proofs consumed, one audit record per account");
    if(branchOnly||switchOnly||mode=="visual")return;
    var delivery=app.Services.GetRequiredService<Kafe2.Web.Ui13CustomerAcceptanceDelivery>();
    var check=new ProcessStartInfo("node"){RedirectStandardInput=true,RedirectStandardOutput=true,UseShellExecute=false,CreateNoWindow=true};
    check.ArgumentList.Add(Path.Combine(root,"tools","Test-Ui13Step03CustomerLogin.cjs"));
    foreach(var key in new[]{"KAFE2_PLAYWRIGHT_CORE","UI13_PORT","UI13_PIN"}) check.Environment[key]=start.Environment[key];
    using var customer=Process.Start(check) ?? throw new InvalidOperationException("Customer browser test failed to launch.");
    // The local parent reads and relays the synthetic OTP directly. It never writes credentials to the console.
    await customer.StandardInput.WriteLineAsync("+12025550183");
    await customer.StandardInput.FlushAsync();
    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(105));
    try
    {
        while(await customer.StandardOutput.ReadLineAsync(deadline.Token) is { } line)
        {
            if(line.StartsWith("PASS customer: ",StringComparison.Ordinal)){Console.WriteLine(line);continue;}
            if(!line.StartsWith("OTP ",StringComparison.Ordinal) || !Guid.TryParseExact(line[4..],"D",out var id) ||
                delivery.Take(id) is not { } code) throw new InvalidOperationException("No single-use observation for the isolated challenge.");
            await customer.StandardInput.WriteLineAsync(code);
            await customer.StandardInput.FlushAsync();
        }
        await customer.WaitForExitAsync(deadline.Token);
        Environment.ExitCode=customer.ExitCode;
        if(customer.ExitCode==0 && Environment.GetEnvironmentVariable("KAFE2_UI13_INSPECT_ONCE")=="1")
        {
            Console.WriteLine($"READY for direct BROWSER review: https://127.0.0.1:{port}/login (120 seconds)");
            await Task.Delay(TimeSpan.FromSeconds(120));
        }
    }
    finally { if(!customer.HasExited) customer.Kill(entireProcessTree:true); }
}
finally
{
    try
    {
        if(temporaryTrustAdded)
        {
            certificateStore.Remove(publicCertificate);
            if(certificateStore.Certificates.Find(X509FindType.FindByThumbprint,publicCertificate.Thumbprint,false).Count!=0)
                throw new InvalidOperationException("Temporary certificate cleanup must be verified.");
            Console.WriteLine("PASS temporary certificate removed");
        }
    }
    finally
    {
        try
        {
            if(app is not null) app.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
            if(run is not null && !run.IsCompleted) await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            File.Delete(pfx);
        }
    }
}
static string CurrentCode(byte[] secret)
{
    Span<byte> data=stackalloc byte[8];
    BinaryPrimitives.WriteInt64BigEndian(data,DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30);
    var hash=HMACSHA1.HashData(secret,data);
    var offset=hash[^1]&15;
    var code=(BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(offset,4))&0x7fffffff)%1000000;
    CryptographicOperations.ZeroMemory(hash);
    return code.ToString("D6",System.Globalization.CultureInfo.InvariantCulture);
}
sealed record Actor(string Path,Guid Id,string Login,string Password,byte[] Secret);
sealed record RecoveryActor(Actor Account,string BackupCode,string NewPassword);
sealed class HostWitness(TaskCompletionSource<IHost> built) :
    IObserver<DiagnosticListener>,IObserver<KeyValuePair<string,object?>>
{
    public void OnNext(DiagnosticListener value){if(value.Name=="Microsoft.Extensions.Hosting")value.Subscribe(this);}
    public void OnNext(KeyValuePair<string,object?> value){if(value.Key=="HostBuilt" && value.Value is IHost host) built.TrySetResult(host);}
    public void OnCompleted(){}
    public void OnError(Exception error)=>built.TrySetException(error);
}
