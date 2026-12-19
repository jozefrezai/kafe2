using Microsoft.AspNetCore.Hosting;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

static class Step03B
{
    internal static async Task Templates()
    {
        var output=Directory.CreateDirectory("artifacts/ui13-step03-b-"+Guid.NewGuid().ToString("N")[..8]);
        Console.WriteLine(output.FullName);
        var method=typeof(Kafe2.Web.GoogleMapMarketGate).Assembly.GetType("Kafe2.Web.PortalAvailability")!
            .GetMethod("Disabled", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        foreach(var kind in new[]{"customer","organization"})
        {
            var html=await File.ReadAllTextAsync("src/Kafe2.Web/wwwroot/ui13-"+kind+".html");
            foreach(var bad in new[]{"",html.Replace("<form ","<div "),html.Replace("</form>",""),
                html.Replace("<h1 ","<h3 "),html.Replace("type=\"submit\"",""),html.Replace("<script defer","<script async")})
            {
                var result=(string)method.Invoke(null,[bad])!;
                if(!result.Contains("ورود امن") || !result.EndsWith("</html>") ||
                    System.Text.RegularExpressions.Regex.IsMatch(result,"<(script|form|button|input|a |link|img)",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    throw new CheckFailed("fallback "+kind);
            }
            Console.WriteLine("PASS malformed template "+kind+" 6/6 inert fallback");
        }
        await using var off=new WebApplicationFactory<Kafe2.Web.GoogleMapMarketGate>().WithWebHostBuilder(b=>
            b.UseEnvironment("Production").UseContentRoot(Path.GetFullPath("src/Kafe2.Web")));
        using var offline=off.CreateClient();
        await using var on=new NormalFactory(@"Server=(localdb)\MSSQLLocalDB;Database=Kafe2_Test_"+Guid.NewGuid().ToString("N")+";Integrated Security=true",
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(),new TestSender(),RandomNumberGenerator.GetBytes(32),RandomNumberGenerator.GetBytes(32));
        using var online=on.CreateClient(new WebApplicationFactoryClientOptions {BaseAddress=new Uri("https://localhost")});
        foreach(var role in new[]{"admin","marketer","owner","customer"})
        {
            var path=role=="customer"?"/login":$"/{role}/login";
            var disabled=await offline.GetStringAsync(path);
            var active=await online.GetStringAsync(path);
            if(!disabled.Contains("<input disabled")||disabled.Contains("<script")||!active.Contains("<script defer")||
                role=="customer"&&!active.Contains("customer-session-retry"))throw new CheckFailed("template "+role);
            await File.WriteAllTextAsync(Path.Combine(output.FullName,role+".html"),active);
            Console.WriteLine($"PASS {path} service-off controls disabled and service-ready active form");
        }
    }
    internal static async Task Verify(NormalFactory host, KafeDbContext db, Actor[] actors, Func<byte[],string> current, string output)
    {
        using var client=host.CreateClient(new WebApplicationFactoryClientOptions {
            BaseAddress=new Uri("https://localhost"),AllowAutoRedirect=false,HandleCookies=false});
        client.DefaultRequestHeaders.Add("Origin","https://localhost");
        foreach(var page in new[]{"admin","owner","marketer","customer"})
        {
            var html=await client.GetStringAsync(page=="customer"?"/login":$"/{page}/login");
            if(!html.Contains("<script defer"))throw new CheckFailed("missing active form");
            await File.WriteAllTextAsync(Path.Combine(output,page+".html"),html);
        }
        foreach(var a in actors)
        {
            var role=a.Path=="admin"?"manager":a.Path;
            var backup=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var password=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            db.Add(new IdentityUserToken<Guid> { UserId=a.Id,LoginProvider="KAFE2.Organization",Name="PasswordRecovery.v1",
                Value=Convert.ToHexString(SHA256.HashData(Convert.FromHexString(backup))) });
            await db.SaveChangesAsync();
            async Task VerifyPost(string portal,string proof,string code,HttpStatusCode status)
            {
                using var r=await client.PostAsJsonAsync("/ui13/organization/"+portal+"/recover",
                    new {login=a.Login,backupCode=proof,code,newPassword=password});
                if(r.StatusCode!=status||r.Headers.Contains("Set-Cookie"))
                    throw new CheckFailed($"{role}: expected {status}, got {r.StatusCode} or unexpected cookie");
            }
            await VerifyPost(role=="manager"?"owner":"manager",backup,current(a.Secret),HttpStatusCode.Unauthorized);
            await VerifyPost(role,"",current(a.Secret),HttpStatusCode.Unauthorized);
            await VerifyPost(role,backup,"",HttpStatusCode.Unauthorized);
            await VerifyPost(role,backup,current(a.Secret),HttpStatusCode.NoContent);
            var updated=await db.Users.AsNoTracking().SingleAsync(u=>u.Id==a.Id);
            if(new PasswordHasher<KafeUser>().VerifyHashedPassword(updated,updated.PasswordHash!,password)==PasswordVerificationResult.Failed ||
               await db.Set<IdentityUserToken<Guid>>().AsNoTracking().AnyAsync(t=>t.UserId==a.Id && t.Name=="PasswordRecovery.v1"))
                throw new CheckFailed("stored password or consumption");
            Console.WriteLine($"PASS in-process {role}: wrong role 401, missing backup 401, missing OTP 401, both proofs 204, stored password checked, backup consumed, no session cookie");
        }
    }
}
