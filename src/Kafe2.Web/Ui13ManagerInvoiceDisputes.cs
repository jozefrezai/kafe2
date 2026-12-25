using System.Data.Common;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Scoped status of invoice disputes; does not change cases, invoices or finances.</summary>
internal static class Ui13ManagerInvoiceDisputes
{
    private const int PageSize = 100;
    private const string Exact = "Latin1_General_100_BIN2";
    internal sealed record Row(Guid BranchId,string BranchName,ReviewState State,DateTimeOffset OpenedUtc,DateTimeOffset? ResolvedUtc,bool IsCurrentDisputed);
    internal sealed record Filter(string? Status,string? Search,DateTimeOffset? StartUtc,DateTimeOffset? EndUtc);

    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        var routes = manager.MapGroup("/invoice-disputes");
        routes.MapGet("/access", (HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
            Ui13ManagerQueueReadSnapshot.RunAsync(http,http.Request.Cookies[cookie],db,clock,
                (complete,stop)=>HandleAsync(http,http.Request.Cookies[cookie],clock,true,
                    (token,inner)=>sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,inner),
                    (actor,branches,inner)=>CanReadAsync(db,actor,branches,inner),
                    (actor,filter,inner)=>Query(db,actor,filter).ToArrayAsync(inner),stop,complete),ct));
        routes.MapGet("", (HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
            Ui13ManagerQueueReadSnapshot.RunAsync(http,http.Request.Cookies[cookie],db,clock,
                (complete,stop)=>HandleAsync(http,http.Request.Cookies[cookie],clock,false,
                    (token,inner)=>sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,inner),
                    (actor,branches,inner)=>CanReadAsync(db,actor,branches,inner),
                    (actor,filter,inner)=>Query(db,actor,filter).ToArrayAsync(inner),stop,complete),ct));
    }

    internal static async Task<IResult> HandleAsync(HttpContext http,string? token,TimeProvider clock,bool accessOnly,
        Func<string?,CancellationToken,Task<OrganizationSessionPrincipal?>> authenticate,
        Func<Guid,Guid[],CancellationToken,Task<bool>> canRead,
        Func<Guid,Filter,CancellationToken,Task<Row[]>> read,CancellationToken ct,Action<DateTimeOffset>? authorizedUntil=null)
    {
        http.Response.Headers.CacheControl="private, no-store";
        if(!HttpMethods.IsGet(http.Request.Method))return Results.StatusCode(405);
        if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
        var origin=http.Request.Headers.Origin;
        if(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))return Results.StatusCode(403);
        if(string.IsNullOrEmpty(token))return Results.Unauthorized();
        try
        {
            var actor=await authenticate(token,ct);
            if(actor is null||actor.UserId==Guid.Empty||actor.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            if(accessOnly&&http.Request.Query.Count!=0)return Results.BadRequest();
            if(!await canRead(actor.UserId,[],ct))return Results.StatusCode(403);
            if(actor.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            Row[] rows=[];
            if(!accessOnly)
            {
                var filters=http.Request.Query;
                if(filters.Keys.Any(key=>!new[]{"status","q","from","through"}.Contains(key,StringComparer.OrdinalIgnoreCase)))return Results.BadRequest();
                string? status=null;
                if(filters.TryGetValue("status",out var selected))
                {
                    if(selected.Count!=1||selected[0] is not("pending" or "needsReview" or "resolved" or "rejected" or "unknown"))return Results.BadRequest();
                    status=selected[0];
                }
                string? search=null;
                if(filters.TryGetValue("q",out var value))
                {
                    if(value.Count!=1||value[0] is not {Length:>0 and <=80} raw||raw.Any(char.IsControl)||string.IsNullOrWhiteSpace(raw))return Results.BadRequest();
                    search=raw.Trim();
                }
                if(!Ui13ManagerPersianDateWindow.TryRead(filters,out var start,out var end))return Results.BadRequest();
                rows=await read(actor.UserId,new Filter(status,search,start,end),ct);
                var observedUtc=clock.GetUtcNow();
                if(rows.Length>PageSize+1||rows.Any(r=>r.BranchId==Guid.Empty||
                    !Ui13ManagerQueueRowShape.Valid(r.BranchName,r.State,r.OpenedUtc,r.ResolvedUtc,observedUtc,allowUnknown:true)||status is not null&&Status(r)!=status||start.HasValue&&r.OpenedUtc<start||end.HasValue&&r.OpenedUtc>=end))return PortalAvailability.Unavailable();
            }
            // Include the truncation sentinel's branch: has-more is itself private scope information.
            // Never disclose these IDs. Empty list/access requires at least one current permission.
            var touched=rows.Select(r=>r.BranchId).Distinct().ToArray();
            var current=await authenticate(token,ct);
            if(current is null||current.UserId!=actor.UserId||current.ExpiresUtc!=actor.ExpiresUtc||current.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            if(!await canRead(current.UserId,touched,ct))return Results.StatusCode(403);
            if(current.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            authorizedUntil?.Invoke(current.ExpiresUtc);
            if(accessOnly)return Results.NoContent();
            return Results.Ok(new{cases=rows.Take(PageSize).Select(r=>new{branchName=r.BranchName,status=Status(r),r.OpenedUtc,r.ResolvedUtc}).ToArray(),truncated=rows.Length>PageSize});
        }
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
    }

    internal static string Status(Row row)=>row.State switch
    {
        ReviewState.Pending=>row.IsCurrentDisputed?"pending":"needsReview",
        ReviewState.Accepted=>"resolved",
        ReviewState.Rejected=>"rejected",
        _=>"unknown"
    };
    internal static IQueryable<Row> Query(KafeDbContext db,Guid actor,Filter filter)
    {
        var allowed=Scope(db,actor);
        // Historical case remains linked to its exact historical invoice, not a replacement.
        var invoices=db.Set<PurchaseInvoice>().AsNoTracking();
        var scoped=from dispute in db.Set<PurchaseCase>().AsNoTracking()
            join purchase in db.Set<Purchase>().AsNoTracking() on dispute.PurchaseId equals purchase.Id
            join invoice in invoices on new {dispute.PurchaseId,dispute.InvoiceId} equals new {invoice.PurchaseId,InvoiceId=(Guid?)invoice.Id}
            join branch in db.Branches.AsNoTracking() on purchase.BranchId equals branch.Id
            where dispute.Kind==CaseKind.Dispute&&allowed.Contains(branch.Id)
            select new {BranchId=branch.Id,branchName=branch.Name,dispute.Id,dispute.State,dispute.OpenedUtc,dispute.ResolvedUtc,
                isCurrentDisputed=invoice.State==InvoiceState.Disputed&&invoice.FinalizedAtUtc==null&&
                    !invoices.Any(later=>later.PurchaseId==invoice.PurchaseId&&later.Revision>invoice.Revision)};
        scoped=filter.Status switch
        {
            null=>scoped,
            "pending"=>scoped.Where(x=>x.State==ReviewState.Pending&&x.isCurrentDisputed),
            "needsReview"=>scoped.Where(x=>x.State==ReviewState.Pending&&!x.isCurrentDisputed),
            "resolved"=>scoped.Where(x=>x.State==ReviewState.Accepted),
            "rejected"=>scoped.Where(x=>x.State==ReviewState.Rejected),
            "unknown"=>scoped.Where(x=>x.State!=ReviewState.Pending&&x.State!=ReviewState.Accepted&&x.State!=ReviewState.Rejected),
            _=>throw new ArgumentException("Invalid invoice-dispute filter.")
        };
        if(filter.Search is {} search)scoped=scoped.Where(x=>x.branchName.Contains(search));
        if(filter.StartUtc is {} inclusive&&filter.EndUtc is {} exclusive)scoped=scoped.Where(x=>x.OpenedUtc>=inclusive&&x.OpenedUtc<exclusive);
        return scoped.OrderByDescending(x=>x.State==ReviewState.Pending).ThenByDescending(x=>x.OpenedUtc).ThenBy(x=>x.Id).Take(PageSize+1)
            .Select(x=>new Row(x.BranchId,x.branchName,x.State,x.OpenedUtc,x.ResolvedUtc,x.isCurrentDisputed));
    }
    internal static IQueryable<Guid> Scope(KafeDbContext db,Guid actor)=>
        (from branch in db.Branches.AsNoTracking()
         from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
         join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
         where assignment.UserId==actor&&EF.Functions.Collate(grant.PermissionKey,Exact)==InvoiceIssueWriter.ResolvePermission&&
            EF.Functions.DataLength(grant.PermissionKey)==InvoiceIssueWriter.ResolvePermission.Length*2&&
            ((assignment.BranchId==null&&assignment.CityId==null)||assignment.BranchId==branch.Id||assignment.CityId==branch.CityId)
         select branch.Id).Distinct();
    internal static IQueryable<Guid> CurrentTouchedScope(KafeDbContext db,Guid actor,Guid[] touched)=>Scope(db,actor).Where(id=>touched.Contains(id));
    private static async Task<bool> CanReadAsync(KafeDbContext db,Guid actor,Guid[] touched,CancellationToken ct)=>
        touched.Length==0?await Scope(db,actor).AnyAsync(ct):await CurrentTouchedScope(db,actor,touched).CountAsync(ct)==touched.Length;
}
