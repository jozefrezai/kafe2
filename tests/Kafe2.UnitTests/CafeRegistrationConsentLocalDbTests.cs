using System.Security.Cryptography;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CafeRegistrationConsentLocalDbTests
{
    [LocalDbFact]
    public async Task ConsentIsScopedSingleUseAndAtomicallyCreatesPendingBranch()
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Requires disposable Windows LocalDB.");
        var name = "Kafe2_Test_Phase01_" + Guid.NewGuid().ToString("N")[..12];
        var connection = $@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;Connect Timeout=10";
        KafeDbContext Context() => new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options);
        await using var seed = Context();
        Assert.False(await seed.Database.CanConnectAsync());
        try
        {
            await seed.Database.MigrateAsync();
            var now = Phase02SqlFixture.Noon;
            var clock = new Phase02SqlFixture.FixedClock(now);
            var owner = new KafeUser { Id = Guid.NewGuid(), PhoneNumber = "+000000000001", PhoneNumberConfirmed = true };
            var marketer = new KafeUser { Id = Guid.NewGuid(), TwoFactorEnabled = true, SecurityStamp = "synthetic" };
            var city = new City { Id = Guid.NewGuid(), Name = "Synthetic consent city" };
            var other = new City { Id = Guid.NewGuid(), Name = "Synthetic consent other city" };
            var role = new IdentityRole<Guid> { Id = Guid.NewGuid() };
            seed.AddRange(owner,marketer,city,other,role,new Permission { Key = "Branch.RegisterMarketer" },
                new RolePermission { RoleId = role.Id, PermissionKey = "Branch.RegisterMarketer" },
                new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = marketer.Id, RoleId = role.Id, CityId = city.Id });
            await seed.SaveChangesAsync();
            // Seed only synthetic already-authenticated session records; this test is
            // consent authorization and atomicity, not OTP/MFA sign-in acceptance.
            string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            string Hash(string t) => Convert.ToHexString(SHA256.HashData(Convert.FromHexString(t)));
            var ownerBearer = Token(); var marketerBearer = OrganizationPortalBearer.Issue(OrganizationPortalRole.Marketer);
            Assert.True(OrganizationSessions.TryPortalBearerDigest(marketerBearer,OrganizationPortalRole.Marketer,out var marketerDigest));
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.CustomerSessions(Id,UserId,TokenHash,IssuedUtc,ExpiresUtc)
                VALUES({Guid.NewGuid()},{owner.Id},{Hash(ownerBearer)},{now},{now.AddHours(1)});
                INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
                VALUES({marketer.Id},{new byte[]{1}},-1,0);
                INSERT dbo.OrganizationSessions(Id,UserId,TokenHash,SecurityStamp,IssuedUtc,ExpiresUtc)
                VALUES({Guid.NewGuid()},{marketer.Id},{marketerDigest},{marketer.SecurityStamp},{now},{now.AddHours(1)});
                """);
            CustomerSessions Customer(KafeDbContext db, TimeProvider time) => new(db,time,null!,new byte[32]);
            OrganizationSessions Marketer(KafeDbContext db, TimeProvider time) => new(db,time,
                new EphemeralDataProtectionProvider(),new PasswordHasher<KafeUser>());
            await using var issue = Context();
            var consent = await new CafeRegistrationConsentStore(issue,clock).IssueAsync(Customer(issue,clock),ownerBearer);
            Assert.Equal(CafeConsentOutcome.Issued,consent.Outcome);
            Assert.NotNull(consent.Code);
            await using var throttle = Context();
            Assert.Equal(CafeConsentOutcome.Throttled,(await new CafeRegistrationConsentStore(throttle,clock)
                .IssueAsync(Customer(throttle,clock),ownerBearer)).Outcome);
            async Task<CafeRecruitmentResult> Register(Guid cityId,string title,TimeProvider time,string? code)
            {
                await using var db = Context();
                return await new CafeRegistrationConsentStore(db,time).RegisterAsync(Marketer(db,time),marketerBearer,
                    code,cityId,title,"Synthetic address",28.9m,50.8m);
            }
            Assert.Equal(CafeRecruitmentOutcome.Forbidden,(await Register(other.Id,"Cafe",clock,consent.Code)).Outcome);
            Assert.Equal(CafeRecruitmentOutcome.Unavailable,(await Register(city.Id,"Cafe",clock,Token())).Outcome);
            Assert.Equal(CafeRecruitmentOutcome.Unavailable,(await Register(city.Id,"Cafe",
                new Phase02SqlFixture.FixedClock(now.AddMinutes(16)),consent.Code)).Outcome);
            var created = await Register(city.Id,"Cafe",clock,consent.Code);
            Assert.Equal(CafeRecruitmentOutcome.Created,created.Outcome);
            var replay = await Register(city.Id,"Cafe",clock,consent.Code);
            Assert.Equal(CafeRecruitmentOutcome.Replayed,replay.Outcome);
            Assert.Equal(created.BranchId,replay.BranchId);
            Assert.Equal(CafeRecruitmentOutcome.Changed,(await Register(city.Id,"Different cafe",clock,consent.Code)).Outcome);
            await using var check = Context();
            var branch = await check.Branches.SingleAsync();
            Assert.Equal(ReviewState.Pending,branch.OwnerAcceptance);
            Assert.Equal(ReviewState.Pending,branch.BusinessReview);
            Assert.Equal(ReviewState.Pending,branch.MapReview);
            Assert.Equal(owner.Id,(await check.Businesses.SingleAsync()).OwnerId);
            Assert.Equal(1,await check.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM dbo.CafeRegistrationConsents
                WHERE ClaimedById={marketer.Id} AND BranchId={branch.Id} AND TokenDigest={Convert.FromHexString(Hash(consent.Code!))}
                """).SingleAsync());
            Assert.Null(await Customer(check,clock).AuthenticateAsync(ownerBearer));
        }
        finally { await seed.Database.EnsureDeletedAsync(); }
    }
}
