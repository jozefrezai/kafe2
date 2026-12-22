using System.Data;
using System.Text.Json.Serialization;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Changes future system-wide offer policy only; never rewrites completed orders.</summary>
internal static class Ui13ManagerOfferFloor
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ChangeRequest(Guid? RequestId, int? ExpectedRevision, decimal? MinimumPercent);

    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        var floor = manager.MapGroup("/offer-floor");
        floor.MapGet("", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db,
            TimeProvider clock, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0) return Results.BadRequest();
            if (!http.Request.Cookies.TryGetValue(cookie, out var bearer)) return Results.Unauthorized();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (await sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Manager, ct) is not { } actor)
                return Results.Unauthorized();
            var allowed = await (from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
                join g in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals g.RoleId
                where a.UserId == actor.UserId && a.CityId == null && a.BranchId == null
                    && g.PermissionKey == GlobalOfferFloor.Permission
                select a.Id).AnyAsync(ct);
            if (!allowed) return Results.StatusCode(403);
            var current = await new GlobalOfferFloorStore(db, clock).ReadAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { revision = current.Revision, minimumPercent = current.MinimumBasisPoints / 100m });
        });
        floor.MapPost("", async (ChangeRequest input, HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0) return Results.BadRequest();
            if (!http.Request.Cookies.TryGetValue(cookie, out var bearer)) return Results.Unauthorized();
            if (input.RequestId is not Guid requestId || input.ExpectedRevision is not int revision ||
                input.MinimumPercent is not decimal minimum) return Results.BadRequest();
            var result = await new GlobalOfferFloorStore(db, clock).AppendForManagerAsync(sessions, bearer,
                requestId, revision, minimum, ct);
            return result.Status switch
            {
                FloorWrite.Unauthorized => Results.Unauthorized(),
                FloorWrite.Forbidden => Results.StatusCode(403),
                FloorWrite.Invalid => Results.BadRequest(),
                FloorWrite.Stale => Results.Conflict(new { status = "stale" }),
                FloorWrite.ChangedRequest => Results.Conflict(new { status = "changed-request" }),
                FloorWrite.Appended or FloorWrite.Unchanged or FloorWrite.Replayed when result.Value is { } value =>
                    Results.Ok(new { revision = value.Revision, minimumPercent = value.MinimumBasisPoints / 100m,
                        status = result.Status.ToString().ToLowerInvariant() }),
                _ => Results.StatusCode(500)
            };
        });
    }
}
