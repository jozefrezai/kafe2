using System.Security.Cryptography;
using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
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

    private sealed class FenceClock(DateTimeOffset now):TimeProvider
    {
        public DateTimeOffset Current {get;set;}=now;
        public override DateTimeOffset GetUtcNow()=>Current;
    }
    private sealed class ExpiryFenceProbe(FenceClock clock, DateTimeOffset expiry, bool replay):DbCommandInterceptor
    {
        public int Hits {get;private set;}
        private void Advance(){Hits++;clock.Current=expiry;}
        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,CommandExecutedEventData eventData,DbDataReader result,CancellationToken cancellationToken=default)
        {if(replay&&command.CommandText.Contains("FROM dbo.AuditRecords a",StringComparison.OrdinalIgnoreCase))Advance();return ValueTask.FromResult(result);}
        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command,CommandExecutedEventData eventData,int result,CancellationToken cancellationToken=default)
        {if(!replay&&command.CommandText.Contains("INSERT dbo.CafeOwnerEnrollmentDrafts",StringComparison.OrdinalIgnoreCase))Advance();return ValueTask.FromResult(result);}
    }

    [Fact]
    public async Task MismatchedContextCannotAuthenticateOrOpenConnection()
    {
        var options=new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer("Server=offline.invalid;Database=OfflineOnly;Integrated Security=true;Connect Timeout=1").Options;
        await using var db=new KafeDbContext(options);await using var other=new KafeDbContext(options);
        var clock=TimeProvider.System;
        var sessions=new OrganizationSessions(other,clock,new EphemeralDataProtectionProvider(),new PasswordHasher<KafeUser>());
        var bearer=OrganizationPortalBearer.Issue(OrganizationPortalRole.Marketer);
        var req=new PendingCafeRegistrationRequest(Guid.NewGuid(),Guid.NewGuid(),"Synthetic fence cafe","Synthetic address",28.9m,50.8m,"FenceOwner","Synthetic-Secret-123");
        var result=await new PendingCafeRegistrationWriter(db,clock).RegisterAsync(sessions,bearer,req);
        Assert.Equal(PendingCafeRegistrationOutcome.Unauthorized,result.Outcome);
        Assert.Null(result.BranchId);
        Assert.Equal(ConnectionState.Closed,db.Database.GetDbConnection().State);
        Assert.Equal(ConnectionState.Closed,other.Database.GetDbConnection().State);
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
            var bearer=OrganizationPortalBearer.Issue(OrganizationPortalRole.Marketer);
            Assert.True(OrganizationSessions.TryPortalBearerDigest(bearer,OrganizationPortalRole.Marketer,out var digest));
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
            async Task<(int Users,int Businesses,int Branches,int Audits,int Drafts)> Counts(){
                await using var fresh=Context();
                return(await fresh.Users.CountAsync(),await fresh.Businesses.CountAsync(),await fresh.Branches.CountAsync(),
                    await fresh.Set<AuditRecord>().CountAsync(),await fresh.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM dbo.CafeOwnerEnrollmentDrafts").SingleAsync());
            }
            var beforeFence=await Counts();
            foreach(bool replayFence in new[]{true,false}){
                var mutable=new FenceClock(now);var probe=new ExpiryFenceProbe(mutable,now.AddHours(1),replayFence);
                var input=replayFence?req:req with{RequestId=Guid.NewGuid(),OwnerLogin="FreshnessFenceOwner",Name="Fence test cafe"};
                await using(var writerDb=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).AddInterceptors(probe).Options)){
                    var liveSessions=new OrganizationSessions(writerDb,mutable,new EphemeralDataProtectionProvider(),new PasswordHasher<KafeUser>());
                    var denied=await new PendingCafeRegistrationWriter(writerDb,mutable).RegisterAsync(liveSessions,bearer,input);
                    Assert.Equal(PendingCafeRegistrationOutcome.Unauthorized,denied.Outcome);Assert.Null(denied.BranchId);Assert.Equal(1,probe.Hits);
                }
                Assert.Equal(beforeFence,await Counts());
            }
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

            // A typed marketer session may be eligible through an exact branch grant,
            // but that scope must not authorize creating a NEW branch. SQL equality
            // pads trailing spaces even with BIN2. The malformed role/city grant
            // must be denied by the writer even if the FK allows storing it.
            await using var scopeSeed=Context();
            var restricted=new KafeUser{Id=Guid.NewGuid(),TwoFactorEnabled=true,SecurityStamp="synthetic-scope"};
            var aliasRole=new IdentityRole<Guid>{Id=Guid.NewGuid()};
            scopeSeed.AddRange(restricted,aliasRole);
            await scopeSeed.SaveChangesAsync();
            await scopeSeed.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.RolePermissions(RoleId,PermissionKey)
                VALUES({aliasRole.Id},{"Branch.RegisterMarketer "})
                """);
            var aliasScope=new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=restricted.Id,RoleId=aliasRole.Id,CityId=city.Id};
            scopeSeed.AddRange(aliasScope,new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=restricted.Id,RoleId=role.Id,BranchId=branch.Id});
            await scopeSeed.SaveChangesAsync();
            var restrictedBearer=OrganizationPortalBearer.Issue(OrganizationPortalRole.Marketer);
            Assert.True(OrganizationSessions.TryPortalBearerDigest(restrictedBearer,OrganizationPortalRole.Marketer,out var restrictedDigest));
            await scopeSeed.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
                VALUES({restricted.Id},{new byte[]{1}},-1,0);
                INSERT dbo.OrganizationSessions(Id,UserId,TokenHash,SecurityStamp,IssuedUtc,ExpiresUtc)
                VALUES({Guid.NewGuid()},{restricted.Id},{restrictedDigest},{restricted.SecurityStamp},{now},{now.AddHours(1)});
                """);
            async Task<PendingCafeRegistrationResult> RegisterRestricted(PendingCafeRegistrationRequest input){
                await using var writerDb=Context();
                var sessions=new OrganizationSessions(writerDb,clock,new EphemeralDataProtectionProvider(),new PasswordHasher<KafeUser>());
                Assert.Equal<Guid?>(restricted.Id,(await sessions.AuthenticateForPortalAsync(restrictedBearer,OrganizationPortalRole.Marketer))?.UserId);
                return await new PendingCafeRegistrationWriter(writerDb,clock).RegisterAsync(sessions,restrictedBearer,input);
            }
            var scopedReq=req with{RequestId=Guid.NewGuid(),OwnerLogin="ScopeAliasOwnerOne",Name="Scope regression cafe"};
            int initialBranches=await scopeSeed.Branches.CountAsync();
            Assert.Equal(PendingCafeRegistrationOutcome.Forbidden,(await RegisterRestricted(scopedReq)).Outcome);
            Assert.Equal(initialBranches,await scopeSeed.Branches.CountAsync());
            aliasScope.CityId=null;await scopeSeed.SaveChangesAsync();
            Assert.Equal(PendingCafeRegistrationOutcome.Forbidden,(await RegisterRestricted(scopedReq)).Outcome);
            Assert.Equal(initialBranches,await scopeSeed.Branches.CountAsync());
            aliasScope.RoleId=role.Id;aliasScope.CityId=city.Id;await scopeSeed.SaveChangesAsync();
            Assert.Equal(PendingCafeRegistrationOutcome.Forbidden,(await RegisterRestricted(scopedReq with{CityId=other.Id})).Outcome);
            Assert.Equal(PendingCafeRegistrationOutcome.Created,(await RegisterRestricted(scopedReq)).Outcome);
            Assert.Equal(initialBranches+1,await scopeSeed.Branches.CountAsync());
            aliasScope.CityId=null;await scopeSeed.SaveChangesAsync();
            Assert.Equal(PendingCafeRegistrationOutcome.Created,(await RegisterRestricted(scopedReq with{RequestId=Guid.NewGuid(),CityId=other.Id,OwnerLogin="ScopeAliasOwnerTwo"})).Outcome);
            Assert.Equal(initialBranches+2,await scopeSeed.Branches.CountAsync());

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
