using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

sealed class RecoveryClock : TimeProvider
{
    // Only the test host receives this clock. The device clock never changes.
    private DateTimeOffset now=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddMinutes(-20);
    public override DateTimeOffset GetUtcNow()=>now;
    public void Advance()=>now=now.AddSeconds(90);
}

static class OrganizationRecovery
{
    internal static async Task Verify(Actor[] accounts, KafeDbContext db, RecoveryClock clock,
        Func<HttpClient> client, Func<byte[],DateTimeOffset,string> codeAt)
    {
        foreach(var actor in accounts)
        {
            var role=actor.Path=="admin"?"manager":actor.Path;
            var area="/ui13/organization/"+role;
            void Require(bool condition,string step)
            {
                if(!condition)throw new InvalidOperationException(actor.Path+" "+step);
            }
            string Factor()=>codeAt(actor.Secret,clock.GetUtcNow());
            string FreshFactor(){clock.Advance();return Factor();}
            static string Secret()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var backup=Secret();
            var replacement=Secret();
            db.Add(new IdentityUserToken<Guid>{
                UserId=actor.Id,LoginProvider="KAFE2.Organization",Name="PasswordRecovery.v1",
                Value=Convert.ToHexString(SHA256.HashData(Convert.FromHexString(backup)))
            });
            await db.SaveChangesAsync();
            async Task<int> SessionRows(bool activeOnly)
            {
                return await db.Database.SqlQuery<int>($"""
                    SELECT COUNT(*) AS [Value] FROM dbo.OrganizationSessions
                    WHERE UserId={actor.Id} AND ({activeOnly}=0 OR RevokedUtc IS NULL)
                    """).SingleAsync();
            }
            using var previous=client();
            using var recovery=client();
            using var next=client();
            async Task SignIn(HttpClient c,string password,string code,HttpStatusCode expected)
            {
                using var r=await c.PostAsJsonAsync(area+"/signin",new {actor.Login,password,code});
                Require(r.StatusCode==expected,"signin expected "+expected+" got "+r.StatusCode);
                Require(r.Headers.Contains("Set-Cookie")== (expected==HttpStatusCode.NoContent),"sign-in cookie");
            }
            async Task Recover(string path,string password,string code,HttpStatusCode expected)
            {
                using var r=await recovery.PostAsJsonAsync(path+"/recover",new {actor.Login,backupCode=backup,code,newPassword=password});
                Require(r.StatusCode==expected,"recovery expected "+expected+" got "+r.StatusCode);
                Require(!r.Headers.Contains("Set-Cookie"),"recovery cookie");
            }
            async Task Session(HttpClient c,HttpStatusCode status)
            {
                using var r=await c.GetAsync(area+"/sessions");
                Require(r.StatusCode==status,"sessions expected "+status+" got "+r.StatusCode);
            }

            await SignIn(previous,actor.Password,Factor(),HttpStatusCode.NoContent);
            await Session(previous,HttpStatusCode.OK);
            Require(await SessionRows(false)==1 && await SessionRows(true)==1,"initial live session");
            var factor=FreshFactor();
            var other=role=="manager"?"owner":"manager";
            await Recover("/ui13/organization/"+other,replacement,factor,HttpStatusCode.Unauthorized);
            await Session(previous,HttpStatusCode.OK);
            await Recover(area,replacement,factor,HttpStatusCode.NoContent);
            Require(await SessionRows(false)==1 && await SessionRows(true)==0,"recovery must only revoke");
            Require(!await db.Set<IdentityUserToken<Guid>>().AsNoTracking().AnyAsync(t=>t.UserId==actor.Id &&
                t.LoginProvider=="KAFE2.Organization" && t.Name=="PasswordRecovery.v1"),"consumed backup");
            await Session(previous,HttpStatusCode.Unauthorized);
            await Session(recovery,HttpStatusCode.Unauthorized);
            Console.WriteLine($"{role}: wrong role 401, recovery 204 without cookie, session rows 1->1, unrevoked 1->0, both clients 401");
            await Recover(area,Secret(),FreshFactor(),HttpStatusCode.Unauthorized);
            await SignIn(next,actor.Password,FreshFactor(),HttpStatusCode.Unauthorized);
            Require(await SessionRows(false)==1,"no session from failed attempts");
            await SignIn(next,replacement,FreshFactor(),HttpStatusCode.NoContent);
            await Session(next,HttpStatusCode.OK);
            Require(await SessionRows(false)==2 && await SessionRows(true)==1,"only new login active");
            using var logout=await next.PostAsJsonAsync(area+"/signout",new {});
            Require(logout.StatusCode==HttpStatusCode.NoContent,"signout");
            await Session(next,HttpStatusCode.Unauthorized);
            Console.WriteLine($"{role}: consumed backup retry with new MFA 401, old password + fresh MFA 401, new password + fresh MFA 204, sessions 200, logout 204 then 401");
        }
        Console.WriteLine("TestServer HTTPS recovery: 3/3 synthetic roles, normal bootstrap, simulated service clock");
    }
}
