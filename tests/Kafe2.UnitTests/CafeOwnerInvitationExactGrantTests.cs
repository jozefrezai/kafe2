using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kafe2.UnitTests;
public sealed class CafeOwnerInvitationExactGrantTests
{
    [ContainerSqlFact]
    public async Task NormalInvitationRequiresExactCityOrGlobalRecruitmentGrant()
    {
        Assert.Null(Environment.GetEnvironmentVariable("KAFE2_WEB_SANDBOX"));
        Assert.Null(Environment.GetEnvironmentVariable("KAFE2_UI13_SHARED_JOURNEY"));
        const string exact="Branch.RegisterMarketer";
        const string secret="fixture synthetic invite password";
        await using var localSqlFixture=await LocalContainerSqlFixture.CreateAsync();
        var services=new ServiceCollection();
        services.AddScoped<KafeDbContext>(_=>localSqlFixture.Context());
        CafeOwnerEnrollmentStore.RegisterInvitations(services);
        await using var provider=services.BuildServiceProvider();
        await using var scope=provider.CreateAsyncScope();
        var db=scope.ServiceProvider.GetRequiredService<KafeDbContext>();
        var store=scope.ServiceProvider.GetRequiredService<CafeOwnerEnrollmentStore>();
        Assert.Equal(1,await db.Database.SqlQueryRaw<int>("SELECT CASE WHEN CONVERT(nvarchar(128),DATABASEPROPERTYEX(DB_NAME(),'Collation'))=N'SQL_Latin1_General_CP1_CI_AS' AND N'A'=N'a' AND N'A'=N'A ' THEN 1 ELSE 0 END AS [Value]").SingleAsync());
        var city=Guid.NewGuid();var elsewhere=Guid.NewGuid();
        db.AddRange(new City{Id=city,Name="Synthetic exact grant city "+city.ToString("N")},new City{Id=elsewhere,Name="Synthetic other city "+elsewhere.ToString("N")});
        if(!await db.Set<Permission>().AnyAsync(p=>p.Key==exact))db.Add(new Permission{Key=exact});
        await db.SaveChangesAsync();
        Assert.Equal(exact,await db.Set<Permission>().AsNoTracking().Where(p=>p.Key==exact).Select(p=>p.Key).SingleAsync());
        var cases=new[]{(Key:exact,Scope:"city",Allowed:true),(Key:exact,Scope:"global",Allowed:true),
            (Key:exact.ToLowerInvariant(),Scope:"city",Allowed:false),(Key:exact.ToUpperInvariant(),Scope:"city",Allowed:false),
            (Key:exact+" ",Scope:"city",Allowed:false),(Key:exact+"  ",Scope:"global",Allowed:false),
            (Key:exact,Scope:"other-city",Allowed:false),(Key:exact,Scope:"branch",Allowed:false),(Key:exact,Scope:"none",Allowed:false)};
        foreach(var c in cases)
        {
            var actor=Guid.NewGuid();var owner=Guid.NewGuid();var role=Guid.NewGuid();var business=Guid.NewGuid();var branch=Guid.NewGuid();
            var login="kaf"+Guid.NewGuid().ToString("N");
            db.AddRange(new KafeUser{Id=actor},new KafeUser{Id=owner},new IdentityRole<Guid>{Id=role,Name="Synthetic "+role.ToString("N")},
                new Business{Id=business,Type=VenueType.Cafe,OwnerId=owner,RecruitedById=actor,PublicName="Synthetic Cafe"},
                new Branch{Id=branch,CityId=city,BusinessId=business,Name="Synthetic Cafe",Address="Synthetic address"},
                new RolePermission{RoleId=role,PermissionKey=c.Key});
            if(c.Scope!="none")db.Add(new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=actor,RoleId=role,
                CityId=c.Scope=="city"?city:c.Scope=="other-city"?elsewhere:(Guid?)null,
                BranchId=c.Scope=="branch"?branch:(Guid?)null});
            await db.SaveChangesAsync();
            Assert.Equal(c.Key,await db.Set<RolePermission>().AsNoTracking().Where(p=>p.RoleId==role).Select(p=>p.PermissionKey).SingleAsync());
            Assert.Equal(CafeEnrollmentResult.Forbidden,await store.IssueAsync(owner,branch,login,secret));
            var result=await store.IssueAsync(actor,branch,login,secret);
            Assert.Equal(c.Allowed?CafeEnrollmentResult.Saved:CafeEnrollmentResult.Forbidden,result);
            var count=await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM dbo.CafeOwnerEnrollmentDrafts WHERE BranchId={branch}").SingleAsync();
            Assert.Equal(c.Allowed?1:0,count);
            if(!c.Allowed){Assert.Null(await store.SignInAsync(login,secret));continue;}
            Assert.Equal(CafeEnrollmentResult.Conflict,await store.IssueAsync(actor,branch,login,secret));
            var session=Assert.IsType<CafeEnrollmentSession>(await store.SignInAsync(login,secret));
            Assert.Equal(branch,session.BranchId);
            Assert.True(await store.SaveAsync(session.Token,"Synthetic owner","09120000000","Synthetic draft"));
            Assert.Equal(branch,(await store.ReadAsync(session.Token))?.BranchId);
            Assert.Null(await store.ReadDemoOwnerAsync(session.Token));
            Assert.True(await store.LogoutAsync(session.Token));
            Assert.Null(await store.ReadAsync(session.Token));
            var pending=await db.Branches.AsNoTracking().SingleAsync(b=>b.Id==branch);
            Assert.Equal(ReviewState.Pending,pending.OwnerAcceptance);Assert.Equal(ReviewState.Pending,pending.BusinessReview);
            Assert.False(await db.Users.AsNoTracking().Where(u=>u.Id==owner).Select(u=>u.PhoneNumberConfirmed).SingleAsync());
            Assert.False(await db.Set<ScopedRoleAssignment>().AnyAsync(a=>a.UserId==owner));
        }
    }
}
