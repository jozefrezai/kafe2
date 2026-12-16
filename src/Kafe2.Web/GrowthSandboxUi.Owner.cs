using Kafe2.Application.Growth;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record OwnerGrowthInput(string Action,Guid BranchId,Guid? RequestId,int? Kind,int? Visits,long? Spend,
        int? IdleDays,long? GiftRial,int? GiftDays,DateTimeOffset? From,DateTimeOffset? Until,Guid? Festival,bool? Accepted,OwnerServiceInput? Service=null);
    internal static async Task<IResult> OwnerGrowth(KafeDbContext core,Guid user,string role,OwnerGrowthInput input,CancellationToken ct)
    {
        if(role!="Owner")return Results.StatusCode(403);
        if(input.BranchId==Guid.Empty||input.Action is not ("list" or "club" or "festival-request" or "festival-decision" or "service-list" or "service-create" or "service-revise" or "service-toggle"))
            return Results.BadRequest();
        if(!await new BranchAccessReader(core).CanOwnerReadAsync(user,input.BranchId,ct))return Results.NotFound();
        if(input.Action.StartsWith("service-",StringComparison.Ordinal))
            return await OwnerServices(core,user,input.BranchId,input.Action,input.Service,ct);
        var branch=await core.Branches.AsNoTracking().Where(b=>b.Id==input.BranchId).Select(b=>new {b.Id,b.CityId,b.Name}).SingleAsync(ct);
        await using var db=Open(core);
        var flags=await Flags(db,ct);
        var clubOn=flags.GetValueOrDefault(GrowthFeature.BranchClub);
        var festivalsOn=flags.GetValueOrDefault(GrowthFeature.Festivals);
        var now=TimeProvider.System.GetUtcNow();
        if(input.Action=="list")
        {
            var plans=clubOn?await db.Set<RewardProgram>().AsNoTracking()
                .Where(x=>x.BranchId==branch.Id&&x.Kind==RewardProgramKind.BranchClub).OrderBy(x=>x.Code)
                .Select(x=>new {x.Id,x.Code,x.Enabled}).Take(50).ToListAsync(ct):null;
            var festivals=festivalsOn?await (from f in db.Set<FestivalCampaign>().AsNoTracking()
                where f.CityId==branch.CityId&&f.Enabled&&f.StartsUtc<=now&&f.EndsUtc>now
                join m in db.Set<FestivalMembership>().AsNoTracking().Where(x=>x.BranchId==branch.Id)
                    on f.Id equals m.FestivalId into members
                from m in members.DefaultIfEmpty()
                orderby f.EndsUtc,f.Id
                select new {f.Id,f.Slug,f.EndsUtc,f.MinimumOrderRial,status=m==null?null:(FestivalJoinState?)m.Status})
                .Take(25).ToListAsync(ct):null;
            var ads=flags.GetValueOrDefault(GrowthFeature.Advertising)?await db.Set<AdvertisingFlight>().AsNoTracking()
                .Where(x=>x.BranchId==branch.Id).OrderByDescending(x=>x.StartsUtc)
                .Select(x=>new {x.StartsUtc,x.EndsUtc,x.BudgetRial,x.SpentRial,x.Enabled,sponsored=true})
                .Take(35).ToListAsync(ct):null;
            return Results.Ok(new {preview=true,branch,clubOn,festivalsOn,plans,festivals,ads});
        }
        if(input.Action=="club")
        {
            if(!clubOn)return Results.StatusCode(409);
            if(input.RequestId is not { } req||req==Guid.Empty||input.Kind is not (1 or 2 or 3)||
                input.From is not {} start||input.Until is not {} end||input.GiftRial is not >0 or >100000000||
                end-start>TimeSpan.FromDays(366))return Results.BadRequest();
            var write=await new SyntheticBranchClubPlanWriter(db,TimeProvider.System).CreateAsync(user,branch.Id,req,(BranchMilestoneKind)input.Kind.Value,
                input.Visits??0,input.Spend??0,input.IdleDays??0,input.GiftRial.Value,input.GiftDays??0,start.ToUniversalTime(),end.ToUniversalTime(),ct);
            return write.Outcome switch {
                SyntheticBranchClubPlanOutcome.Created or SyntheticBranchClubPlanOutcome.Replayed=>Results.Ok(new {preview=true,program=write.ProgramId,status=write.Outcome.ToString()}),
                SyntheticBranchClubPlanOutcome.Forbidden=>Results.NotFound(),
                SyntheticBranchClubPlanOutcome.Conflict=>Results.Conflict(),
                _=>Results.BadRequest()
            };
        }
        if(!festivalsOn)return Results.StatusCode(409);
        if(input.Festival is not { } fId||fId==Guid.Empty)return Results.BadRequest();
        var writer=new SyntheticFestivalMembershipWriter(db,TimeProvider.System);
        var r=input.Action=="festival-request"?await writer.RequestAsync(user,fId,branch.Id,ct):
            input.Accepted is { } yes?await writer.DecideAsync(user,fId,branch.Id,yes,ct):new(SyntheticFestivalOutcome.Ineligible);
        return r.Outcome switch {
            SyntheticFestivalOutcome.Requested or SyntheticFestivalOutcome.Approved or SyntheticFestivalOutcome.Rejected or SyntheticFestivalOutcome.Replayed =>
                Results.Ok(new {preview=true,status=r.Outcome.ToString()}),
            SyntheticFestivalOutcome.Forbidden or SyntheticFestivalOutcome.Missing=>Results.NotFound(),
            _=>Results.BadRequest()
        };
    }
}

