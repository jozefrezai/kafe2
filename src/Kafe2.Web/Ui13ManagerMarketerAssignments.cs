using System.Data;
using System.Data.Common;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Shows existing branch-specific delegations without listing accounts or changing access.</summary>
internal static class Ui13ManagerMarketerAssignments
{
    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        Ui13ManagerMarketerDelegation.Map(manager, cookie);
        manager.MapGet("/marketer-assignments", async (HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider clock,CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            var origin=http.Request.Headers.Origin;
            if(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))return Results.StatusCode(403);
            if (!http.Request.Cookies.TryGetValue(cookie, out var token)||!OrganizationSessions.IsPortalBearer(token, OrganizationPortalRole.Manager)) return Results.Unauthorized();
            var q = http.Request.Query;
            var access = q.Count == 1 && q.TryGetValue("access", out var supplied) && supplied.Count == 1 && supplied[0] == "";
            var prefix = "";
            if (q.Count != 0 && !access)
            {
                if (q.Count != 1 || !q.TryGetValue("branch", out var names) || names.Count != 1 ||
                    names[0] is not { Length: <= 80 } raw || raw.Any(char.IsControl) ||
                    (prefix = raw.Trim()).Length == 0) return Results.BadRequest();
            }
            try
            {
                if(!Ui13ManagerMarketerGrantPolicy.CanBegin(db))return PortalAvailability.Unavailable();
                IResult result;
                DateTimeOffset expires;
                await using(var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct))
                {
                    if (await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct) is not { } actor||
                        !Ui13ManagerMarketerGrantPolicy.Fresh(actor,clock))return Results.Unauthorized();
                    var branches=Ui13ManagerMarketerGrantPolicy.CafeBranches(db,actor.UserId);
                    if (!await branches.AnyAsync(ct)) return Results.StatusCode(403);
                    if(access)result=Results.NoContent();
                    else
                    {
                        var matching=prefix.Length==0?branches:branches.Where(b=>b.Name.StartsWith(prefix));
                        var page=await matching.OrderBy(b=>b.Name).ThenBy(b=>b.Id).Select(b=>new{b.Id,b.Name}).Take(101).ToArrayAsync(ct);
                        var ids=page.Take(100).Select(b=>b.Id).ToArray();
                        var counts=await Ui13ManagerMarketerGrantPolicy.Counts(db,actor.UserId,ids).ToArrayAsync(ct);
                        var totals=counts.ToDictionary(x=>(x.BranchId,x.PermissionKey),x=>x.Count);
                        result=Results.Ok(new{branches=page.Take(100).Select(b=>new
                        {b.Id,b.Name,draft=totals.GetValueOrDefault((b.Id,Ui13ManagerMarketerGrantPolicy.Draft)),
                            commission=totals.GetValueOrDefault((b.Id,Ui13ManagerMarketerGrantPolicy.Commission))}).ToArray(),truncated=page.Length>100});
                    }
                    // Scope (including truncation sentinel) was applied inside the same SERIALIZABLE lease.
                    // No new authorization observation is claimed after transaction release.
                    if(!Ui13ManagerMarketerGrantPolicy.SameFresh(actor,await sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,ct),clock))
                        return Results.Unauthorized();
                    expires=actor.ExpiresUtc;
                    await tx.RollbackAsync(ct);
                }
                if(expires<=clock.GetUtcNow())return Results.Unauthorized();
                return result;
            }
            catch(DbException){return PortalAvailability.Unavailable();}
            catch(InvalidOperationException){return PortalAvailability.Unavailable();}
        });
    }
}
