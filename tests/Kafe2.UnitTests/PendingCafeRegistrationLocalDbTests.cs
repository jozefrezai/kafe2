using System.Security.Cryptography;
using System.Buffers.Binary;
using System.Globalization;
using Kafe2.Application.Auth;
using System.Collections.Concurrent;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class PendingCafeRegistrationLocalDbTests
{
    private sealed class FakeSender:ICustomerCodeSender
    {
        public ConcurrentDictionary<Guid,string> Capture {get;}=new();
        public Task SendAsync(Guid deliveryId,string destination,string code,CancellationToken ct)
        {Capture.TryAdd(deliveryId,code);return Task.CompletedTask;}
    }

    [LocalDbFact]
    public async Task ScopedMarketerCreatesOneNonAuthenticatingPendingOwnerAndInvitation()
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Requires disposable Windows LocalDB.");
        var name="Kafe2_Test_Phase01_"+Guid.NewGuid().ToString("N")[..12];
        var connection=$@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;Connect Timeout=10";
        KafeDbContext Context()=>new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options);
        await using var seed=Context();
        Assert.False(await seed.Database.CanConnectAsync());
        try{
            await seed.Database.MigrateAsync();
            var now=TimeProvider.System.GetUtcNow();var clock=new Phase02SqlFixture.FixedClock(now);
            var marketer=new KafeUser{Id=Guid.NewGuid(),TwoFactorEnabled=true,SecurityStamp="synthetic"};
            var city=new City{Id=Guid.NewGuid(),Name="Synthetic pending city"};
            var other=new City{Id=Guid.NewGuid(),Name="Synthetic pending other city"};
            var role=new IdentityRole<Guid>{Id=Guid.NewGuid()};
            var taken=new KafeUser{Id=Guid.NewGuid(),UserName="ExistingLogin",NormalizedUserName="EXISTINGLOGIN"};
            seed.AddRange(marketer,city,other,role,taken,new Permission{Key="Branch.RegisterMarketer"},
                new RolePermission{RoleId=role.Id,PermissionKey="Branch.RegisterMarketer"},
                new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=marketer.Id,RoleId=role.Id,CityId=city.Id});
            await seed.SaveChangesAsync();
            var bearer=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var digest=Convert.ToHexString(SHA256.HashData(Convert.FromHexString(bearer)));
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
                VALUES({marketer.Id},{new byte[]{1}},-1,0);
                INSERT dbo.OrganizationSessions(Id,UserId,TokenHash,SecurityStamp,IssuedUtc,ExpiresUtc)
                VALUES({Guid.NewGuid()},{marketer.Id},{digest},{marketer.SecurityStamp},{now},{now.AddHours(1)});
                """);
            var req=new PendingCafeRegistrationRequest(Guid.NewGuid(),city.Id,"Pending Cafe","Synthetic address",28.9m,50.8m,
                "pending-owner","Synthetic-Secret-123");
            async Task<PendingCafeRegistrationResult> Register(PendingCafeRegistrationRequest input){
                await using var db=Context();
                var sessions=new OrganizationSessions(db,clock,new EphemeralDataProtectionProvider(),new PasswordHasher<KafeUser>());
                return await new PendingCafeRegistrationWriter(db,clock).RegisterAsync(sessions,bearer,input);
            }
            Assert.Equal(PendingCafeRegistrationOutcome.Forbidden,(await Register(req with{CityId=other.Id})).Outcome);
            Assert.Equal(PendingCafeRegistrationOutcome.Conflict,(await Register(req with{OwnerLogin="ExistingLogin"})).Outcome);
            var applied=await Register(req);Assert.Equal(PendingCafeRegistrationOutcome.Created,applied.Outcome);
            Assert.Equal(applied.BranchId,(await Register(req)).BranchId);
            Assert.Equal(PendingCafeRegistrationOutcome.Conflict,(await Register(req with{OwnerPassword="Different-Synthetic-Secret"})).Outcome);
            Assert.Equal(PendingCafeRegistrationOutcome.Conflict,(await Register(req with{RequestId=Guid.NewGuid()})).Outcome);
            await using var check=Context();
            var branch=await check.Branches.SingleAsync();var business=await check.Businesses.SingleAsync();
            var owner=await check.Users.SingleAsync(u=>u.Id==business.OwnerId);
            Assert.Equal(ReviewState.Pending,branch.OwnerAcceptance);Assert.Equal(ReviewState.Pending,branch.BusinessReview);
            Assert.Equal(ReviewState.Pending,branch.MapReview);Assert.False(branch.IsPublished);
            Assert.NotEqual(marketer.Id,owner.Id);Assert.Null(owner.UserName);Assert.Null(owner.PasswordHash);
            Assert.Null(owner.PhoneNumber);Assert.False(owner.PhoneNumberConfirmed);Assert.False(owner.TwoFactorEnabled);
            Assert.False(await check.Set<ScopedRoleAssignment>().AnyAsync(r=>r.UserId==owner.Id));
            var verifier=await check.Database.SqlQuery<string>($"""
                SELECT PasswordVerifier AS [Value] FROM dbo.CafeOwnerEnrollmentDrafts
                WHERE BranchId={branch.Id} AND IssuedById={marketer.Id} AND NormalizedLogin={"PENDING-OWNER"}
                """).SingleAsync();
            Assert.NotEqual(req.OwnerPassword,verifier);
            Assert.NotEqual(PasswordVerificationResult.Failed,new PasswordHasher<KafeUser>()
                .VerifyHashedPassword(new KafeUser(),verifier,req.OwnerPassword!));
            Assert.Null(await new PublicBranchReader(check).FindAsync(branch.Id));
            // Exercise the existing normal pending invitation service against the new
            // writer's atomic draft, without issuing unrestricted organization access.
            var services=new ServiceCollection();
            services.AddScoped<KafeDbContext>(_=>Context());
            CafeOwnerEnrollmentStore.RegisterInvitations(services);
            await using var provider=services.BuildServiceProvider();
            await using var scope=provider.CreateAsyncScope();
            var invitation=scope.ServiceProvider.GetRequiredService<CafeOwnerEnrollmentStore>();
            Assert.Null(await invitation.SignInAsync(req.OwnerLogin,"Wrong-Synthetic-Password"));
            var session=await invitation.SignInAsync(req.OwnerLogin,req.OwnerPassword);
            Assert.NotNull(session);Assert.Equal(branch.Id,session.BranchId);
            Assert.Equal(branch.Id,(await invitation.ReadAsync(session.Token))?.BranchId);
            // The profile phone is explicit, and the proof is bound to the exact
            // pending branch; a customer session does not get converted.
            Assert.True(await invitation.SaveAsync(session.Token,"Synthetic Owner","+12025550177","Draft"));
            var sender=new FakeSender();var otpKey=RandomNumberGenerator.GetBytes(32);
            async Task<PendingOwnerPhoneResult> IssuePhone(string token,string phone){
                await using var db=Context();
                return await new PendingOwnerPhoneWriter(db,clock,new CustomerOtpCodes(db,clock,sender,otpKey))
                    .IssueAsync(token,phone);
            }
            async Task<PendingOwnerPhoneResult> VerifyPhone(string token,string phone,Guid id,string code){
                await using var db=Context();
                return await new PendingOwnerPhoneWriter(db,clock,new CustomerOtpCodes(db,clock,sender,otpKey))
                    .VerifyAsync(token,phone,id,code);
            }
            Assert.Equal(PendingOwnerPhoneOutcome.Unauthorized,(await IssuePhone(new string('F',64),"+12025550177")).Outcome);
            Assert.Equal(PendingOwnerPhoneOutcome.Invalid,(await IssuePhone(session.Token,"+12025550178")).Outcome);
            Assert.Empty(sender.Capture);
            var challenge=await IssuePhone(session.Token,"+12025550177");
            Assert.Equal(PendingOwnerPhoneOutcome.ChallengeIssued,challenge.Outcome);
            var challengeId=challenge.ChallengeId!.Value;
            var otp=sender.Capture[challengeId];
            Assert.Equal(PendingOwnerPhoneOutcome.PhoneVerified,(await VerifyPhone(session.Token,"+12025550177",challengeId,otp)).Outcome);
            await using var verified=Context();
            var bound=await verified.Users.AsNoTracking().SingleAsync(u=>u.Id==owner.Id);
            Assert.True(bound.PhoneNumberConfirmed);Assert.Equal("+12025550177",bound.PhoneNumber);
            Assert.Null(bound.UserName);Assert.Null(bound.PasswordHash);Assert.False(bound.TwoFactorEnabled);
            Assert.False((await verified.Branches.SingleAsync()).IsPublished);
            Assert.Equal(0,await verified.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM dbo.OrganizationMfa WHERE UserId={bound.Id}
                """).SingleAsync());
            Assert.Equal(PendingOwnerPhoneOutcome.Invalid,(await VerifyPhone(session.Token,"+12025550177",challengeId,otp)).Outcome);

            // One fresh proof may start exactly one MFA pairing for this session.
            var protection=new EphemeralDataProtectionProvider();var hasher=new PasswordHasher<KafeUser>();
            async Task<PendingOwnerMfaResult> BeginMfa(string token,Guid proof){
                await using var db=Context();
                return await new PendingOwnerMfaWriter(db,clock,protection,hasher).BeginAsync(token,proof);
            }
            async Task<PendingOwnerMfaResult> CompleteMfa(string token,Guid pairing,string secret,string otp,bool accept){
                await using var db=Context();
                return await new PendingOwnerMfaWriter(db,clock,protection,hasher)
                    .CompleteAsync(token,pairing,req.OwnerLogin,secret,otp,accept);
            }
            Assert.Equal(PendingOwnerMfaOutcome.Unauthorized,(await BeginMfa(new string('F',64),challengeId)).Outcome);
            var pair=await BeginMfa(session.Token,challengeId);Assert.Equal(PendingOwnerMfaOutcome.Begun,pair.Outcome);
            Assert.NotNull(pair.PairingKey);var pairing=pair.EnrollmentId!.Value;
            Assert.Equal(PendingOwnerMfaOutcome.Unavailable,(await BeginMfa(session.Token,challengeId)).Outcome);
            var secretBytes=DecodeBase32(pair.PairingKey!);var totp=Code(secretBytes,now);
            Assert.Equal(PendingOwnerMfaOutcome.Invalid,(await CompleteMfa(session.Token,pairing,req.OwnerPassword!,totp,false)).Outcome);
            await using(var genericDb=Context())
            {
                // A regular enrollment request cannot consume the restricted owner's pairing.
                var generic=new OrganizationEnrollmentWriter(genericDb,clock,new CustomerOtpCodes(genericDb,clock,sender,otpKey),
                    protection,hasher);
                Assert.Equal(EnrollmentOutcome.Prohibited,(await generic.CompleteAsync(owner.Id,pairing,req.OwnerLogin!,
                    req.OwnerPassword!,totp)).Outcome);
            }
            Assert.Equal(PendingOwnerMfaOutcome.Invalid,(await CompleteMfa(session.Token,pairing,"Wrong-Synthetic-Password",totp,true)).Outcome);
            Assert.Equal(PendingOwnerMfaOutcome.Verified,(await CompleteMfa(session.Token,pairing,req.OwnerPassword!,totp,true)).Outcome);
            Assert.Null(await invitation.ReadAsync(session.Token));
            Assert.Null(await invitation.SignInAsync(req.OwnerLogin,req.OwnerPassword));
            await using var complete=Context();
            var finalOwner=await complete.Users.AsNoTracking().SingleAsync(u=>u.Id==owner.Id);
            var finalBranch=await complete.Branches.AsNoTracking().SingleAsync(b=>b.Id==branch.Id);
            Assert.True(finalOwner.TwoFactorEnabled);Assert.True(finalOwner.PhoneNumberConfirmed);
            Assert.Equal(req.OwnerLogin,finalOwner.UserName);
            Assert.NotEqual(PasswordVerificationResult.Failed,hasher.VerifyHashedPassword(finalOwner,finalOwner.PasswordHash!,req.OwnerPassword!));
            Assert.Equal(ReviewState.Accepted,finalBranch.OwnerAcceptance);
            Assert.Equal(ReviewState.Pending,finalBranch.BusinessReview);Assert.Equal(ReviewState.Pending,finalBranch.MapReview);
            Assert.False(finalBranch.IsPublished);
            // After pairing, sign in through the ordinary owner portal with a new TOTP step.
            await using var authDb=Context();
            var after=now.AddSeconds(30);var auth=new OrganizationSessions(authDb,new Phase02SqlFixture.FixedClock(after),protection,hasher);
            var logged=await auth.SignInForPortalAsync(req.OwnerLogin!.ToUpperInvariant(),req.OwnerPassword!,Code(secretBytes,after),OrganizationPortalRole.Owner);
            Assert.Equal(OrganizationSignInOutcome.Issued,logged.Outcome);
            Assert.NotNull(logged.Bearer);
            CryptographicOperations.ZeroMemory(secretBytes);

        }
        finally{await seed.Database.EnsureDeletedAsync();}
    }
    private static byte[] DecodeBase32(string text){
        const string alphabet="ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var output=new List<byte>();int pending=0,bits=0;
        foreach(var c in text){pending=(pending<<5)|alphabet.IndexOf(c);bits+=5;
            if(bits>=8){bits-=8;output.Add((byte)(pending>>bits));pending&=(1<<bits)-1;}}
        return output.ToArray();
    }
    private static string Code(byte[] key,DateTimeOffset now){
        Span<byte> time=stackalloc byte[8];BinaryPrimitives.WriteInt64BigEndian(time,now.ToUnixTimeSeconds()/30);
        var mac=HMACSHA1.HashData(key,time);var offset=mac[^1]&15;
        return ((BinaryPrimitives.ReadInt32BigEndian(mac.AsSpan(offset,4))&int.MaxValue)%1_000_000)
            .ToString("D6",CultureInfo.InvariantCulture);
    }
}
