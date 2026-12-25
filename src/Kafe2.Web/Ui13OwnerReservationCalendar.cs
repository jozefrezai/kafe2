using System.Data.Common;
using Kafe2.Infrastructure.Persistence;

namespace Kafe2.Web;

internal static class Ui13OwnerReservationCalendar
{
    internal static void Map(RouteGroupBuilder area,string cookie)
    {
        area.MapGet("/branches/{branchId:guid}/reservation-calendar",(Guid branchId,OrganizationSessions sessions,KafeDbContext db,
            TimeProvider clock,HttpContext http,CancellationToken ct)=>HandleAsync(http,branchId,http.Request.Cookies[cookie],clock,
                (token,stop)=>sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Owner,stop),
                new OwnerReservationCalendarReader(db,clock).ReadAsync,ct));
    }
    internal static async Task<IResult> HandleAsync(HttpContext http,Guid branch,string? token,TimeProvider clock,
        Func<string?,CancellationToken,Task<OrganizationSessionPrincipal?>> authenticate,
        Func<Guid,Guid,string,DateOnly,CancellationToken,Task<OwnerReservationCalendar?>> read,CancellationToken ct)
    {
        http.Response.Headers.CacheControl="private, no-store";
        if(!HttpMethods.IsGet(http.Request.Method))return Results.StatusCode(405);
        if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
        var origin=http.Request.Headers.Origin;
        if(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))
            return Results.StatusCode(403);
        if(string.IsNullOrEmpty(token))return Results.Unauthorized();
        var query=http.Request.Query;
        if(branch==Guid.Empty||query.Count!=2||
            !query.Keys.All(k=>k is "view" or "date")||
            !query.TryGetValue("view",out var view)||view.Count!=1||
            !query.TryGetValue("date",out var date)||date.Count!=1||
            !OwnerReservationCalendarReader.TryParseRequest(view[0],date[0],out var anchor))return Results.BadRequest();
        try
        {
            var actor=await authenticate(token,ct);
            if(actor is null||actor.UserId==Guid.Empty||actor.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            OwnerReservationCalendar? value;
            var invalidDate=false;
            try{value=await read(actor.UserId,branch,view[0]!,anchor,ct);}
            catch(OwnerReservationCalendarDateOutOfRangeException){value=null;invalidDate=true;}
            var current=await authenticate(token,ct);
            if(current is null||current.UserId!=actor.UserId||current.ExpiresUtc!=actor.ExpiresUtc||current.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            if(invalidDate)return Results.BadRequest();
            return value is null?Results.NotFound():
                value.BranchId!=branch||value.View!=view[0]||value.AnchorLocalDate!=anchor.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)
                ?PortalAvailability.Unavailable():Results.Ok(value);
        }
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
    }
}
