using System.Security.Cryptography;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CommissionScheduleVersionLocalDbTests
{
    [LocalDbFact]
    public async Task ScopedManagerCanAppendScheduleButCannotRewriteFrozenOrderOrPriorBands()
    {
        if(!OperatingSystem.IsWindows())throw new InvalidOperationException("Requires disposable Windows LocalDB.");
        var name="Kafe2_Test_Phase01_"+Guid.NewGuid().ToString("N")[..12];
        var connection=$@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;Connect Timeout=10";
        KafeDbContext Context()=>new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options);
        await using var seed=Context();Assert.False(await seed.Database.CanConnectAsync());
        try{
            await seed.Database.MigrateAsync();
            var data=await Phase02SqlFixture.AddOrderAsync(seed);
            var prior=await seed.Set<CommissionSchedule>().SingleAsync(s=>s.BranchId==data.Branch);
            var actor=new KafeUser{Id=Guid.NewGuid(),TwoFactorEnabled=true,SecurityStamp="synthetic"};
            var role=new IdentityRole<Guid>{Id=Guid.NewGuid()};
            var other=Guid.NewGuid();
            seed.AddRange(actor,role,new Permission{Key="Branch.Admission"},new Permission{Key="Commission.Configure"},
                new RolePermission{RoleId=role.Id,PermissionKey="Branch.Admission"},
                new RolePermission{RoleId=role.Id,PermissionKey="Commission.Configure"},
                new ScopedRoleAssignment{Id=Guid.NewGuid(),RoleId=role.Id,UserId=actor.Id,BranchId=data.Branch});
            await seed.SaveChangesAsync();
            var now=Phase02SqlFixture.Noon.AddHours(1);var clock=new Phase02SqlFixture.FixedClock(now);
            var bearer=OrganizationPortalBearer.Issue(OrganizationPortalRole.Manager);
            Assert.True(OrganizationSessions.TryPortalBearerDigest(bearer,OrganizationPortalRole.Manager,out var digest));
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount) VALUES({actor.Id},{new byte[]{1}},-1,0);
                INSERT dbo.OrganizationSessions(Id,UserId,TokenHash,SecurityStamp,IssuedUtc,ExpiresUtc)
                VALUES({Guid.NewGuid()},{actor.Id},{digest},{actor.SecurityStamp},{now},{now.AddHours(1)});
                """);
            var req=new CommissionScheduleWriteRequest(data.Branch,Guid.NewGuid(),1,
                [new(0,4999999,1000),new(5000000,null,800)]);
            async Task<CommissionScheduleWriteResult> Apply(CommissionScheduleWriteRequest input){
                await using var db=Context();
                var sessions=new OrganizationSessions(db,clock,new EphemeralDataProtectionProvider(),new PasswordHasher<KafeUser>());
                return await new CommissionScheduleVersionWriter(db,clock).WriteAsync(sessions,bearer,OrganizationPortalRole.Manager,input);
            }
            Assert.Equal(CommissionScheduleWriteOutcome.Forbidden,(await Apply(req with{BranchId=other})).Outcome);
            Assert.Equal(CommissionScheduleWriteOutcome.Conflict,(await Apply(req with{ExpectedRevision=0})).Outcome);
            var created=await Apply(req);Assert.Equal(CommissionScheduleWriteOutcome.Created,created.Outcome);Assert.Equal(2,created.Revision);
            var replay=await Apply(req);Assert.Equal(CommissionScheduleWriteOutcome.Replayed,replay.Outcome);Assert.Equal(created.ScheduleId,replay.ScheduleId);
            Assert.Equal(CommissionScheduleWriteOutcome.Conflict,(await Apply(req with{Bands=[new(0,null,900)]})).Outcome);
            Assert.Equal(CommissionScheduleWriteOutcome.Conflict,(await Apply(req with{RequestId=Guid.NewGuid()})).Outcome);
            await using var check=Context();
            var old=await check.Set<CommissionSchedule>().AsNoTracking().SingleAsync(s=>s.Id==prior.Id);
            var current=await check.Set<CommissionSchedule>().AsNoTracking().SingleAsync(s=>s.Id==created.ScheduleId);
            Assert.Equal(now,old.EffectiveUntilUtc);Assert.Equal(now,current.EffectiveFromUtc);Assert.Null(current.EffectiveUntilUtc);
            var oldBand=await check.Set<CommissionTier>().AsNoTracking().SingleAsync(t=>t.ScheduleId==prior.Id);
            Assert.Equal(800,oldBand.RateBasisPoints);
            Assert.Equal(2,await check.Set<CommissionTier>().CountAsync(t=>t.ScheduleId==current.Id));
            var order=await check.Set<Purchase>().AsNoTracking().SingleAsync(p=>p.Id==data.Purchase);
            Assert.Equal(prior.Id,order.CommissionScheduleId);
        }finally{await seed.Database.EnsureDeletedAsync();}
    }
}
