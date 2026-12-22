using System.Data;
using System.Globalization;
using System.Text.Json.Serialization;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

// Independent release gate: scoped versioned policy requires disposable SQL
// checkout/history and role acceptance before it can modify real settings.
internal static class Ui13CommissionPolicyEditor
{
    internal static bool Accepted => false;
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record BandInput([property:JsonRequired]string? FromRial,[property:JsonRequired]string? ThroughRial,[property:JsonRequired]int BasisPoints);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Request([property:JsonRequired]Guid RequestId,[property:JsonRequired]int ExpectedRevision,[property:JsonRequired]BandInput[]? Bands);

    internal static void Map(RouteGroupBuilder portal,string cookie,OrganizationPortalRole role)
    {
        if(role is not(OrganizationPortalRole.Manager or OrganizationPortalRole.Marketer))return;
        var routes=portal.MapGroup("/commission-policy");
        if(!Accepted)
        {
            routes.MapGet("/branches",()=>PortalAvailability.Unavailable());
            routes.MapGet("/{branchId:guid}",()=>PortalAvailability.Unavailable());
            routes.MapPost("/{branchId:guid}",()=>PortalAvailability.Unavailable());
            return;
        }
        routes.MapGet("/branches",async(HttpContext http,OrganizationSessions sessions,KafeDbContext db,CancellationToken ct)=>
        {
            if(http.Request.Query.Count!=0)return Results.BadRequest();
            await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            if(await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie],role,ct) is not {} actor)
                return Results.Unauthorized();
            var allowed=new BranchAccessReader(db).ScopedBranchIds(actor.UserId,CommissionScheduleVersionWriter.Permission);
            var branches=await db.Branches.AsNoTracking().Where(b=>allowed.Contains(b.Id)).OrderBy(b=>b.Name).ThenBy(b=>b.Id)
                .Select(b=>new{b.Id,b.Name}).Take(101).ToArrayAsync(ct);
            if(branches.Length==0)return Results.StatusCode(403);
            await tx.CommitAsync(ct);
            return Results.Ok(new{branches=branches.Take(100),truncated=branches.Length>100});
        });
        routes.MapGet("/{branchId:guid}",async(Guid branchId,HttpContext http,OrganizationSessions sessions,KafeDbContext db,
            TimeProvider clock,CancellationToken ct)=>
        {
            if(branchId==Guid.Empty||http.Request.Query.Count!=0)return Results.BadRequest();
            await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            if(await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie],role,ct) is not {} actor)
                return Results.Unauthorized();
            var allowed=new BranchAccessReader(db).ScopedBranchIds(actor.UserId,CommissionScheduleVersionWriter.Permission);
            if(!await db.Branches.AnyAsync(b=>b.Id==branchId&&allowed.Contains(b.Id),ct))return Results.NotFound();
            var now=clock.GetUtcNow();var schedules=db.Set<CommissionSchedule>().AsNoTracking().Where(s=>s.BranchId==branchId);
            var latest=await schedules.Select(s=>(int?)s.Revision).MaxAsync(ct)??0;
            var active=await schedules.Where(s=>s.EffectiveFromUtc<=now&&(s.EffectiveUntilUtc==null||s.EffectiveUntilUtc>now))
                .Take(2).ToArrayAsync(ct);
            IResult Unavailable()=>Results.Ok(new{state="unavailable",editable=false,revision=latest,bands=Array.Empty<object>()});
            if(await schedules.AnyAsync(s=>s.EffectiveFromUtc>now,ct)||active.Length>1||(active.Length==0&&latest!=0)||
                (active.Length==1&&active[0].Revision!=latest))return Unavailable();
            if(active.Length==0){await tx.CommitAsync(ct);return Results.Ok(new{state="unconfigured",editable=true,revision=0,bands=Array.Empty<object>()});}
            var bands=await db.Set<CommissionTier>().AsNoTracking().Where(t=>t.ScheduleId==active[0].Id)
                .OrderBy(t=>t.MinimumRialInclusive).Select(t=>new MoneyBand(t.MinimumRialInclusive,t.MaximumRialInclusive,t.RateBasisPoints))
                .Take(65).ToArrayAsync(ct);
            if(bands.Length>64)return Unavailable();
            try{_=CommissionBook.SelectFullOrderBand(bands,0);}catch(ArgumentException){return Unavailable();}
            await tx.CommitAsync(ct);
            return Results.Ok(new{state="configured",editable=true,revision=latest,bands=bands.Select(b=>new{
                fromRial=b.FromRial.ToString(CultureInfo.InvariantCulture),throughRial=b.ThroughRial?.ToString(CultureInfo.InvariantCulture),basisPoints=b.BasisPoints})});
        });
        routes.MapPost("/{branchId:guid}",async(Guid branchId,Request input,HttpContext http,OrganizationSessions sessions,
            KafeDbContext db,TimeProvider clock,CancellationToken ct)=>
        {
            if(http.Request.Query.Count!=0||input.Bands is not {Length:>=1 and <=64})return Results.BadRequest();
            var bands=new List<MoneyBand>();
            foreach(var band in input.Bands){
                if(band is null||!long.TryParse(band.FromRial,NumberStyles.None,CultureInfo.InvariantCulture,out var from))
                    return Results.BadRequest();
                long? through=null;
                if(band.ThroughRial is string raw){if(!long.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out var upper))return Results.BadRequest();through=upper;}
                bands.Add(new(from,through,band.BasisPoints));
            }
            var result=await new CommissionScheduleVersionWriter(db,clock).WriteAsync(sessions,http.Request.Cookies[cookie],role,
                new(branchId,input.RequestId,input.ExpectedRevision,bands.ToArray()),ct);
            return result.Outcome switch{
                CommissionScheduleWriteOutcome.Created or CommissionScheduleWriteOutcome.Replayed when result.ScheduleId is Guid id&&result.Revision is int rev=>
                    Results.Ok(new{scheduleId=id,revision=rev,replay=result.Outcome==CommissionScheduleWriteOutcome.Replayed}),
                CommissionScheduleWriteOutcome.Unauthorized=>Results.Unauthorized(),
                CommissionScheduleWriteOutcome.Forbidden=>Results.StatusCode(403),
                CommissionScheduleWriteOutcome.Conflict=>Results.Conflict(),
                _=>Results.BadRequest()
            };
        });
    }
}
