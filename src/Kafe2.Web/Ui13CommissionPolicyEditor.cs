using System.Data;
using System.Globalization;
using System.Text.Json;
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
    private sealed record Request([property:JsonRequired]Guid RequestId,[property:JsonRequired]int ExpectedRevision,[property:JsonRequired]BandInput[]? Bands,[property:JsonRequired]bool Confirm);

    private const int BodyLimit=16384;
    private static readonly JsonSerializerOptions StrictJson=new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties=false,PropertyNameCaseInsensitive=false,NumberHandling=JsonNumberHandling.Strict,MaxDepth=8
    };
    internal static bool CanonicalRial(string? text,out long value)
    {
        value=0;
        return text is {Length:>=1 and <=19}&&text.All(char.IsAsciiDigit)&&
            long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out value)&&
            value.ToString(CultureInfo.InvariantCulture)==text;
    }
    private static bool CanRead(KafeDbContext db)=>db.Database.IsSqlServer()&&
        System.Transactions.Transaction.Current is null&&db.Database.CurrentTransaction is null&&
        !db.Database.CreateExecutionStrategy().RetriesOnFailure&&db.Database.GetDbConnection().State==ConnectionState.Closed&&!db.ChangeTracker.Entries().Any();
    private static bool ValidToken(string? token,OrganizationPortalRole role)=>OrganizationSessions.IsPortalBearer(token, role);
    private static async Task<Request?> ReadRequest(HttpRequest request,CancellationToken ct)
    {
        if(!request.HasJsonContentType()||request.ContentLength is >BodyLimit)return null;
        var buffer=new byte[BodyLimit+1];var used=0;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            while(used<buffer.Length)
            {
                var n=await request.Body.ReadAsync(buffer.AsMemory(used),limit.Token);
                if(n==0)break;
                used+=n;
            }
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){return null;}
        if(used==0||used>BodyLimit)return null;
        try{return JsonSerializer.Deserialize<Request>(buffer.AsSpan(0,used),StrictJson);}
        catch(JsonException){return null;}
    }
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
        routes.MapGet("/branches",async(HttpContext http,OrganizationSessions sessions,KafeDbContext db,TimeProvider clock,CancellationToken ct)=>
        {
            string? search=null;
            var query=http.Request.Query;
            if(query.Count!=0){
                if(query.Count!=1||!query.TryGetValue("q",out var value)||value.Count!=1||
                    value[0] is not {Length:>0 and <=80} raw||raw.Any(char.IsControl)||string.IsNullOrWhiteSpace(raw))
                    return Results.BadRequest();
                search=raw.Trim();
            }
            if(!ValidToken(http.Request.Cookies[cookie],role))return Results.Unauthorized();
            if(!CommissionScheduleVersionWriter.SameContext(sessions,db))return Results.Unauthorized();
            if(!CanRead(db))return PortalAvailability.Unavailable();
            await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            var actor=await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie],role,ct);
            if(!CommissionScheduleVersionWriter.Fresh(actor,clock.GetUtcNow()))return Results.Unauthorized();
            var allowed=CommissionScheduleVersionWriter.Scope(db,actor!.UserId);
            var scoped=db.Branches.AsNoTracking().Where(b=>allowed.Contains(b.Id));
            var matches=search is null?scoped:scoped.Where(b=>b.Name.Contains(search));
            var branches=await matches.OrderBy(b=>b.Name).ThenBy(b=>b.Id)
                .Select(b=>new{b.Id,b.Name}).Take(101).ToArrayAsync(ct);
            var ids=branches.Select(b=>b.Id).ToArray();
            var current=await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie],role,ct);
            if(!CommissionScheduleVersionWriter.SameFresh(actor,current,clock.GetUtcNow()))return Results.Unauthorized();
            if((branches.Length==0&&(search is null||!await scoped.AnyAsync(ct)))||
                await allowed.CountAsync(id=>ids.Contains(id),ct)!=ids.Length)return Results.StatusCode(403);
            if(!CommissionScheduleVersionWriter.Fresh(actor,clock.GetUtcNow()))return Results.Unauthorized();
            await tx.RollbackAsync(ct);
            await tx.DisposeAsync();
            if(!CommissionScheduleVersionWriter.Fresh(actor,clock.GetUtcNow()))return Results.Unauthorized();
            return Results.Ok(new{branches=branches.Take(100),truncated=branches.Length>100});
        });
        routes.MapGet("/{branchId:guid}",async(Guid branchId,HttpContext http,OrganizationSessions sessions,KafeDbContext db,
            TimeProvider clock,CancellationToken ct)=>
        {
            if(branchId==Guid.Empty||http.Request.Query.Count!=0)return Results.BadRequest();
            if(!ValidToken(http.Request.Cookies[cookie],role))return Results.Unauthorized();
            if(!CommissionScheduleVersionWriter.SameContext(sessions,db))return Results.Unauthorized();
            if(!CanRead(db))return PortalAvailability.Unavailable();
            await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            var actor=await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie],role,ct);
            if(!CommissionScheduleVersionWriter.Fresh(actor,clock.GetUtcNow()))return Results.Unauthorized();
            var allowed=CommissionScheduleVersionWriter.Scope(db,actor!.UserId);
            if(!await db.Branches.AnyAsync(b=>b.Id==branchId&&allowed.Contains(b.Id),ct))return Results.NotFound();
            async Task<IResult> Finish(IResult result)
            {
                var current=await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie],role,ct);
                if(!CommissionScheduleVersionWriter.SameFresh(actor,current,clock.GetUtcNow()))return Results.Unauthorized();
                if(!await allowed.AnyAsync(id=>id==branchId,ct))return Results.NotFound();
                if(!CommissionScheduleVersionWriter.Fresh(actor,clock.GetUtcNow()))return Results.Unauthorized();
                await tx.RollbackAsync(ct);
                await tx.DisposeAsync();
                return CommissionScheduleVersionWriter.Fresh(actor,clock.GetUtcNow())?result:Results.Unauthorized();
            }
            var now=clock.GetUtcNow();var schedules=db.Set<CommissionSchedule>().AsNoTracking().Where(s=>s.BranchId==branchId);
            var latest=await schedules.Select(s=>(int?)s.Revision).MaxAsync(ct)??0;
            var active=await schedules.Where(s=>s.EffectiveFromUtc<=now&&(s.EffectiveUntilUtc==null||s.EffectiveUntilUtc>now))
                .Take(2).ToArrayAsync(ct);
            IResult Unavailable()=>Results.Ok(new{branchId,state="unavailable",editable=false,revision=latest,bands=Array.Empty<object>()});
            if(await schedules.AnyAsync(s=>s.EffectiveFromUtc>now,ct)||active.Length>1||(active.Length==0&&latest!=0)||
                (active.Length==1&&active[0].Revision!=latest))return await Finish(Unavailable());
            if(active.Length==0)return await Finish(Results.Ok(new{branchId,state="unconfigured",editable=true,revision=0,bands=Array.Empty<object>()}));
            var bands=await db.Set<CommissionTier>().AsNoTracking().Where(t=>t.ScheduleId==active[0].Id)
                .OrderBy(t=>t.MinimumRialInclusive).Select(t=>new MoneyBand(t.MinimumRialInclusive,t.MaximumRialInclusive,t.RateBasisPoints))
                .Take(65).ToArrayAsync(ct);
            if(bands.Length>64)return await Finish(Unavailable());
            try{_=CommissionBook.SelectFullOrderBand(bands,0);}catch(ArgumentException){return await Finish(Unavailable());}
            return await Finish(Results.Ok(new{branchId,state="configured",editable=true,revision=latest,bands=bands.Select(b=>new{
                fromRial=b.FromRial.ToString(CultureInfo.InvariantCulture),throughRial=b.ThroughRial?.ToString(CultureInfo.InvariantCulture),basisPoints=b.BasisPoints}).ToArray()}));
        });
        routes.MapPost("/{branchId:guid}",async(Guid branchId,HttpContext http,OrganizationSessions sessions,
            KafeDbContext db,TimeProvider clock,CancellationToken ct)=>
        {
            if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
            if(http.Request.Headers.Origin.Count!=1||!string.Equals(http.Request.Headers.Origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal))return Results.StatusCode(403);
            if(!ValidToken(http.Request.Cookies[cookie],role))return Results.Unauthorized();
            if(branchId==Guid.Empty||http.Request.Query.Count!=0)return Results.BadRequest();
            var input=await ReadRequest(http.Request,ct);
            if(input is null||!input.Confirm||input.Bands is not {Length:>=1 and <=64})return Results.BadRequest();
            var bands=new List<MoneyBand>();
            foreach(var band in input.Bands){
                if(band is null||!CanonicalRial(band.FromRial,out var from))
                    return Results.BadRequest();
                long? through=null;
                if(band.ThroughRial is string raw){if(!CanonicalRial(raw,out var upper))return Results.BadRequest();through=upper;}
                bands.Add(new(from,through,band.BasisPoints));
            }
            var result=await new CommissionScheduleVersionWriter(db,clock).WriteAsync(sessions,http.Request.Cookies[cookie],role,
                new(branchId,input.RequestId,input.ExpectedRevision,bands.ToArray()),ct);
            return result.Outcome switch{
                CommissionScheduleWriteOutcome.Created or CommissionScheduleWriteOutcome.Replayed when result.ScheduleId is Guid id&&result.Revision is int rev=>
                    Results.Ok(new{branchId,scheduleId=id,revision=rev,replay=result.Outcome==CommissionScheduleWriteOutcome.Replayed}),
                CommissionScheduleWriteOutcome.Unauthorized=>Results.Unauthorized(),
                CommissionScheduleWriteOutcome.Forbidden=>Results.StatusCode(403),
                CommissionScheduleWriteOutcome.Conflict=>Results.Conflict(),
                _=>Results.BadRequest()
            };
        });
    }
}
