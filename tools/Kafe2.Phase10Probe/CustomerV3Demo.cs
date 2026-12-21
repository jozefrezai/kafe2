using System.Net;
using System.Security.Cryptography;
using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Kafe2.Web.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;

internal static class CustomerV3Demo
{
    internal static async Task Run(string connection,TimeProvider time,Guid customer,Guid offer)
    {
        const int port=5204;
        var cfg=new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connection);
        if(!OperatingSystem.IsWindows() || !cfg.IntegratedSecurity ||
            cfg.DataSource!=@"(localdb)\MSSQLLocalDB" || cfg.InitialCatalog!=Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB") ||
            !System.Text.RegularExpressions.Regex.IsMatch(cfg.InitialCatalog,@"\AKafe2_Demo_[a-f0-9]{12}\z"))
            throw new InvalidOperationException("The customer demo needs its own synthetic clone.");

        var b=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="V3LocalProbe"});
        b.Logging.ClearProviders();
        var recovery=Environment.GetEnvironmentVariable("KAFE2_MODEL_RECOVERY_PROBE");
        if(recovery is not null && !OperationalModelRecoveryProbe.TryRegister(b.Services,b.Environment.EnvironmentName,
            connection,recovery,Environment.GetEnvironmentVariable("KAFE2_MODEL_RECOVERY_PROBE_DATABASE"),time))
            throw new InvalidOperationException("For model recovery explicitly identify the isolated probe database.");
        b.Services.AddSingleton<TimeProvider>(time);
        b.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));
        b.Services.AddDbContext<KafeDbContext>(o=>o.UseSqlServer(connection));
        b.Services.AddDbContext<KafeRestaurantWebDbContext>(o=>o.UseSqlServer(connection));
        var otpKey=RandomNumberGenerator.GetBytes(32);
        var idKey=RandomNumberGenerator.GetBytes(32);
        b.Services.AddScoped<CustomerSessions>(p=>{
            var core=p.GetRequiredService<KafeDbContext>();
            return new(core,time,new(core,time,new NoDelivery(),otpKey),idKey);
        });
        b.Services.AddScoped<WebLocationConsentWriter>(p=>new(p.GetRequiredService<KafeRestaurantWebDbContext>(),time,2));
        b.Services.AddScoped<RestaurantWaitInvitationInbox>(p=>new(p.GetRequiredService<KafeRestaurantWebDbContext>(),time));
        b.Services.AddScoped<RestaurantWaitInvitationCheckout>(p=>new(p.GetRequiredService<KafeDbContext>(),time));
        await using var app=b.Build();
        var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using(var scope=app.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<KafeDbContext>();
            var now=time.GetUtcNow();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.AspNetUsers SET PhoneNumberConfirmed=1 WHERE Id={customer};
                INSERT dbo.CustomerSessions(Id,UserId,TokenHash,IssuedUtc,ExpiresUtc)
                VALUES({Guid.NewGuid()},{customer},{Convert.ToHexString(SHA256.HashData(Convert.FromHexString(token)))},{now},{now.AddHours(1)});
                """);
        }
        app.Use(async (http,next)=>{
            var origin=$"http://127.0.0.1:{port}";
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers["X-Content-Type-Options"]="nosniff";
            http.Response.Headers["Referrer-Policy"]="no-referrer";
            http.Response.Headers["Content-Security-Policy"]="default-src 'none'; script-src 'self'; style-src 'self'; font-src 'self'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'";
            if(!Equals(http.Connection.RemoteIpAddress,IPAddress.Loopback) || http.Request.Host.Value!=$"127.0.0.1:{port}" ||
                (!HttpMethods.IsGet(http.Request.Method) && http.Request.Headers.Origin.ToString()!=origin))
            {http.Response.StatusCode=403;return;}
            await next();
        });
        app.MapGet("/",()=>Asset("CustomerV3Demo.html","text/html; charset=utf-8"));
        app.MapGet("/demo.css",()=>Asset("CustomerV3Demo.css","text/css; charset=utf-8"));
        app.MapGet("/typography.css",()=>Asset("typography.css","text/css; charset=utf-8"));
        app.MapGet("/fonts/Vazirmatn.woff2",()=>BinaryAsset("Vazirmatn.woff2","font/woff2"));
        app.MapGet("/fonts/OFL-Vazirmatn.txt",()=>Asset("OFL-Vazirmatn.txt","text/plain; charset=utf-8"));
        app.MapGet("/demo.js",()=>Asset("CustomerV3Demo.js","text/javascript; charset=utf-8"));
        app.MapPost("/demo/session",()=>Results.Ok(new{token,offer}));
        RestaurantPrivateV1.MapPreview(app);
        await app.StartAsync();
        Console.WriteLine($"CUSTOMER DEMO READY http://127.0.0.1:{port}/ (synthetic only)");
        await app.WaitForShutdownAsync();
    }

    private static IResult Asset(string name,string type)
    {
        using var file=typeof(CustomerV3Demo).Assembly.GetManifestResourceStream("CustomerDemo."+name)
            ?? throw new InvalidOperationException("Demo asset missing.");
        using var reader=new StreamReader(file);
        return Results.Content(reader.ReadToEnd(),type);
    }

    private static IResult BinaryAsset(string name,string type)
    {
        using var font=typeof(CustomerV3Demo).Assembly.GetManifestResourceStream("CustomerDemo."+name)
            ?? throw new InvalidOperationException("Demo font missing.");
        using var bytes=new MemoryStream();
        font.CopyTo(bytes);
        return Results.Bytes(bytes.ToArray(),type);
    }

    private sealed class NoDelivery:ICustomerCodeSender
    {
        public Task SendAsync(Guid deliveryId,string destination,string code,CancellationToken ct) =>
            throw new InvalidOperationException("Delivery is disabled in this demo.");
    }
}
