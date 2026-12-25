using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Data.Common;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

var root=Path.GetFullPath(args[0]);int n=0;
void Need(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);n++;}
var asm=Assembly.Load("Kafe2.Web");
var gate=asm.GetType("Kafe2.Web.StageInitialOrganizationActivation",throwOnError:true)!;
Need(gate.GetProperty("PinsReady",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null) is false,"actual source activation pins still blank");
var map=asm.GetType("Kafe2.Web.Ui13OrganizationPortal",throwOnError:true)!.GetMethod("Map",BindingFlags.Static|BindingFlags.NonPublic)!;
Need(map.GetParameters().Length==3,"existing reflection/render entrypoint signature unchanged");
var roles=new Dictionary<string,string>{{"manager","m"},{"marketer","k"},{"owner","o"}};
foreach(var initial in new[]{true,false}){
 using var rsa=RSA.Create(2048);
 var cr=new CertificateRequest("CN=localhost",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
 using var cert=cr.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddMinutes(10));
 var guard=new NoOpen();
 var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Production",ContentRootPath=root,WebRootPath=Path.Combine(root,"wwwroot"),Args=[]});
 builder.Logging.ClearProviders();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0,l=>l.UseHttps(cert)));
 builder.Services.AddDbContext<KafeDbContext>(o=>o.UseSqlServer("Server=offline.invalid;Database=OfflineOnly;Integrated Security=true;Connect Timeout=1").AddInterceptors(guard));
 builder.Services.AddScoped<OrganizationSessions>();builder.Services.AddSingleton(TimeProvider.System);
 builder.Services.AddScoped<IPasswordHasher<KafeUser>,PasswordHasher<KafeUser>>();
 builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
 var app=builder.Build();map.Invoke(null,[app,false,initial]);await app.StartAsync();
 var address=app.Urls.Single();Need(address.StartsWith("https://127.0.0.1:",StringComparison.Ordinal),"exact local HTTPS only");
 using var handler=new HttpClientHandler{UseCookies=false,AllowAutoRedirect=false,ServerCertificateCustomValidationCallback=(req,server,_,_)=>req.RequestUri?.Host=="127.0.0.1"&&server?.GetCertHashString()==cert.GetCertHashString()};
 using var http=new HttpClient(handler){BaseAddress=new Uri(address),Timeout=TimeSpan.FromSeconds(8)};
 foreach(var (role,prefix) in roles){
  foreach(var (label,token) in new[]{("raw",new string('A',64)),("foreign","o1."+roles.First(x=>x.Key!=role).Value+"."+new string('A',64)),("invalid","garbage")}.Concat(initial?[("synthetic-canonical","o1."+prefix+"."+new string('A',64))]:[])){
   foreach(var (action,method) in new[]{("sessions","GET"),("signout","POST"),("revoke-others","POST"),("signin","POST")}){
    using var req=new HttpRequestMessage(new HttpMethod(method),$"/ui13/organization/{role}/{action}");
    req.Headers.TryAddWithoutValidation("Cookie",$"__Host-kafe2-ui13-{role}={token}");
    if(method=="POST"){req.Headers.TryAddWithoutValidation("Origin",address);req.Content=new StringContent(action=="signin"?"{\"login\":\"\",\"password\":\"\",\"code\":\"\"}":initial?"{\"actionEvidence\":\"fixture-not-real\"}":"{}",Encoding.UTF8,"application/json");}
    using var response=await http.SendAsync(req);
    var set=response.Headers.TryGetValues("Set-Cookie",out var vals)?vals.ToArray():[];
    var status=(int)response.StatusCode;
    var ok=initial?status==503&&set.Length==0:action=="signout"?status==204&&set.Length==1:status==401;
    Need(ok&&response.Headers.CacheControl?.NoStore==true,$"{(initial?"unarmed-initial":"normal")} {role} {action} {label} status {status} expected no-store");
    if(!initial&&action=="signout")Need(set[0].StartsWith($"__Host-kafe2-ui13-{role}=",StringComparison.Ordinal),"normal matching cookie deletion shape remains");
   }
  }
 }
 await app.StopAsync();await app.DisposeAsync();
 Need(guard.Attempts==0,$"{(initial?"unarmed-initial":"normal")} actual mapped routes no SQL opens");
}
Console.WriteLine($"TOTAL {n} actual local HTTPS mapped controls; no real authentication/SQL/host");
sealed class NoOpen:DbConnectionInterceptor{
 private int attempts;public int Attempts=>Volatile.Read(ref attempts);
 public override InterceptionResult ConnectionOpening(DbConnection connection,ConnectionEventData eventData,InterceptionResult result){
  Interlocked.Increment(ref attempts);throw new InvalidOperationException("No DB in fixture");
 }
 public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,ConnectionEventData eventData,InterceptionResult result,CancellationToken ct=default){
  Interlocked.Increment(ref attempts);throw new InvalidOperationException("No DB in fixture");
 }
}
