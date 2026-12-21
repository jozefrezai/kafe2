using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

if (!OperatingSystem.IsWindows() || args is not [var database,var assemblyPath,var markerText] ||
    !Regex.IsMatch(database,@"\AKafe2_Demo_[a-f0-9]{12}\z") ||
    !Guid.TryParseExact(markerText,"D",out var marker) || marker==Guid.Empty)
    throw new InvalidOperationException("An isolated accepted Windows fixture and its exact marker are required.");
var work=Path.GetFullPath(assemblyPath);
if(!work.StartsWith(Path.GetFullPath("artifacts")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ||
    !work.EndsWith(Path.DirectorySeparatorChar+"Kafe2.Web.dll",StringComparison.Ordinal) || !File.Exists(work))
    throw new InvalidOperationException("Use only an isolated web build in artifacts.");
using var baseline=JsonDocument.Parse(File.ReadAllText("artifacts/V3-web-baseline.json"));
using var demo=JsonDocument.Parse(File.ReadAllText("artifacts/V2/phase08-demo-running.json"));
if (new[]{baseline.RootElement.GetProperty("Fixture").GetString(),baseline.RootElement.GetProperty("Source").GetString(),
    demo.RootElement.GetProperty("database").GetString()}.Contains(database))
    throw new InvalidOperationException("Do not use the baseline or a running demo.");
var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=database,
    IntegratedSecurity=true,TrustServerCertificate=true,ConnectTimeout=5};
await using(var witness=new SqlConnection(cs.ConnectionString))
{
    await witness.OpenAsync();
    await using var q=witness.CreateCommand();
    q.CommandText="SELECT CASE WHEN COUNT(*)=1 AND SUM(CASE WHEN DeploymentId=@marker THEN 1 ELSE 0 END)=1 THEN 1 ELSE 0 END FROM dbo.AuthorizedClientAcceptanceMarker";
    q.Parameters.AddWithValue("@marker",marker);
    Demand(await q.ExecuteScalarAsync() is 1,"exact isolated fixture marker");
}
using var rsa=RSA.Create(2048);
var request=new CertificateRequest("CN=127.0.0.1",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(IPAddress.Loopback);
request.CertificateExtensions.Add(san.Build());
using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2),DateTimeOffset.UtcNow.AddHours(1));
var pin=cert.GetCertHashString(HashAlgorithmName.SHA256);
var pfx=Path.Combine(Path.GetDirectoryName(work)!,"auth-proof-"+Guid.NewGuid().ToString("N")+".pfx");
var password=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
const int port=5238;
using var selected=new HttpClient(new HttpClientHandler
{
    UseCookies=false,UseProxy=false,AllowAutoRedirect=false,
    ServerCertificateCustomValidationCallback=(r,c,_,err)=>r.RequestUri?.Host=="127.0.0.1" &&
        c is not null && (err is SslPolicyErrors.None or SslPolicyErrors.RemoteCertificateChainErrors) &&
        c.GetCertHashString(HashAlgorithmName.SHA256)==pin
}){BaseAddress=new Uri($"https://127.0.0.1:{port}"),Timeout=TimeSpan.FromSeconds(5)};
using var process=new Process{StartInfo=new ProcessStartInfo("dotnet")
    { WorkingDirectory=Path.GetDirectoryName(work)!,UseShellExecute=false,CreateNoWindow=true,
      RedirectStandardOutput=true,RedirectStandardError=true }};
process.StartInfo.ArgumentList.Add(work);
foreach(var name in new[]{"ASPNETCORE_URLS","ASPNETCORE_ENVIRONMENT","DOTNET_ENVIRONMENT","KAFE2_WEB_SANDBOX","KAFE2_PHASE10_WEB_ACCEPTANCE"})
    process.StartInfo.Environment.Remove(name);
foreach(var (name,value) in new Dictionary<string,string>
{
    ["ASPNETCORE_ENVIRONMENT"]="AuthorizedClientAcceptance",["KAFE2_AUTHORIZED_CLIENT_ACCEPTANCE"]="1",
    ["KAFE2_AUTHORIZED_CLIENT_DATABASE"]=database,["KAFE2_V3_WEB_LOCALDB"]=database,
    ["KAFE2_AUTHORIZED_CLIENT_MARKER"]=markerText,["KAFE2_AUTHORIZED_CLIENT_PORT"]=port.ToString(),
    ["KAFE2_AUTHORIZED_CLIENT_CERTIFICATE"]=pfx,["KAFE2_AUTHORIZED_CLIENT_CERT_PASSWORD"]=password,
    ["KAFE2_AUTHORIZED_CLIENT_CERT_SHA256"]=pin
})process.StartInfo.Environment[name]=value;
var started=false;
try
{
    await File.WriteAllBytesAsync(pfx,cert.Export(X509ContentType.Pfx,password));
    started=process.Start();
    _=process.StandardOutput.ReadToEndAsync();_=process.StandardError.ReadToEndAsync();
    var ready=false;
    for(var i=0;i<60&&!process.HasExited;i++)
    {
        try{using var probe=await selected.GetAsync("/api/v1/me");if(probe.StatusCode==HttpStatusCode.Unauthorized){ready=true;break;}}
        catch(HttpRequestException){}
        await Task.Delay(150);
    }
    Demand(ready,"real guarded HTTPS host rejects bearerless native request");
    const string fictionalPhone="+12025550183";
    var options=new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(cs.ConnectionString).Options;
    var captured=new TestDelivery(fictionalPhone);
    var otpKey=RandomNumberGenerator.GetBytes(32);var identityKey=RandomNumberGenerator.GetBytes(32);
    var clock=TimeProvider.System;
    Guid challenge;
    await using(var db=new KafeDbContext(options))
    {
        var proof=await new CustomerOtpCodes(db,clock,captured,otpKey).IssueAsync(fictionalPhone);
        Demand(proof.Outcome==CustomerCodeSendOutcome.Sent && proof.ChallengeId==captured.Id && captured.Code is {Length:6},
            "real OTP stored and delivered only to the in-memory dummy sender");
        challenge=proof.ChallengeId!.Value;
    }
    async Task<CustomerSessionIssue> Verify(string code)
    {
        await using var db=new KafeDbContext(options);
        return await new CustomerSessions(db,clock,new CustomerOtpCodes(db,clock,captured,otpKey),identityKey)
            .SignInAsync(challenge,fictionalPhone,code);
    }
    var wrong=captured.Code=="000000"?"111111":"000000";
    Demand((await Verify(wrong)).Outcome==CustomerSessionOutcome.VerificationFailed,"wrong code does not mint a session");
    var session=await Verify(captured.Code!);
    Demand(session.Outcome==CustomerSessionOutcome.Issued && session.BearerToken is {Length:64},"real single-use OTP mints a central opaque bearer");
    Demand((await Verify(captured.Code!)).Outcome==CustomerSessionOutcome.VerificationFailed,"consumed proof cannot be replayed");
    Guid expected;
    await using(var db=new KafeDbContext(options))
    {
        var principal=await CustomerSessions.AuthenticateStoredAsync(db,clock,session.BearerToken);
        Demand(principal is not null,"central session can be read from fresh SQL context");
        expected=principal!.CustomerId;
    }
    async Task<HttpResponseMessage> Call(HttpMethod method,string path)
    {
        using var r=new HttpRequestMessage(method,path);
        r.Headers.Authorization=new AuthenticationHeaderValue("Bearer",session.BearerToken);
        return await selected.SendAsync(r);
    }
    using var me=await Call(HttpMethod.Get,"/api/v1/me");
    using var body=JsonDocument.Parse(await me.Content.ReadAsStringAsync());
    Demand(me.StatusCode==HttpStatusCode.OK && body.RootElement.GetProperty("customerId").GetGuid()==expected &&
        (me.Headers.CacheControl?.NoStore??false),"pinned HTTPS main application accepts central bearer for its own account without caching");
    using var revoked=await Call(HttpMethod.Delete,"/api/v1/auth/session");
    using var after=await Call(HttpMethod.Get,"/api/v1/me");
    Demand(revoked.StatusCode==HttpStatusCode.NoContent && after.StatusCode==HttpStatusCode.Unauthorized,
        "revocation in the independent HTTPS app invalidates the OTP-issued bearer");
}
finally
{
    if(started && !process.HasExited){process.Kill();await process.WaitForExitAsync();}
    if(File.Exists(pfx))File.Delete(pfx);
}
static void Demand(bool pass,string name)
{
    if(!pass)throw new InvalidOperationException(name);
    Console.WriteLine("PASS: "+name);
}
sealed class TestDelivery(string only) : ICustomerCodeSender
{
    public Guid Id {get;private set;}
    public string? Code {get;private set;}
    public Task SendAsync(Guid deliveryId,string destination,string code,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(destination!=only || Code is not null)throw new InvalidOperationException("Dummy sender contained to its single fixture.");
        Id=deliveryId;Code=code;return Task.CompletedTask;
    }
}
