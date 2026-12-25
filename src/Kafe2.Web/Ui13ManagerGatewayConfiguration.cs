using System.Data;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Stored payment configuration metadata only. Never resolves a secret or contacts a provider.</summary>
internal static class Ui13ManagerGatewayConfiguration
{
    internal const string Permission = "Integrations.Configure";
    private const string Exact = "Latin1_General_100_BIN2";
    // Deliberately only nonsecret, display-safe metadata. No provider/record ID,
    // settings JSON, secret reference, credentials, priority or verification evidence.
    internal sealed record GatewayMetadata(string Scope,string? Area,bool Sandbox,int Revision,bool Enabled);

    internal static IQueryable<ScopedRoleAssignment> ExactGrants(KafeDbContext db,Guid actor) =>
        from scope in db.Set<ScopedRoleAssignment>().AsNoTracking()
        join permission in db.Set<RolePermission>().AsNoTracking() on scope.RoleId equals permission.RoleId
        where scope.UserId == actor && actor != Guid.Empty &&
            EF.Functions.Collate(permission.PermissionKey,Exact)==Permission &&
            EF.Functions.DataLength(permission.PermissionKey)==Permission.Length*2 &&
            (scope.BranchId==null || scope.CityId==null) &&
            (scope.BranchId==null || db.Branches.Any(b=>b.Id==scope.BranchId)) &&
            (scope.CityId==null || db.Cities.Any(c=>c.Id==scope.CityId))
        select scope;

    internal static IQueryable<GatewayMetadata> VisibleMetadata(KafeDbContext db,Guid actor,DateTimeOffset now)
    {
        var grants=ExactGrants(db,actor);
        var effective=db.Set<IntegrationRevision>().AsNoTracking()
            .Where(r=>r.Kind==IntegrationKind.Payment && r.EffectiveUtc<=now);
        // Only canonical environment names can be represented as "sandbox/live".
        // Keep latest-stream comparison on storage's existing equality/index semantics
        // over ALL effective rows: a newer alias must not resurrect stale metadata.
        var revisions=effective.Where(r=>
            (EF.Functions.Collate(r.EnvironmentName,Exact)=="Sandbox" && EF.Functions.DataLength(r.EnvironmentName)==14) ||
            (EF.Functions.Collate(r.EnvironmentName,Exact)=="Live" && EF.Functions.DataLength(r.EnvironmentName)==8));
        return (from r in revisions
            let branchCity=db.Branches.Where(b=>b.Id==r.BranchId).Select(b=>(Guid?)b.CityId).FirstOrDefault()
            where (r.BranchId==null || r.CityId==null) &&
                (r.BranchId==null || branchCity!=null) &&
                (r.CityId==null || db.Cities.Any(c=>c.Id==r.CityId)) &&
                grants.Any(g=>
                    (g.BranchId==null && g.CityId==null) ||
                    (r.BranchId!=null && g.BranchId==r.BranchId) ||
                    (g.BranchId==null && g.CityId!=null &&
                        ((r.BranchId==null && r.CityId==g.CityId) ||
                         (r.BranchId!=null && branchCity==g.CityId)))) &&
                !effective.Any(later=>later.ProviderKey==r.ProviderKey &&
                    later.EnvironmentName==r.EnvironmentName && later.CityId==r.CityId &&
                    later.BranchId==r.BranchId && later.Revision>r.Revision)
            orderby r.EffectiveUtc descending,r.Id
            select new GatewayMetadata(
                r.BranchId!=null ? "branch" : r.CityId!=null ? "city" : "global",
                r.BranchId!=null ? db.Branches.Where(b=>b.Id==r.BranchId).Select(b=>b.Name).FirstOrDefault()
                    : db.Cities.Where(c=>c.Id==r.CityId).Select(c=>c.Name).FirstOrDefault(),
                EF.Functions.Collate(r.EnvironmentName,Exact)=="Sandbox" && EF.Functions.DataLength(r.EnvironmentName)==14,
                r.Revision,r.Enabled)).Take(101);
    }

    internal static bool ValidToken(string? token)=>OrganizationSessions.IsPortalBearer(token, OrganizationPortalRole.Manager);
    internal static bool Fresh(OrganizationSessionPrincipal? actor,TimeProvider clock)=>
        actor is not null && actor.UserId!=Guid.Empty && actor.ExpiresUtc>clock.GetUtcNow();

    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        manager.MapGet("/gateway-configuration", async (HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            if (!http.Request.Cookies.TryGetValue(cookie, out var token) || !ValidToken(token)) return Results.Unauthorized();
            var q = http.Request.Query;
            var accessOnly = q.Count == 1 && q.TryGetValue("access", out var access) &&
                access.Count == 1 && access[0] == "";
            if (q.Count != 0 && !accessOnly) return Results.BadRequest();

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct) is not { } actor ||
                !Fresh(actor,clock)) return Results.Unauthorized();
            if (!await ExactGrants(db,actor.UserId).AnyAsync(ct))
                return Fresh(actor,clock)?Results.StatusCode(403):Results.Unauthorized();
            if(!Fresh(actor,clock))return Results.Unauthorized();
            GatewayMetadata[]? rows=null;
            if(!accessOnly)
                rows=await VisibleMetadata(db,actor.UserId,clock.GetUtcNow()).ToArrayAsync(ct);

            // Re-observe the same session and exact grant immediately before the
            // read-only response. Access-only probe follows the identical fence.
            var latest=await sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,ct);
            var denied=await Ui13ManagerReports.ReportFence(actor,latest,user=>ExactGrants(db,user).AnyAsync(ct),clock);
            if(denied is not null)return denied;
            if(!Fresh(actor,clock))return Results.Unauthorized();
            await tx.CommitAsync(ct);
            if(!Fresh(actor,clock))return Results.Unauthorized();
            return accessOnly ? Results.NoContent() : Results.Ok(new{entries=rows!.Take(100),truncated=rows!.Length>100});
        });
    }
}
