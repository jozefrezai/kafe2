using Kafe2.Application.Auth;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;
using Kafe2.UnitTests;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Kafe2.Step03OwnerIdentityContextSql;

// A test-only direct service/guard fixture. Never maps disabled product routes,
// bypasses a factor, registers a live SMS provider, or claims route acceptance.
public sealed class IdentityContextSqlTests
{
    private const string Secret="Synthetic-Owner-Pass-2026";
    private const string Mobile="+12025550177";
    private sealed class Clock(DateTimeOffset now):TimeProvider {public override DateTimeOffset GetUtcNow()=>now;}
    private sealed class Sender:ICustomerCodeSender
    {
        public ConcurrentDictionary<Guid,string> Capture{get;}=new();
        public Task SendAsync(Guid deliveryId,string destination,string code,CancellationToken ct)
        {
            if(destination!=Mobile)throw new InvalidOperationException("Unapproved synthetic recipient.");
            if(!Capture.TryAdd(deliveryId,code))throw new InvalidOperationException("Duplicate synthetic delivery.");
            return Task.CompletedTask;
        }
    }
    private static string Totp(byte[] secret,DateTimeOffset now)
    {
        Span<byte> counter=stackalloc byte[8];BinaryPrimitives.WriteInt64BigEndian(counter,now.ToUnixTimeSeconds()/30);
        var hash=HMACSHA1.HashData(secret,counter);
        var offset=hash[^1]&15;
        return ((BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(offset,4))&0x7fffffff)%1000000).ToString("D6",System.Globalization.CultureInfo.InvariantCulture);
    }
    private static byte[] DecodeBase32(string text)
    {
        var result=new List<byte>();int val=0,bits=0;
        foreach(var c in text){var digit="ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c);if(digit<0)throw new InvalidOperationException("Invalid test pairing key.");val=(val<<5)|digit;bits+=5;if(bits>=8){bits-=8;result.Add((byte)(val>>bits));val&=(1<<bits)-1;}}
        return result.ToArray();
    }
    [ContainerSqlFact]
    public async Task ActualGuardRejectsStaleProfileBeforePhoneOrPairingWriterAndSameSessionCompletes()
    {
        Assert.Null(Environment.GetEnvironmentVariable("KAFE2_WEB_SANDBOX"));
        Assert.Null(Environment.GetEnvironmentVariable("KAFE2_UI13_SHARED_JOURNEY"));
        await using var fixture=await LocalContainerSqlFixture.CreateAsync();
        var now=TimeProvider.System.GetUtcNow();var clock=new Clock(now);
        var protection=new EphemeralDataProtectionProvider();
        var profileProtector=protection.CreateProtector("Kafe2.OwnerInvitation.ProfileAction.v1");
        var hasher=new PasswordHasher<KafeUser>();var sender=new Sender();
        var otpKey=RandomNumberGenerator.GetBytes(32);var marketerFactor=RandomNumberGenerator.GetBytes(20);
        try
        {
            var assembly=typeof(Ui13MarketerOperations).Assembly;
            var gate=assembly.GetType("Kafe2.Web.PendingOwnerOnboardingGate",true)!.GetProperty("Accepted",BindingFlags.NonPublic|BindingFlags.Static)!;
            Assert.False((bool)gate.GetValue(null)!);
            var issue=assembly.GetType("Kafe2.Web.OwnerInvitationProfileEvidence",true)!.GetMethod("Issue",BindingFlags.NonPublic|BindingFlags.Static)!;
            var guard=assembly.GetType("Kafe2.Web.CafeOwnerInvitations",true)!.GetMethod("ValidateIdentityContextAsync",BindingFlags.NonPublic|BindingFlags.Static)!;
            string Proof(string token,Guid branch)=>(string)issue.Invoke(null,new object?[]{profileProtector,token,branch})!;
            Task<IResult?> Check(string? token,string? evidence,CafeOwnerEnrollmentStore store)=>
                (Task<IResult?>)guard.Invoke(null,new object?[]{profileProtector,token,evidence,
                    (Func<string?,CancellationToken,Task<CafeEnrollmentProfile?>>)store.ReadAsync,CancellationToken.None})!;
            var marketer=new KafeUser{Id=Guid.NewGuid(),UserName="synthetic-marketer",NormalizedUserName="SYNTHETIC-MARKETER",
                TwoFactorEnabled=true,SecurityStamp=Guid.NewGuid().ToString("N")};
            marketer.PasswordHash=hasher.HashPassword(marketer,Secret);
            var city=new City{Id=Guid.NewGuid(),Name="Synthetic identity context city"};
            var role=new IdentityRole<Guid>{Id=Guid.NewGuid(),Name="Synthetic marketer"};
            await using(var db=fixture.Context())
            {
                const string permission="Branch.RegisterMarketer";
                if(!await db.Set<Permission>().AnyAsync(p=>p.Key==permission))db.Add(new Permission{Key=permission});
                db.AddRange(marketer,city,role,new RolePermission{RoleId=role.Id,PermissionKey=permission},
                    new ScopedRoleAssignment{Id=Guid.NewGuid(),RoleId=role.Id,UserId=marketer.Id,CityId=city.Id});
                await db.SaveChangesAsync();
                var protectedFactor=OrganizationSessions.ProtectProvisionedSecret(protection,marketer.Id,marketerFactor);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.OrganizationMfa (UserId,ProtectedSecret,LastCounter,FailedCount)
                    VALUES({marketer.Id},{protectedFactor},-1,0)
                    """);
            }
            string bearer;
            await using(var db=fixture.Context())
            {
                var auth=new OrganizationSessions(db,clock,protection,hasher);
                var logged=await auth.SignInForPortalAsync(marketer.NormalizedUserName!,Secret,Totp(marketerFactor,now),OrganizationPortalRole.Marketer);
                Assert.Equal(OrganizationSignInOutcome.Issued,logged.Outcome);bearer=logged.Bearer!;
            }
            async Task<Guid> Register(string login)
            {
                await using var db=fixture.Context();
                var auth=new OrganizationSessions(db,clock,protection,hasher);
                var result=await new PendingCafeRegistrationWriter(db,clock).RegisterAsync(auth,bearer,
                    new(Guid.NewGuid(),city.Id,"Synthetic "+login,"Synthetic address",28.9m,50.8m,login,Secret));
                Assert.Equal(PendingCafeRegistrationOutcome.Created,result.Outcome);return result.BranchId!.Value;
            }
            var branchA=await Register("owner-context-a");var branchB=await Register("owner-context-b");
            var services=new ServiceCollection().AddScoped<KafeDbContext>(_=>fixture.Context());
            CafeOwnerEnrollmentStore.RegisterInvitations(services);
            await using var provider=services.BuildServiceProvider();
            await using var scope=provider.CreateAsyncScope();
            var store=scope.ServiceProvider.GetRequiredService<CafeOwnerEnrollmentStore>();
            async Task<CafeEnrollmentSession> Open(string login,Guid branch)
            {
                var s=Assert.IsType<CafeEnrollmentSession>(await store.SignInAsync(login,Secret));
                Assert.Equal(branch,s.BranchId);Assert.True(await store.SaveAsync(s.Token,"Synthetic owner",Mobile,"Synthetic draft"));
                Assert.Equal(branch,(await store.ReadAsync(s.Token))?.BranchId);return s;
            }
            var a=await Open("owner-context-a",branchA);
            var proofA=Proof(a.Token,branchA);
            var b=await Open("owner-context-b",branchB);
            // Mirrors normal shared-browser cookie replacement: successful B sign-in then revoke A.
            Assert.True(await store.LogoutAsync(a.Token));
            var proofB=Proof(b.Token,branchB);
            async Task<string> Snapshot()
            {
                await using var db=fixture.Context();
                // Values remain local; compare a digest, not private raw rows.
                var users=await db.Users.AsNoTracking().OrderBy(u=>u.Id).Select(u=>new {u.Id,u.SecurityStamp,u.ConcurrencyStamp,u.PhoneNumberConfirmed,u.TwoFactorEnabled,u.NormalizedUserName,u.PasswordHash}).ToArrayAsync();
                var branches=await db.Branches.AsNoTracking().OrderBy(q=>q.Id).Select(q=>new {q.Id,q.OwnerAcceptance,q.BusinessReview,q.MapReview}).ToArrayAsync();
                var audits=await db.Set<AuditRecord>().CountAsync();
                async Task<string> Data(string sql)=>(await db.Database.SqlQueryRaw<string>(sql).ToArrayAsync()).Single();
                var otp=await Data("SELECT (SELECT Id,AttemptsRemaining,DeliveredUtc,ConsumedUtc,InvalidatedUtc FROM dbo.CustomerOtpChallenges ORDER BY Id FOR JSON PATH) AS [Value]");
                var phone=await Data("SELECT (SELECT ChallengeId,OwnerId,BranchId,PairingEnrollmentId,PairedUtc FROM dbo.PendingOwnerPhoneProofs ORDER BY ChallengeId FOR JSON PATH) AS [Value]");
                var pair=await Data("SELECT (SELECT UserId,EnrollmentId,ConsumedUtc,AttemptsRemaining FROM dbo.OrganizationEnrollment ORDER BY UserId FOR JSON PATH) AS [Value]");
                var mfa=await Data("SELECT (SELECT UserId,LastCounter,FailedCount FROM dbo.OrganizationMfa ORDER BY UserId FOR JSON PATH) AS [Value]");
                return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {users,branches,audits,otp,phone,pair,mfa,deliveries=sender.Capture.Count})));
            }
            async Task Reject(string? token,string? proof,int status)
            {
                var before=await Snapshot();
                var denied=await Check(token,proof,store);
                Assert.Equal(status,(denied as IStatusCodeHttpResult)?.StatusCode);
                if(status==409)
                {
                    var body=(denied as IValueHttpResult)?.Value;
                    Assert.Equal("profile_context_changed",body?.GetType().GetProperty("error")?.GetValue(body));
                }
                Assert.Equal(before,await Snapshot());
            }
            // Stale A evidence against current B fails the common pre-writer guard on all four calls.
            await Reject(b.Token,proofA,409);await Reject(a.Token,proofA,401);
            await Reject(b.Token,null,409);
            Assert.Empty(sender.Capture);
            Assert.Null(await Check(b.Token,proofB,store));
            PendingOwnerPhoneResult challenge;
            await using(var db=fixture.Context())
                challenge=await new PendingOwnerPhoneWriter(db,clock,new CustomerOtpCodes(db,clock,sender,otpKey)).IssueAsync(b.Token,Mobile);
            Assert.Equal(PendingOwnerPhoneOutcome.ChallengeIssued,challenge.Outcome);var challengeId=challenge.ChallengeId!.Value;
            Assert.Single(sender.Capture);
            // Stale verification cannot consume the real one-use code or change owner data.
            await Reject(b.Token,proofA,409);Assert.Null(await Check(b.Token,proofB,store));
            await using(var db=fixture.Context())
            {
                var verified=await new PendingOwnerPhoneWriter(db,clock,new CustomerOtpCodes(db,clock,sender,otpKey)).VerifyAsync(b.Token,Mobile,challengeId,sender.Capture[challengeId]);
                Assert.Equal(PendingOwnerPhoneOutcome.PhoneVerified,verified.Outcome);
            }
            await Reject(b.Token,proofA,409);Assert.Null(await Check(b.Token,proofB,store));
            PendingOwnerMfaResult paired;
            await using(var db=fixture.Context())paired=await new PendingOwnerMfaWriter(db,clock,protection,hasher).BeginAsync(b.Token,challengeId);
            Assert.Equal(PendingOwnerMfaOutcome.Begun,paired.Outcome);
            var enrollmentId=paired.EnrollmentId!.Value;
            await Reject(b.Token,proofA,409);Assert.Null(await Check(b.Token,proofB,store));
            var factor=DecodeBase32(paired.PairingKey!);
            try
            {
                await using(var db=fixture.Context())
                {
                    var completed=await new PendingOwnerMfaWriter(db,clock,protection,hasher).CompleteAsync(b.Token,enrollmentId,"owner-context-b",Secret,Totp(factor,now),true);
                    Assert.Equal(PendingOwnerMfaOutcome.Verified,completed.Outcome);
                }
                await Reject(b.Token,proofB,401);
                await using var authDb=fixture.Context();
                var later=now.AddSeconds(30);
                var auth=new OrganizationSessions(authDb,new Clock(later),protection,hasher);
                var login=await auth.SignInForPortalAsync("OWNER-CONTEXT-B",Secret,Totp(factor,later),OrganizationPortalRole.Owner);
                Assert.Equal(OrganizationSignInOutcome.Issued,login.Outcome);
                var actor=Assert.IsType<OrganizationSessionPrincipal>(await auth.AuthenticateForPortalAsync(login.Bearer,OrganizationPortalRole.Owner));
                var actual=await(from br in authDb.Branches.AsNoTracking() join z in authDb.Businesses.AsNoTracking() on br.BusinessId equals z.Id
                    where z.OwnerId==actor.UserId select br).SingleAsync();
                Assert.Equal(branchB,actual.Id);Assert.Equal(ReviewState.Accepted,actual.OwnerAcceptance);Assert.False(actual.IsPublished);
                Assert.Equal(ReviewState.Pending,(await authDb.Branches.AsNoTracking().SingleAsync(q=>q.Id==branchA)).OwnerAcceptance);
            }
            finally{CryptographicOperations.ZeroMemory(factor);}
        }
        finally{CryptographicOperations.ZeroMemory(marketerFactor);CryptographicOperations.ZeroMemory(otpKey);}
    }
}
