using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CafeEnrollmentSqlFactAttribute:FactAttribute
{
    public CafeEnrollmentSqlFactAttribute()
    {
        if(Environment.GetEnvironmentVariable("KAFE2_CAFE_ENROLLMENT_DB") is null)Skip="Requires a fresh migrated sandbox clone.";
    }
}

public sealed class CafeOwnerEnrollmentStoreTests
{
    private sealed class Clock:TimeProvider
    {
        public DateTimeOffset Now {get;set;}=new(2026,12,16,9,0,0,TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow()=>Now;
    }

    private static KafeDbContext Db()
    {
        var name=Environment.GetEnvironmentVariable("KAFE2_CAFE_ENROLLMENT_DB");
        if(name is null||!System.Text.RegularExpressions.Regex.IsMatch(name,@"\AKafe2_Demo_[a-f0-9]{12}\z")||
            name!=Environment.GetEnvironmentVariable("KAFE2_WEB_SANDBOX"))
            throw new InvalidOperationException("Only a dedicated synthetic fixture is allowed.");
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",IntegratedSecurity=true,
            InitialCatalog=name,TrustServerCertificate=true};
        return new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(cs.ConnectionString).Options);
    }

    [CafeEnrollmentSqlFact]
    public async Task RecruitedBranchOwnerSignsInDirectlyAndCanOnlySaveOwnPrivateDraft()
    {
        const string temporary="fixture temporary pass";
        var login="kaf"+Guid.NewGuid().ToString("N");
        var clock=new Clock();
        Guid marketer=Guid.NewGuid(), other=Guid.NewGuid(), provisional=Guid.NewGuid();
        Guid branch=Guid.NewGuid(), otherBranch=Guid.NewGuid(), role=Guid.NewGuid();
        await using(var db=Db()){
            var city=Guid.NewGuid(); db.Add(new City{Id=city,Name="Synthetic enrollment city "+city.ToString("N")});
            db.AddRange(new KafeUser{Id=marketer},new KafeUser{Id=other},new KafeUser{Id=provisional},
                new IdentityRole<Guid>{Id=role,Name="Synthetic enrollment role "+role.ToString("N")});
            if(!await db.Set<Permission>().AnyAsync(p=>p.Key=="Branch.RegisterMarketer"))
                db.Add(new Permission{Key="Branch.RegisterMarketer"});
            db.AddRange(new RolePermission{RoleId=role,PermissionKey="Branch.RegisterMarketer"},
                new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=marketer,RoleId=role,CityId=city},
                new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=other,RoleId=role,CityId=city});
            var original=Guid.NewGuid();var unrelated=Guid.NewGuid();
            db.AddRange(new Business{Id=original,Type=VenueType.Cafe,OwnerId=provisional,RecruitedById=marketer,PublicName="Cafe One"},
                new Business{Id=unrelated,Type=VenueType.Cafe,OwnerId=provisional,RecruitedById=other,PublicName="Cafe Two"},
                new Branch{Id=branch,CityId=city,BusinessId=original,Name="Cafe One",Address="Synthetic address"},
                new Branch{Id=otherBranch,CityId=city,BusinessId=unrelated,Name="Cafe Two",Address="Synthetic address"});
            await db.SaveChangesAsync();
            var store=new CafeOwnerEnrollmentStore(db,clock);
            Assert.Equal(CafeEnrollmentResult.Forbidden,await store.IssueAsync(other,branch,login,temporary));
            Assert.Equal(CafeEnrollmentResult.Invalid,await store.IssueAsync(marketer,branch,login,"short"));
            Assert.Equal(CafeEnrollmentResult.Saved,await store.IssueAsync(marketer,branch,login,temporary));
            Assert.Equal(CafeEnrollmentResult.Conflict,await store.IssueAsync(other,otherBranch,login.ToUpperInvariant(),temporary));
            Assert.Equal(CafeEnrollmentResult.Conflict,await store.IssueAsync(marketer,branch,login+"x",temporary));
            for(var i=0;i<5;i++)Assert.Null(await store.SignInAsync(login,"wrong synthetic password"));
            Assert.Null(await store.SignInAsync(login,temporary));
        }
        clock.Now=clock.Now.AddMinutes(16);
        async Task<CafeEnrollmentSession?> Start(){
            await using var db=Db();
            return await new CafeOwnerEnrollmentStore(db,clock).SignInAsync(login,temporary);
        }
        var sessions=(await Task.WhenAll(Start(),Start())).Select(s=>Assert.IsType<CafeEnrollmentSession>(s)).ToArray();
        Assert.All(sessions,s=>Assert.DoesNotContain(s.Token,s.ToString()));
        await using var probe=Db();
        var service=new CafeOwnerEnrollmentStore(probe,clock);
        var live=new List<CafeEnrollmentSession>();
        foreach(var s in sessions)if((await service.ReadAsync(s.Token))?.BranchId==branch)live.Add(s);
        var active=Assert.Single(live);
        Assert.False(await service.SaveAsync(new string('f',64),"Owner","09120000000","Private draft"));
        Assert.True(await service.SaveAsync(active.Token,"Owner","۰۹۱۲۰۰۰۰۰۰۰","Private draft"));
        var actual=Assert.IsType<CafeEnrollmentProfile>(await service.ReadAsync(active.Token));
        Assert.Equal(branch,actual.BranchId);
        Assert.Equal("Owner",actual.OwnerName);
        Assert.Equal("09120000000",actual.ContactPhone);
        Assert.Equal("Private draft",actual.Description);
        Assert.Single(await probe.Branches.AsNoTracking().Where(b=>b.Id==branch&&b.OwnerAcceptance==ReviewState.Pending&&
            b.BusinessReview==ReviewState.Pending).ToArrayAsync());
        Assert.False(await probe.Users.AsNoTracking().Where(u=>u.Id==provisional).Select(u=>u.PhoneNumberConfirmed).SingleAsync());
        Assert.False(await probe.Set<ScopedRoleAssignment>().AnyAsync(a=>a.UserId==provisional));
        Assert.True(await service.LogoutAsync(active.Token));
        Assert.Null(await service.ReadAsync(active.Token));
        var again=Assert.IsType<CafeEnrollmentSession>(await service.SignInAsync(login,temporary));
        Assert.Equal(branch,again.BranchId);
        Assert.Equal(provisional,await probe.Businesses.AsNoTracking().Where(b=>b.RecruitedById==marketer).Select(b=>b.OwnerId).SingleAsync());
        Assert.False(await probe.Users.AsNoTracking().AnyAsync(u=>u.Id==branch));
        Assert.Null(await service.ReadDemoOwnerAsync(again.Token));
        clock.Now=clock.Now.AddHours(49);
        Assert.Null(await service.ReadAsync(again.Token));
        again=Assert.IsType<CafeEnrollmentSession>(await service.SignInAsync(login,temporary));
        clock.Now=clock.Now.AddMinutes(31);
        Assert.Null(await service.ReadAsync(again.Token));
        if(Environment.GetEnvironmentVariable("KAFE2_UI13_SHARED_JOURNEY")=="1")
        {
            var explicitDemo=new CafeOwnerEnrollmentStore(probe,clock,sharedJourney:true);
            var demoSession=Assert.IsType<CafeEnrollmentSession>(await explicitDemo.SignInAsync(login,temporary));
            var demoOwner=await explicitDemo.ReadDemoOwnerAsync(demoSession.Token);
            Assert.Equal(branch,demoOwner?.BranchId);
            Assert.Equal(branch,demoOwner?.UserId);
            Assert.Null(await service.ReadDemoOwnerAsync(demoSession.Token));
            Assert.Equal(provisional,await probe.Businesses.AsNoTracking().Where(b=>b.RecruitedById==other).Select(b=>b.OwnerId).SingleAsync());
        }
    }
}
