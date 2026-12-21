using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class Ui13ManagerQueueScopeTests
{
    [LocalDbFact]
    public async Task ApplyManagerScopeBeforeCapAndKeepDecisionsWithinGrant()
    {
        await using var seed = Phase02SqlFixture.Context();
        var fixture = await Phase02SqlFixture.AddOrderAsync(seed);
        var first = (await seed.Branches.FindAsync(fixture.Branch))!;
        first.Name = "ZZ authorized A";
        var secondCity = new City { Id = Guid.NewGuid(), Name = "Synthetic other city" };
        var second = new Branch { Id = Guid.NewGuid(), BusinessId = first.BusinessId, CityId = first.CityId, Name = "ZZ authorized B" };
        var remote = new Branch { Id = Guid.NewGuid(), BusinessId = first.BusinessId, CityId = secondCity.Id, Name = "ZZ other city" };
        var a = new KafeUser { Id = Guid.NewGuid() };
        var b = new KafeUser { Id = Guid.NewGuid() };
        var adm = new IdentityRole<Guid> { Id = Guid.NewGuid() };
        var offers = new IdentityRole<Guid> { Id = Guid.NewGuid() };
        const string admission = "Branch.Admission";
        const string offerReview = "Offers.Review";
        foreach (var key in new[] { admission, offerReview })
            if (!await seed.Set<Permission>().AnyAsync(x => x.Key == key))
                seed.Add(new Permission { Key = key });
        seed.AddRange(secondCity,second,remote,a,b,adm,offers,
            new RolePermission { RoleId=adm.Id,PermissionKey=admission },
            new RolePermission { RoleId=offers.Id,PermissionKey=offerReview },
            new ScopedRoleAssignment { Id=Guid.NewGuid(),UserId=a.Id,RoleId=adm.Id,BranchId=first.Id },
            new ScopedRoleAssignment { Id=Guid.NewGuid(),UserId=b.Id,RoleId=offers.Id,BranchId=second.Id },
            new ScopedRoleAssignment { Id=Guid.NewGuid(),UserId=b.Id,RoleId=adm.Id,CityId=secondCity.Id });
        for(var i=0;i<43;i++)
            seed.Add(new Branch { Id=Guid.NewGuid(), BusinessId=first.BusinessId, CityId=first.CityId, Name=$"A{i:00} unauthorized" });
        await seed.SaveChangesAsync();

        await using var check = Phase02SqlFixture.Context();
        var reader = new BranchAccessReader(check);
        async Task<Guid[]> Queue(Guid actor, Guid city)
        {
            var allowed = reader.ScopedBranchIds(actor, admission, offerReview, "Branch.MapApprove");
            return await check.Branches.Where(x=>x.CityId==city && allowed.Contains(x.Id))
                .OrderBy(x=>x.Name).Select(x=>x.Id).Take(40).ToArrayAsync();
        }
        Assert.Equal(new[]{first.Id},await Queue(a.Id,first.CityId));
        Assert.Equal(new[]{second.Id},await Queue(b.Id,first.CityId));
        Assert.Empty(await Queue(a.Id,secondCity.Id));
        Assert.Equal(new[]{remote.Id},await Queue(b.Id,secondCity.Id));
        Assert.Empty(await Queue(fixture.Customer,first.CityId));
        Assert.False(await reader.HasScopedPermissionAsync(a.Id,first.Id,offerReview));
        Assert.False(await reader.HasScopedPermissionAsync(b.Id,second.Id,admission));
        async Task<BranchDecisionOutcome> Decision(Guid actor, Guid target)
        {
            await using var db=Phase02SqlFixture.Context();
            return await new BranchAdmission(db,new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon))
               .DecideAsync(actor,target,BranchDecisionKind.RequestCorrections);
        }
        Assert.Equal(BranchDecisionOutcome.Forbidden,await Decision(a.Id,second.Id));
        Assert.Equal(BranchDecisionOutcome.Forbidden,await Decision(b.Id,second.Id));
        Assert.Equal(BranchDecisionOutcome.Changed,await Decision(a.Id,first.Id));
        Assert.Equal(BranchDecisionOutcome.Unchanged,await Decision(a.Id,first.Id));
        Assert.Equal(1,await check.Set<AuditRecord>().CountAsync(i=>i.TargetId==first.Id));
        Assert.Equal(0,await check.Set<AuditRecord>().CountAsync(i=>i.TargetId==second.Id));
    }
}
