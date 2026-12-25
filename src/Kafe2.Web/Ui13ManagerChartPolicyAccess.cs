using System.Data;
using System.Data.Common;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Separate capability probe, not a chart policy reader or writer.</summary>
internal static class Ui13ManagerChartPolicyAccess
{
    internal const string Permission = "Reports.ChartPolicy.Configure";
    private const string Exact = "Latin1_General_100_BIN2";

    internal static IQueryable<Guid> GlobalGrants(KafeDbContext db,Guid actor) =>
        from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
        join p in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals p.RoleId
        where a.UserId==actor && actor!=Guid.Empty && a.CityId==null && a.BranchId==null &&
            EF.Functions.Collate(p.PermissionKey,Exact)==Permission &&
            EF.Functions.DataLength(p.PermissionKey)==Permission.Length*2
        select a.Id;

    internal static bool ValidToken(string? token)=>OrganizationSessions.IsPortalBearer(token, OrganizationPortalRole.Manager);
    internal static bool Fresh(OrganizationSessionPrincipal? actor,TimeProvider clock)=>
        actor is not null && actor.UserId!=Guid.Empty && actor.ExpiresUtc>clock.GetUtcNow();

    // Called only inside the same read-only serializable DB lease as the grant
    // queries. Never use a caller-supplied actor or infer permission from a layout.
    internal static async Task<(OrganizationSessionPrincipal? Actor,IResult? Denied)> ProbeAsync(string? token,
        TimeProvider clock,Func<string,CancellationToken,Task<OrganizationSessionPrincipal?>> authenticate,
        Func<Guid,CancellationToken,Task<bool>> hasGrant,CancellationToken ct)
    {
        if(!ValidToken(token))return (null,Results.Unauthorized());
        var actor=await authenticate(token!,ct);
        if(!Fresh(actor,clock))return (null,Results.Unauthorized());
        var allowed=await hasGrant(actor!.UserId,ct);
        if(!Fresh(actor,clock))return (null,Results.Unauthorized());
        if(!allowed)return (null,Results.StatusCode(403));
        var latest=await authenticate(token!,ct);
        var denied=await Ui13ManagerReports.ReportFence(actor,latest,user=>hasGrant(user,ct),clock);
        return denied is null?(actor,null):(null,denied);
    }

    private static bool CanBegin(KafeDbContext db)=>
        db.Database.IsSqlServer() && System.Transactions.Transaction.Current is null &&
        db.Database.CurrentTransaction is null && !db.Database.CreateExecutionStrategy().RetriesOnFailure &&
        db.Database.GetDbConnection().State==ConnectionState.Closed && !db.ChangeTracker.Entries().Any();

    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        manager.MapGet("/reports/chart-policy/access", async Task<IResult>
            (HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock,CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl="private, no-store";
            if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
            var origin=http.Request.Headers.Origin;
            if(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))
                return Results.StatusCode(403);
            var token=http.Request.Cookies[cookie];
            if(!ValidToken(token))return Results.Unauthorized();
            if(http.Request.Query.Count!=0)return Results.BadRequest();

            try
            {
                if(!CanBegin(db))return PortalAvailability.Unavailable();
                await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                var (actor,denied)=await ProbeAsync(token,clock,
                    (bearer,stop)=>sessions.AuthenticateForPortalAsync(bearer,OrganizationPortalRole.Manager,stop),
                    (user,stop)=>GlobalGrants(db,user).AnyAsync(stop),ct);
                if(denied is not null)return denied;
                if(!Fresh(actor,clock))return Results.Unauthorized();
                await tx.RollbackAsync(ct); // capability probe is read only
                return Fresh(actor,clock)?Results.NoContent():Results.Unauthorized();
            }
            catch(DbException){return PortalAvailability.Unavailable();}
            catch(InvalidOperationException){return PortalAvailability.Unavailable();}
        });
    }
}
