using System.Data.Common;
using Kafe2.Application.Auth;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Read-only role-scoped view of existing in-app operational notices. Delivery state is not read/unread.</summary>
internal static class Ui13OperationalNotices
{
    internal enum PortalRole { Owner,Customer }
    internal sealed record SessionScope(Guid ActorId,DateTimeOffset ExpiresUtc);
    internal sealed record Row(string TemplateKey,DateTimeOffset DueUtc,NotificationState State);
    internal sealed record Item(string Kind,DateTimeOffset DueUtc,string DeliveryState);
    internal sealed record Result(int ReturnedCount,bool HasMore,Item[] Notices);
    private const int Limit=100;
    private const string Exact="Latin1_General_100_BIN2";
    private const string OwnerCookie="__Host-kafe2-ui13-owner",CustomerCookie="__Host-kafe2-ui13-customer";

    internal static void Map(WebApplication app)
    {
        var services=app.Services.GetRequiredService<IServiceProviderIsService>();
        var database=services.IsService(typeof(KafeDbContext))&&services.IsService(typeof(TimeProvider));
        var ownerReady=database&&services.IsService(typeof(OrganizationSessions));
        var customerReady=database&&services.IsService(typeof(CustomerSessions))&&services.IsService(typeof(CustomerOtpCodes))&&services.IsService(typeof(ICustomerCodeSender));
        MapRole(app,"/ui13/organization/owner/notifications",PortalRole.Owner,ownerReady,async (http,ct)=>
            (await http.RequestServices.GetRequiredService<OrganizationSessions>().AuthenticateForPortalAsync(http.Request.Cookies[OwnerCookie],OrganizationPortalRole.Owner,ct)) is { } p ? new SessionScope(p.UserId,p.ExpiresUtc) : null,
            Read);
        MapRole(app,"/ui13/customer/notifications",PortalRole.Customer,customerReady,async (http,ct)=>
            (await http.RequestServices.GetRequiredService<CustomerSessions>().AuthenticateAsync(http.Request.Cookies[CustomerCookie],ct)) is { } p ? new SessionScope(p.CustomerId,p.ExpiresUtc) : null,
            Read);
        // No authoritative manager/marketer notice recipient materializer in V1.
        foreach(var path in new[]{"/ui13/organization/manager/notifications","/ui13/organization/marketer/notifications"})
            app.MapGet(path,(HttpContext http)=>{http.Response.Headers.CacheControl="private, no-store";return PortalAvailability.Unavailable();});
        async Task<Result?> Read(HttpContext http,Guid actor,PortalRole role,CancellationToken ct)
        {
            var now=http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();var db=http.RequestServices.GetRequiredService<KafeDbContext>();
            return Project(role,now,await Query(db,actor,role,now).ToListAsync(ct));
        }
    }

    // Separate narrow endpoint contract; delegates bound only above in actual product.
    // Test harness substitutes synthetic auth and reader without SQL or real login.
    internal static void MapRole(IEndpointRouteBuilder app,string path,PortalRole role,bool ready,
        Func<HttpContext,CancellationToken,Task<SessionScope?>> authorize,
        Func<HttpContext,Guid,PortalRole,CancellationToken,Task<Result?>> read)
    {
        app.MapGet(path,async (HttpContext http,CancellationToken ct)=>
        {
            http.Response.Headers.CacheControl="private, no-store";
            if(!ready||!http.Request.IsHttps)return PortalAvailability.Unavailable();
            if(http.Request.Headers.Origin.Count>0&&(http.Request.Headers.Origin.Count!=1||
                !string.Equals(http.Request.Headers.Origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))return Results.StatusCode(403);
            if(http.Request.QueryString.HasValue)return Results.BadRequest(); // no caller-supplied recipient/role/filter/cursor
            try
            {
                var clock=http.RequestServices.GetRequiredService<TimeProvider>();
                if(await authorize(http,ct) is not { } session||session.ActorId==Guid.Empty||session.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
                var result=await read(http,session.ActorId,role,ct);
                // Recheck actor and exact observed session expiry, and sample time after the second
                // authorization (which can itself be slow). Do not expose stale scope.
                if(await authorize(http,ct) is not { } current||current!=session||current.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
                return result is null?PortalAvailability.Unavailable():Results.Ok(result);
            }
            catch(Exception e) when(e is DbException or InvalidOperationException)
            {return PortalAvailability.Unavailable();} // no raw DB details; cancellation is not caught
        });
    }

    internal static IQueryable<Row> Query(KafeDbContext db,Guid actor,PortalRole role,DateTimeOffset now)
    {
        if(actor==Guid.Empty||role is not (PortalRole.Owner or PortalRole.Customer))throw new ArgumentException("Invalid notice scope.");
        // Filter recipient + exact known role templates + due + delivery states before cap.
        // Binary collation + byte length prevents case/trailing-space SQL aliases.
        var notices=db.Set<UserNotification>().AsNoTracking().Where(n=>n.RecipientId==actor&&n.DueUtc<=now&&
            (n.State==NotificationState.Pending||n.State==NotificationState.Delivered||n.State==NotificationState.Failed));
        if(role==PortalRole.Owner)notices=notices.Where(n=>EF.Functions.Collate(n.TemplateKey,Exact)=="onsite-increase-funded"&&EF.Functions.DataLength(n.TemplateKey)=="onsite-increase-funded".Length*2);
        else notices=notices.Where(n=>
            (EF.Functions.Collate(n.TemplateKey,Exact)=="booking-funded"&&EF.Functions.DataLength(n.TemplateKey)=="booking-funded".Length*2)||
            (EF.Functions.Collate(n.TemplateKey,Exact)=="reservation-terminal"&&EF.Functions.DataLength(n.TemplateKey)=="reservation-terminal".Length*2)||
            (EF.Functions.Collate(n.TemplateKey,Exact)=="invoice-issued"&&EF.Functions.DataLength(n.TemplateKey)=="invoice-issued".Length*2)||
            (EF.Functions.Collate(n.TemplateKey,Exact)=="invoice-reminder"&&EF.Functions.DataLength(n.TemplateKey)=="invoice-reminder".Length*2)||
            (EF.Functions.Collate(n.TemplateKey,Exact)=="invoice-accepted"&&EF.Functions.DataLength(n.TemplateKey)=="invoice-accepted".Length*2));
        return notices.OrderByDescending(n=>n.DueUtc).ThenBy(n=>n.Id).Select(n=>new Row(n.TemplateKey,n.DueUtc,n.State)).Take(Limit+1);
    }

    internal static Result? Project(PortalRole role,DateTimeOffset now,IReadOnlyList<Row> rows)
    {
        if(role is not (PortalRole.Owner or PortalRole.Customer)||rows.Count>Limit+1)return null;
        var items=new List<Item>(Math.Min(rows.Count,Limit));DateTimeOffset? previous=null;
        foreach(var row in rows)
        {
            var kind=(role,row.TemplateKey) switch
            {
                (PortalRole.Owner,"onsite-increase-funded")=>"onsiteIncreaseFunded",
                (PortalRole.Customer,"booking-funded")=>"bookingFunded",
                (PortalRole.Customer,"reservation-terminal")=>"reservationTerminal",
                (PortalRole.Customer,"invoice-issued")=>"invoiceIssued",
                (PortalRole.Customer,"invoice-reminder")=>"invoiceReminder",
                (PortalRole.Customer,"invoice-accepted")=>"invoiceAccepted",
                _=>null
            };
            var delivery=row.State switch {NotificationState.Pending=>"pending",NotificationState.Delivered=>"delivered",NotificationState.Failed=>"failed",_=>null};
            if(kind is null||delivery is null||row.DueUtc>now||previous is { } prior&&row.DueUtc>prior)return null;
            previous=row.DueUtc;
            if(items.Count<Limit)items.Add(new(kind,row.DueUtc.ToUniversalTime(),delivery));
        }
        // No read/unread field exists in V1; count is only returned list length, never total.
        return new(items.Count,rows.Count>Limit,items.ToArray());
    }
}
