using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kafe2.Application.RestaurantWeb;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Kafe2.Web.Api;

/// <summary>Private browser adapter. Only mount in a guarded host; no caller supplies owner or role.</summary>
public static class RestaurantPlanDraftHttp
{
    public const string CookieName = "__Host-kafe2-plan";
    public const string DraftPath = "/plan-editor/draft";
    public const string PublicationPath = "/plan-editor/publication";
    private const int MaxBodyBytes = 32_768;
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };

    private sealed record DraftRequest(
        [property:JsonRequired] int ExpectedLatestRevision,
        [property:JsonRequired] PlanFloorInput[]? Floors,
        [property:JsonRequired] PlanPlacementInput[]? Placements);

    private sealed record PublicationRequest(
        [property:JsonRequired] string Action,
        [property:JsonRequired] int TargetRevision,
        [property:JsonRequired] int? ExpectedPublishedRevision);

    public static void MapPrivatePlanDraft(this IEndpointRouteBuilder endpoints, Guid branch, Guid hall)
    {
        if (branch == Guid.Empty || hall == Guid.Empty) throw new ArgumentException("Expected a server-selected hall and branch.");
        foreach (var route in new[]{DraftPath,PublicationPath}) endpoints.MapMethods(route, ["GET", "POST"], async (HttpContext http, OrganizationSessions sessions,
            KafeRestaurantWebDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            if (!IsPrivateRequest(http)) return Results.NotFound();
            var write = HttpMethods.IsPost(http.Request.Method);
            if (write && (http.Request.Headers.Origin.Count != 1 ||
                !string.Equals(http.Request.Headers.Origin[0], "https://" + http.Request.Host.Value, StringComparison.Ordinal)))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var actor = await sessions.AuthenticateAsync(http.Request.Cookies[CookieName], ct);
            if (actor is null) return Results.Unauthorized();
            var publication=route==PublicationPath;
            if (!write)
            {
                var reader=new RestaurantPlanSnapshotReader(db);
                RestaurantPlanSnapshotResult response;
                if (publication)
                {
                    if (http.Request.Query.Count!=1 || http.Request.Query["revision"].Count!=1 ||
                        !int.TryParse(http.Request.Query["revision"][0],out var revision) || revision<1)
                        return Results.BadRequest();
                    response=await reader.ReadVersionAsync(actor.UserId,branch,hall,revision,ct);
                }
                else response=await reader.ReadAsync(actor.UserId,branch,hall,ct);
                return response.Status switch
                {
                    RestaurantPlanSnapshotStatus.Found => Results.Json(response.Snapshot),
                    RestaurantPlanSnapshotStatus.CapacityExceeded => Results.UnprocessableEntity(),
                    _ => Results.NotFound()
                };
            }

            var request = http.Request;
            if (request.ContentType?.Split(';', 2)[0].Trim() != "application/json")
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            if (request.ContentLength > MaxBodyBytes)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            byte[] body = new byte[MaxBodyBytes + 1];
            var count = await request.Body.ReadAtLeastAsync(body, body.Length, false, ct);
            if (count > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (publication)
            {
                PublicationRequest? command;
                try { command=JsonSerializer.Deserialize<PublicationRequest>(body.AsSpan(0,count),Wire); }
                catch(JsonException) { return Results.BadRequest(); }
                if (command is not {Action:"publish" or "restore",TargetRevision:>0} || command.ExpectedPublishedRevision is <=0)
                    return Results.BadRequest();
                var resultChange=await new RestaurantPlanRevisionPublication(db,clock).ChangeAsync(actor.UserId,branch,hall,
                    command.TargetRevision,command.ExpectedPublishedRevision,command.Action=="restore",ct);
                return resultChange switch
                {
                    RestaurantPlanChange.Applied or RestaurantPlanChange.Unchanged => Results.Ok(new{publishedRevision=command.TargetRevision}),
                    RestaurantPlanChange.VersionConflict => Results.Conflict(),
                    RestaurantPlanChange.InvalidPlan => Results.UnprocessableEntity(),
                    _ => Results.NotFound()
                };
            }
            DraftRequest? draft;
            try { draft = JsonSerializer.Deserialize<DraftRequest>(body.AsSpan(0, count), Wire); }
            catch (JsonException) { return Results.BadRequest(); }
            if (draft is not { ExpectedLatestRevision: >= 0, Floors.Length: >= 1 and <= 12, Placements.Length: >= 1 and <= 200 })
                return Results.BadRequest();
            var result = await new RestaurantPlanDraftWriter(db, clock).SaveAsync(actor.UserId, branch, hall,
                draft.ExpectedLatestRevision, draft.Floors, draft.Placements, ct);
            return result.Status switch
            {
                RestaurantPlanDraftStatus.Saved => Results.Json(new { revision = result.Revision }),
                RestaurantPlanDraftStatus.StaleRevision => Results.Conflict(),
                RestaurantPlanDraftStatus.InvalidGeometry => Results.UnprocessableEntity(),
                _ => Results.NotFound()
            };
        });
    }

    public static bool IsPrivateRequest(HttpContext http) =>
        http.Connection.RemoteIpAddress is { } address && IPAddress.Loopback.Equals(address) &&
        http.Request.IsHttps && http.Request.Host.Host == "127.0.0.1" &&
        http.Request.Host.Port is { } port && port == http.Connection.LocalPort;
}

