using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;

// A source-matched HTML renderer only. Fake service advertisements deliberately throw
// on resolution. NO auth/SQL endpoint may ever run in this fixture.
var initial=args[0]=="initial";
var root=Path.GetFullPath(args[1]);
var port=int.Parse(args[2]);
using var rsa=RSA.Create(2048);
var req=new CertificateRequest("CN=localhost",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
using var cert=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Production",ContentRootPath=root,WebRootPath=Path.Combine(root,"wwwroot"),Args=[]});
builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port,l=>l.UseHttps(cert)));
builder.Services.AddScoped<KafeDbContext>(_=>throw new InvalidOperationException("NO DB in render harness"));
builder.Services.AddScoped<OrganizationSessions>(_=>throw new InvalidOperationException("NO AUTH in render harness"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IPasswordHasher<KafeUser>>(_=>throw new InvalidOperationException("NO PASSWORD in render harness"));
builder.Services.AddSingleton<IDataProtectionProvider>(_=>throw new InvalidOperationException("NO DATA PROTECTION in render harness"));
var app=builder.Build();
// Strict test-only request barrier before real mapped handlers: only HTML and static
// assets are served. Playwright interception handles synthetic APIs independently.
app.Use(async (http,next)=>{
  var path=http.Request.Path.Value;
  if(http.Request.Method!="GET"||path is null||path.StartsWith("/ui13/",StringComparison.OrdinalIgnoreCase)||path.StartsWith("/api/",StringComparison.OrdinalIgnoreCase))
  {http.Response.StatusCode=503;return;}
  if(initial&&path is "/" or "/index.html"){http.Response.Redirect("/enter");return;}
  if(path=="/login"){http.Response.StatusCode=503;return;}
  await next();
});
app.UseDefaultFiles();app.UseStaticFiles();
var asm=Assembly.Load("Kafe2.Web");
var map=asm.GetType("Kafe2.Web.Ui13OrganizationPortal",throwOnError:true)!.GetMethod("Map",BindingFlags.Static|BindingFlags.NonPublic)!;
map.Invoke(null,[app,false,initial]);
await app.RunAsync();
