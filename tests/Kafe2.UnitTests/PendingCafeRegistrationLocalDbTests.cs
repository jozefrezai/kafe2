using System.Security.Cryptography;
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
            Assert.True(await invitation.SaveAsync(session.Token,"Synthetic Owner","+12025550177","Draft"));
            Assert.True(await invitation.LogoutAsync(session.Token));
            Assert.Null(await invitation.ReadAsync(session.Token));

        }
        finally{await seed.Database.EnsureDeletedAsync();}
    }
}
