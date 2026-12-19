using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kafe2.Application.RestaurantWeb;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Kafe2.Web.Api;

public static class RestaurantOwnerSuggestionHttp
{
    public const string Path = "/plan-editor/quiet-suggestion";
    private const int BodyLimit = 1024;
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 2,
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false
    };
    private sealed record DraftInput([property:JsonRequired] Guid TargetKey,[property:JsonRequired] TimeOnly EndsAtLocal,
        [property:JsonRequired] int BasisPoints,[property:JsonRequired] int Quota);
    private sealed record RejectInput([property:JsonRequired] Guid TargetKey);
    private sealed record DraftRow(Guid OfferId,TimeOnly LocalEnd,int BasisPoints,int Quota,int OwnerApproval,
        int ManagerApproval,DateTimeOffset? StoppedUtc);

    public static void MapLocalRestaurantOwnerSuggestion(this IEndpointRouteBuilder endpoints, Guid branch,
        Func<QuietSlotTarget?> selectedTarget,OfferLimits limits)
    {
        if (branch == Guid.Empty || limits.MinimumBasisPoints < 1 ||
            limits.MaximumBasisPoints < limits.MinimumBasisPoints || limits.MaximumBasisPoints >= 10000)
            throw new ArgumentException("Expected a server-selected restaurant and policy.");
        ArgumentNullException.ThrowIfNull(selectedTarget);
        endpoints.MapGet(Path, async (HttpContext http, KafeDbContext core, OrganizationSessions sessions,
            TimeProvider clock, IHostEnvironment host, CancellationToken ct) =>
        {
            if (!IsAvailable(http,host) || selectedTarget() is not { } target) return Results.NotFound();
            var actor=await Authenticate(http,sessions,ct);
            if (actor is null) return Results.Unauthorized();
            var view=await new RestaurantOwnerSuggestionReader(core,clock).ReadAsync(actor,branch,target,ct);
            if (view is null) return Results.NotFound();
            var key=TargetKey(branch,actor.UserId,target);
            var prior=await FindDraft(core,branch,actor.UserId,key,target,ct);
            var decision=view.Advice.Decision switch
            {
                QuietSlotDecision.Candidate => "candidate",
                QuietSlotDecision.InsufficientHistory => "insufficient_history",
                QuietSlotDecision.LikelyBusy => "likely_busy",
                _ => "no_demand"
            };
            return Results.Json(new
            {
                view.LocalDate, view.LocalStart, decision, view.Advice.SampleCount,
                view.Advice.OccupancyRate, view.Advice.MedianDemand,
                targetKey=key, limits.MinimumBasisPoints, limits.MaximumBasisPoints,
                draft=prior is null ? null : new
                {
                    prior.LocalEnd,prior.BasisPoints,prior.Quota,
                    status=prior.OwnerApproval==(int)ReviewState.Rejected?"rejected":
                        prior.StoppedUtc is null && prior.OwnerApproval==(int)ReviewState.Pending &&
                        prior.ManagerApproval==(int)ReviewState.Pending?"pending":"reviewed"
                }
            });
        });

        endpoints.MapPost(Path+"/draft", async (HttpContext http,KafeDbContext core,OrganizationSessions sessions,
            TimeProvider clock,IHostEnvironment host,CancellationToken ct) =>
        {
            if (!IsAvailable(http,host) || selectedTarget() is not { } target) return Results.NotFound();
            if (!SameOrigin(http)) return Results.StatusCode(403);
            var actor=await Authenticate(http,sessions,ct);
            if (actor is null) return Results.Unauthorized();
            if (await new RestaurantOwnerSuggestionReader(core,clock).ReadAsync(actor,branch,target,ct) is null)
                return Results.NotFound();
            var (input,error)=await ReadBody<DraftInput>(http,ct);
            if (error is not null) return error;
            var key=TargetKey(branch,actor.UserId,target);
            if (input!.TargetKey!=key) return Results.Conflict();
            var result=await new RestaurantQuietDraftWriter(core,clock).ConfirmDraftAsync(actor,
                new QuietDraftRequest(key,branch,input.EndsAtLocal,input.BasisPoints,input.Quota),target,limits,ct);
            return result.Status switch
            {
                QuietDraftStatus.Created => Results.StatusCode(201),
                QuietDraftStatus.Replayed => Results.NoContent(),
                QuietDraftStatus.Invalid => Results.UnprocessableEntity(),
                QuietDraftStatus.Forbidden => Results.NotFound(),
                _ => Results.Conflict()
            };
        });

        endpoints.MapPost(Path+"/reject", async (HttpContext http,KafeDbContext core,OrganizationSessions sessions,
            TimeProvider clock,IHostEnvironment host,CancellationToken ct) =>
        {
            if (!IsAvailable(http,host) || selectedTarget() is not { } target) return Results.NotFound();
            if (!SameOrigin(http)) return Results.StatusCode(403);
            var actor=await Authenticate(http,sessions,ct);
            if (actor is null) return Results.Unauthorized();
            if (await new RestaurantOwnerSuggestionReader(core,clock).ReadAsync(actor,branch,target,ct) is null)
                return Results.NotFound();
            var (input,error)=await ReadBody<RejectInput>(http,ct);
            if (error is not null) return error;
            var key=TargetKey(branch,actor.UserId,target);
            if (input!.TargetKey!=key) return Results.Conflict();
            var saved=await FindDraft(core,branch,actor.UserId,key,target,ct);
            if (saved is null) return Results.NotFound();
            var result=await new OfferWorkflow(core,clock).OwnerReviewAsync(actor.UserId,saved.OfferId,false,ct);
            return result switch
            {
                OfferWriteOutcome.Updated or OfferWriteOutcome.Unchanged => Results.NoContent(),
                OfferWriteOutcome.Missing or OfferWriteOutcome.Forbidden => Results.NotFound(),
                _ => Results.Conflict()
            };
        });
    }

    private static bool IsAvailable(HttpContext http,IHostEnvironment host)
    {
        http.Response.Headers.CacheControl="no-store";
        http.Response.Headers.XContentTypeOptions="nosniff";
        return host.IsEnvironment("Phase11PlanProof") && RestaurantPlanDraftHttp.IsPrivateRequest(http) &&
            http.Request.Query.Count==0;
    }

    private static bool SameOrigin(HttpContext http) => http.Request.Headers.Origin.Count==1 &&
        string.Equals(http.Request.Headers.Origin[0],"https://"+http.Request.Host.Value,StringComparison.Ordinal);

    private static Task<OrganizationSessionPrincipal?> Authenticate(HttpContext http,OrganizationSessions sessions,
        CancellationToken ct) => sessions.AuthenticateAsync(http.Request.Cookies[RestaurantPlanDraftHttp.CookieName],ct);

    private static Guid TargetKey(Guid branch,Guid actor,QuietSlotTarget target) => new(SHA256.HashData(
        Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"quiet-slot/v1/{branch:D}/{actor:D}/{target.LocalDate:yyyy-MM-dd}/{target.LocalStart.Ticks}/{target.IsHoliday}")))[..16]);

    private static Task<DraftRow?> FindDraft(KafeDbContext core,Guid branch,Guid actor,Guid key,QuietSlotTarget target,
        CancellationToken ct) => core.Database.SqlQuery<DraftRow>($"""
            SELECT link.OfferId,link.LocalEnd,link.BasisPoints,link.Quota,
                CONVERT(int,o.OwnerApproval) OwnerApproval,CONVERT(int,o.ManagerApproval) ManagerApproval,o.StoppedUtc
            FROM v3.RestaurantQuietDraftLinks link JOIN dbo.BranchOffers o ON o.Id=link.OfferId AND o.BranchId=link.BranchId
            JOIN dbo.Branches b ON b.Id=link.BranchId JOIN dbo.Businesses z ON z.Id=b.BusinessId
            WHERE link.BranchId={branch} AND link.ActorId={actor} AND link.RequestId={key}
              AND link.LocalDate={target.LocalDate} AND link.LocalStart={target.LocalStart} AND z.OwnerId={actor}
            """).SingleOrDefaultAsync(ct);

    private static async Task<(T? Value,IResult? Error)> ReadBody<T>(HttpContext http,CancellationToken ct) where T:class
    {
        if (!http.Request.HasJsonContentType()) return (null,Results.StatusCode(415));
        if (http.Request.ContentLength>BodyLimit) return (null,Results.StatusCode(413));
        var body=new byte[BodyLimit+1];
        var count=await http.Request.Body.ReadAtLeastAsync(body,body.Length,false,ct);
        if (count>BodyLimit) return (null,Results.StatusCode(413));
        try
        {
            var value=JsonSerializer.Deserialize<T>(body.AsSpan(0,count),Wire);
            return value is null?(null,Results.BadRequest()):(value,null);
        }
        catch (JsonException) { return (null,Results.BadRequest()); }
    }
}
