using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class NormalOrganizationUsernameNamespaceSqlTests
{
    private sealed class Clock(DateTimeOffset now):TimeProvider {public override DateTimeOffset GetUtcNow()=>now;}
    [ContainerSqlFact]
    public async Task NormalInvitationsCannotClaimAnExistingIdentityAndCompetingOwnerWritersReserveExactlyOneName()
    {
        Assert.Null(Environment.GetEnvironmentVariable("KAFE2_WEB_SANDBOX"));
        Assert.Null(Environment.GetEnvironmentVariable("KAFE2_UI13_SHARED_JOURNEY"));
        await using var fixture=await LocalContainerSqlFixture.CreateAsync();
        await using var seed=fixture.Context();
        const string permission="Branch.RegisterMarketer";
        const string secret="fixture synthetic pending password";
        var now=TimeProvider.System.GetUtcNow();
        var clock=new Clock(now);
        var city=new City{Id=Guid.NewGuid(),Name="Synthetic namespace city"};
        var marketer=new KafeUser{Id=Guid.NewGuid(),TwoFactorEnabled=true,SecurityStamp="fixture-marketer"};
        var claimed=new KafeUser{Id=Guid.NewGuid(),UserName="existing-identity",NormalizedUserName="EXISTING-IDENTITY"};
        var role=new IdentityRole<Guid>{Id=Guid.NewGuid(),Name="Synthetic registration scope"};
        if(!await seed.Set<Permission>().AnyAsync(p=>p.Key==permission))seed.Add(new Permission{Key=permission});
        seed.AddRange(city,marketer,claimed,role,new RolePermission{RoleId=role.Id,PermissionKey=permission},
            new ScopedRoleAssignment{Id=Guid.NewGuid(),RoleId=role.Id,UserId=marketer.Id,CityId=city.Id});
        Guid Branch()
        {
            var owner=new KafeUser{Id=Guid.NewGuid()};
            var business=new Business{Id=Guid.NewGuid(),OwnerId=owner.Id,RecruitedById=marketer.Id,PublicName="Synthetic pending venue",Type=VenueType.Cafe};
            var branch=new Branch{Id=Guid.NewGuid(),BusinessId=business.Id,CityId=city.Id,Name="Synthetic pending branch",Address="Synthetic only"};
            seed.AddRange(owner,business,branch);return branch.Id;
        }
        var collision=Branch();var legacyRace=Branch();var existingDraft=Branch();
        await seed.SaveChangesAsync();
        // Test-only seeded role-bound session with synthetic identity; production MFA and route gates unchanged.
        var bearer=OrganizationPortalBearer.Issue(OrganizationPortalRole.Marketer);
        Assert.True(OrganizationSessions.TryPortalBearerDigest(bearer,OrganizationPortalRole.Marketer,out var digest));
        await seed.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount) VALUES({marketer.Id},{new byte[]{1}},-1,0);
            INSERT dbo.OrganizationSessions(Id,UserId,TokenHash,SecurityStamp,IssuedUtc,ExpiresUtc)
            VALUES({Guid.NewGuid()},{marketer.Id},{digest},{marketer.SecurityStamp},{now.AddMinutes(-1)},{now.AddHours(1)});
            """);
        var dp=new EphemeralDataProtectionProvider();
        async Task<CafeEnrollmentResult> Legacy(Guid branch,string login,Guid? actor=null)
        {
            var services=new ServiceCollection().AddScoped<KafeDbContext>(_=>fixture.Context());
            CafeOwnerEnrollmentStore.RegisterInvitations(services);
            await using var provider=services.BuildServiceProvider();
            await using var scope=provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<CafeOwnerEnrollmentStore>().IssueAsync(actor??marketer.Id,branch,login,secret);
        }
        async Task<PendingCafeRegistrationOutcome> NewCafe(string login)
        {
            await using var db=fixture.Context();
            var sessions=new OrganizationSessions(db,clock,dp,new PasswordHasher<KafeUser>());
            return (await new PendingCafeRegistrationWriter(db,clock).RegisterAsync(sessions,bearer,
                new(Guid.NewGuid(),city.Id,"Synthetic new venue","Synthetic address",28.9m,50.8m,login,secret))).Outcome;
        }
        async Task<(int Users,int Drafts)> Counts(string login)
        {
            await using var db=fixture.Context();
            var name=login.ToUpperInvariant();
            return (await db.Users.CountAsync(u=>u.NormalizedUserName==name),
                await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM dbo.CafeOwnerEnrollmentDrafts WHERE NormalizedLogin={name}").SingleAsync());
        }
        // Do not leak username existence to an unauthorized actor.
        Assert.Equal(CafeEnrollmentResult.Forbidden,await Legacy(collision,"existing-identity",claimed.Id));
        Assert.Equal(CafeEnrollmentResult.Conflict,await Legacy(collision,"ExIsting-Identity"));
        Assert.Equal(PendingCafeRegistrationOutcome.Conflict,await NewCafe("existing-identity"));
        Assert.Equal((1,0),await Counts("existing-identity"));
        // Existing owner draft cannot be reused or stranded by another registration.
        Assert.Equal(CafeEnrollmentResult.Saved,await Legacy(existingDraft,"reserved-owner"));
        Assert.Equal(PendingCafeRegistrationOutcome.Conflict,await NewCafe("RESERVED-owner"));
        Assert.Equal((0,1),await Counts("reserved-owner"));
        // Two genuine existing writers, separate SQL contexts, at most one committed reservation.
        var a=Legacy(legacyRace,"race-owner");var b=NewCafe("RACE-owner");
        await Task.WhenAll(a,b);
        Assert.True((a.Result==CafeEnrollmentResult.Saved&&b.Result==PendingCafeRegistrationOutcome.Conflict)||
            (a.Result==CafeEnrollmentResult.Conflict&&b.Result==PendingCafeRegistrationOutcome.Created));
        Assert.Equal((0,1),await Counts("race-owner"));
        var services=new ServiceCollection().AddScoped<KafeDbContext>(_=>fixture.Context());
        CafeOwnerEnrollmentStore.RegisterInvitations(services);
        await using var provider=services.BuildServiceProvider();await using var scope=provider.CreateAsyncScope();
        var store=scope.ServiceProvider.GetRequiredService<CafeOwnerEnrollmentStore>();
        Assert.Null(await store.SignInAsync("reserved-owner","wrong synthetic password"));
        var invitation=Assert.IsType<CafeEnrollmentSession>(await store.SignInAsync("reserved-owner",secret));
        Assert.Equal(existingDraft,invitation.BranchId);
        Assert.Equal(existingDraft,(await store.ReadAsync(invitation.Token))?.BranchId);
        Assert.True(await store.LogoutAsync(invitation.Token));
        Assert.Null(await store.ReadAsync(invitation.Token));
    }
}
