using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

/// <summary>Future LocalDB-only acceptance: uses existing uniquely named dedicated fixture; no real user/host.</summary>
public sealed class OrganizationPortalRoleBindingLocalDbTests
{
    private static readonly byte[] SyntheticKey=Encoding.ASCII.GetBytes("12345678901234567890"); // public RFC test key
    private static string Code(DateTimeOffset t)
    {
        Span<byte> data=stackalloc byte[8];BinaryPrimitives.WriteInt64BigEndian(data,t.ToUnixTimeSeconds()/30);
        var mac=HMACSHA1.HashData(SyntheticKey,data);
        return ((BinaryPrimitives.ReadInt32BigEndian(mac.AsSpan(mac[^1]&15,4))&int.MaxValue)%1_000_000).ToString("D6",CultureInfo.InvariantCulture);
    }

    [LocalDbFact]
    public async Task SameAccountMultiRoleRequiresFreshMfaAndScopedBearerAcrossSessionLifecycle()
    {
        // Phase02SqlFixture.Context refuses every DB name except Kafe2_Test_Phase01_<12 lower hex>,
        // uses fixed LocalDB endpoint/integrated security; disposable suite owns DB cleanup.
        var time0=DateTimeOffset.FromUnixTimeSeconds(59);var time1=time0.AddSeconds(30);var time2=time1.AddSeconds(30);var time3=time2.AddSeconds(30);
        var protection=new EphemeralDataProtectionProvider();var hasher=new PasswordHasher<KafeUser>();
        const string password="Synthetic-role-fixture-only-password";
        KafeUser User()=>new(){Id=Guid.NewGuid(),UserName=Guid.NewGuid().ToString("N"),TwoFactorEnabled=true,SecurityStamp=Guid.NewGuid().ToString("N")};
        var multi=User();var other=User();var managerRole=new IdentityRole<Guid>{Id=Guid.NewGuid()};var marketerRole=new IdentityRole<Guid>{Id=Guid.NewGuid()};
        var city=new City{Id=Guid.NewGuid(),Name="Synthetic-role-"+Guid.NewGuid().ToString("N")};
        var managerGrant=new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=multi.Id,RoleId=managerRole.Id,CityId=city.Id};
        var marketerGrant=new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=multi.Id,RoleId=marketerRole.Id,CityId=city.Id};
        await using var seed=Phase02SqlFixture.Context();
        foreach(var user in new[]{multi,other})
        {
            user.NormalizedUserName=user.UserName!.ToUpperInvariant();user.PasswordHash=hasher.HashPassword(user,password);seed.Add(user);
        }
        foreach(var key in new[]{"Branch.Admission","Branch.RegisterMarketer"})
            if(!await seed.Set<Permission>().AsNoTracking().AnyAsync(p=>p.Key==key))seed.Add(new Permission{Key=key});
        seed.AddRange(city,managerRole,marketerRole,managerGrant,marketerGrant,
            new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=other.Id,RoleId=managerRole.Id,CityId=city.Id},
            new RolePermission{RoleId=managerRole.Id,PermissionKey="Branch.Admission"},new RolePermission{RoleId=marketerRole.Id,PermissionKey="Branch.RegisterMarketer"});
        await seed.SaveChangesAsync();
        foreach(var user in new[]{multi,other})
        {
            var secret=OrganizationSessions.ProtectProvisionedSecret(protection,user.Id,SyntheticKey);
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount) VALUES({user.Id},{secret},-1,0)
                """);
        }
        OrganizationSessions Sessions(KafeDbContext db,DateTimeOffset t)=>new(db,new Phase02SqlFixture.FixedClock(t),protection,hasher);
        async Task<OrganizationSignInResult> Enter(KafeUser user,DateTimeOffset t,OrganizationPortalRole? role=null,bool single=false)
        {
            await using var db=Phase02SqlFixture.Context();var s=Sessions(db,t);
            if(single)return await s.SignInForSinglePortalAsync(user.NormalizedUserName!,password,Code(t));
            return role is {} r?await s.SignInForPortalAsync(user.NormalizedUserName!,password,Code(t),r):await s.SignInAsync(user.NormalizedUserName!,password,Code(t));
        }
        // Generic legacy session remains raw but cannot authorize ANY normal role.
        var legacy=await Enter(multi,time0);Assert.Equal(OrganizationSignInOutcome.Issued,legacy.Outcome);Assert.Equal(64,legacy.Bearer!.Length);
        // Multi-role unified flow refuses without consuming the valid TOTP, then direct role succeeds using the same step.
        var unified=await Enter(multi,time1,single:true);Assert.Equal(OrganizationSignInOutcome.Prohibited,unified.Outcome);Assert.Null(unified.Bearer);
        var m=await Enter(multi,time1,OrganizationPortalRole.Manager);Assert.Equal(OrganizationSignInOutcome.Issued,m.Outcome);
        Assert.True(OrganizationSessions.IsPortalBearer(m.Bearer,OrganizationPortalRole.Manager));
        Assert.Equal(OrganizationSignInOutcome.Invalid,(await Enter(multi,time1,OrganizationPortalRole.Marketer)).Outcome);
        var k=await Enter(multi,time2,OrganizationPortalRole.Marketer);Assert.Equal(OrganizationSignInOutcome.Issued,k.Outcome);
        Assert.True(OrganizationSessions.IsPortalBearer(k.Bearer,OrganizationPortalRole.Marketer));
        var o=await Enter(other,time2,single:true);Assert.Equal(OrganizationSignInOutcome.Issued,o.Outcome);
        Assert.Equal(OrganizationPortalRole.Manager,o.SinglePortal);Assert.True(OrganizationSessions.IsPortalBearer(o.Bearer,OrganizationPortalRole.Manager));
        await using var read=Phase02SqlFixture.Context();var svc=Sessions(read,time2);
        Assert.Equal(multi.Id,(await svc.AuthenticateForPortalAsync(m.Bearer,OrganizationPortalRole.Manager))?.UserId);
        Assert.Equal(multi.Id,(await svc.AuthenticateForPortalAsync(k.Bearer,OrganizationPortalRole.Marketer))?.UserId);
        Assert.Equal(multi.Id,(await svc.AuthenticateAsync(legacy.Bearer))?.UserId);
        foreach(var role in Enum.GetValues<OrganizationPortalRole>())Assert.Null(await svc.AuthenticateForPortalAsync(legacy.Bearer,role));
        Assert.Null(await svc.AuthenticateAsync(m.Bearer));Assert.Null(await svc.AuthenticateAsync(k.Bearer));
        Assert.Null(await svc.AuthenticateForPortalAsync(m.Bearer,OrganizationPortalRole.Marketer));
        Assert.Null(await svc.AuthenticateForPortalAsync(k.Bearer,OrganizationPortalRole.Manager));
        var relabeled="o1.k."+m.Bearer![5..];
        Assert.Null(await svc.AuthenticateForPortalAsync(relabeled,OrganizationPortalRole.Marketer));
        Assert.False(await svc.RevokeForPortalAsync(m.Bearer,OrganizationPortalRole.Marketer));
        Assert.False(await svc.RevokeForPortalAsync(relabeled,OrganizationPortalRole.Marketer));
        Assert.False(await svc.RevokeForPortalAsync(legacy.Bearer,OrganizationPortalRole.Manager));
        Assert.False(await svc.RevokeAsync(k.Bearer));
        Assert.NotNull(await svc.AuthenticateForPortalAsync(m.Bearer,OrganizationPortalRole.Manager));
        Assert.NotNull(await svc.AuthenticateForPortalAsync(k.Bearer,OrganizationPortalRole.Marketer));
        var rows=Assert.IsAssignableFrom<IReadOnlyList<OrganizationSessionSummary>>(await svc.ListActiveForPortalAsync(m.Bearer,OrganizationPortalRole.Manager));
        Assert.Equal(3,rows.Count);Assert.Single(rows,r=>r.IsCurrent);Assert.True(rows[0].IsCurrent);
        Assert.Equal(time2,await svc.LastSuccessfulLoginForPortalAsync(m.Bearer,OrganizationPortalRole.Manager));
        Assert.Null(await svc.ListActiveForPortalAsync(m.Bearer,OrganizationPortalRole.Marketer));
        Assert.Null(await svc.LastSuccessfulLoginForPortalAsync(m.Bearer,OrganizationPortalRole.Marketer));
        Assert.Null(await svc.RevokeOthersForPortalAsync(m.Bearer,OrganizationPortalRole.Marketer));
        Assert.Equal(new[]{OrganizationPortalRole.Marketer},await svc.ListPortalRolesAsync(m.Bearer,OrganizationPortalRole.Manager));
        Assert.Equal(2,await svc.RevokeOthersForPortalAsync(m.Bearer,OrganizationPortalRole.Manager));
        Assert.Equal(0,await svc.RevokeOthersForPortalAsync(m.Bearer,OrganizationPortalRole.Manager));
        Assert.Null(await svc.AuthenticateAsync(legacy.Bearer));Assert.Null(await svc.AuthenticateForPortalAsync(k.Bearer,OrganizationPortalRole.Marketer));
        Assert.Null(await svc.ListActiveForPortalAsync(k.Bearer,OrganizationPortalRole.Marketer));
        Assert.NotNull(await svc.AuthenticateForPortalAsync(m.Bearer,OrganizationPortalRole.Manager));
        Assert.Equal(other.Id,(await svc.AuthenticateForPortalAsync(o.Bearer,OrganizationPortalRole.Manager))?.UserId);
        Assert.Single((await svc.ListActiveForPortalAsync(m.Bearer,OrganizationPortalRole.Manager))!);
        // Old raw backup digest remains separate; typed backup rejected, real synthetic raw code accepted once and revokes sessions account-wide.
        var backup=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));var backupHash=Convert.ToHexString(SHA256.HashData(Convert.FromHexString(backup)));
        seed.Add(new IdentityUserToken<Guid>{UserId=multi.Id,LoginProvider="KAFE2.Organization",Name="PasswordRecovery.v1",Value=backupHash});await seed.SaveChangesAsync();
        await using var recovery=Phase02SqlFixture.Context();var recover=Sessions(recovery,time3);
        Assert.False(await recover.RecoverPortalPasswordAsync(multi.NormalizedUserName!,m.Bearer!,Code(time3),"Synthetic-new-password-only",OrganizationPortalRole.Manager));
        Assert.True(await recover.RecoverPortalPasswordAsync(multi.NormalizedUserName!,backup,Code(time3),"Synthetic-new-password-only",OrganizationPortalRole.Manager));
        Assert.Null(await svc.AuthenticateForPortalAsync(m.Bearer,OrganizationPortalRole.Manager));
        Assert.NotNull(await svc.AuthenticateForPortalAsync(o.Bearer,OrganizationPortalRole.Manager));
        // Other user's valid session expiry remains intact, then exact same-role possessed signout can revoke after expiry.
        await using var expired=Phase02SqlFixture.Context();var later=Sessions(expired,time3.AddHours(9));
        Assert.Null(await later.AuthenticateForPortalAsync(o.Bearer,OrganizationPortalRole.Manager));
        Assert.True(await later.RevokeForPortalAsync(o.Bearer,OrganizationPortalRole.Manager));
        Assert.False(await later.RevokeForPortalAsync(o.Bearer,OrganizationPortalRole.Manager));
    }
}
