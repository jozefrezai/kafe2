using Kafe2.Application.RestaurantWeb;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class QuietDraftProbe
{
    internal static async Task Run(KafeRestaurantWebDbContext v3,DbContextOptions<KafeDbContext> opts,Guid branch,
        Guid cafe,Guid owner,Guid foreignOwner,TimeProvider clock)
    {
        await using var core=new KafeDbContext(opts);
        var now=clock.GetUtcNow();
        var manager=Guid.NewGuid();var role=Guid.NewGuid();
        core.Add(new KafeUser {Id=manager,UserName="phase10-quiet-manager",TwoFactorEnabled=true});
        core.Add(new IdentityRole<Guid> {Id=role,Name="Synthetic Quiet Slot Review"});
        if(!await core.Set<Permission>().AnyAsync(x=>x.Key=="Offers.Review"))core.Add(new Permission {Key="Offers.Review"});
        core.Add(new RolePermission{RoleId=role,PermissionKey="Offers.Review"});
        core.Add(new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=manager,RoleId=role,BranchId=branch});
        await core.SaveChangesAsync();
        await core.Users.Where(x=>x.Id==owner||x.Id==foreignOwner).ExecuteUpdateAsync(b=>b.SetProperty(u=>u.TwoFactorEnabled,true));
        var target=new QuietSlotTarget(new DateOnly(2026,12,29),new(10,0),false);
        for(var i=1;i<=5;i++)
        {
            var day=target.LocalDate.AddDays(-7*i);
            await v3.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT v3.RestaurantQuietSlotObservations VALUES
                 ({branch},{day},{target.LocalStart},0,600,120,4,700000,2,1),
                 ({cafe},{day},{new TimeOnly(11,0)},0,600,120,4,700000,2,1);
                """);
        }

        var asOwner=new OrganizationSessionPrincipal(owner,now.AddHours(1));
        var asForeign=new OrganizationSessionPrincipal(foreignOwner,now.AddHours(1));
        var input=new QuietDraftRequest(Guid.NewGuid(),branch,new(11,0),1700,3);
        var limits=new OfferLimits(1000,2500);
        async Task<QuietDraftResult> Confirm(OrganizationSessionPrincipal? principal,QuietDraftRequest i,QuietSlotTarget t)
        {
            await using var command=new KafeDbContext(opts);
            return await new RestaurantQuietDraftWriter(command,clock).ConfirmDraftAsync(principal,i,t,limits);
        }
        Check((await Confirm(asForeign,input,target)).Status==QuietDraftStatus.Forbidden &&
            (await Confirm(asForeign,input with {BranchId=cafe},target)).Status==QuietDraftStatus.Forbidden &&
            (await Confirm(asOwner with {ExpiresUtc=now},input,target)).Status==QuietDraftStatus.Forbidden,
            "quiet-slot draft requires active authenticated owner of the actual restaurant");
        Check((await Confirm(asOwner,input with {BasisPoints=999},target)).Status==QuietDraftStatus.Invalid &&
            (await Confirm(asOwner,input with {EndsAtLocal=new(12,0)},target with {LocalStart=new(11,0)})).Status==QuietDraftStatus.NotRecommended,
            "missing branch history and discounts outside server range cannot create a draft");
        var concurrent=await Task.WhenAll(Confirm(asOwner,input,target),Confirm(asOwner,input,target));
        var id=concurrent.Single(x=>x.Status==QuietDraftStatus.Created).OfferId!.Value;
        Check(concurrent.Single(x=>x.Status==QuietDraftStatus.Replayed).OfferId==id &&
            (await Confirm(asOwner,input with {BasisPoints=1800},target)).Status==QuietDraftStatus.Incompatible,
            "two owner confirmations create one draft linked to the exact evidence and requested values");
        var saved=await core.Set<BranchOffer>().AsNoTracking().SingleAsync(x=>x.Id==id);
        Check(saved.OwnerApproval==ReviewState.Pending&&saved.ManagerApproval==ReviewState.Pending,
            "a quiet-slot recommendation cannot approve or publish itself");
        async Task<OfferWriteOutcome> ManagerApprove(Guid actor)
        {
            await using var command=new KafeDbContext(opts);
            return await new OfferWorkflow(command,clock).ManagerReviewAsync(actor,id,ManagerOfferCommand.Approve);
        }
        Check(await ManagerApprove(manager)==OfferWriteOutcome.OutOfOrder &&
            await ManagerApprove(foreignOwner)==OfferWriteOutcome.Forbidden,
            "manager cannot skip explicit owner review and another owner cannot publish");
        await using var ownerCommand=new KafeDbContext(opts);
        Check(await new OfferWorkflow(ownerCommand,clock).OwnerReviewAsync(owner,id,true)==OfferWriteOutcome.Updated &&
            await ManagerApprove(manager)==OfferWriteOutcome.Updated &&
            (await core.Set<BranchOffer>().AsNoTracking().SingleAsync(x=>x.Id==id)).ManagerApproval==ReviewState.Accepted,
            "publish still uses the original explicit owner and properly scoped manager approval flow");
    }

    private static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException(label);
        Console.WriteLine("PASS: "+label);
    }
}