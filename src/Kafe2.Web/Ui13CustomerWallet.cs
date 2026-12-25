using System.Data.Common;
using System.Globalization;
using Kafe2.Infrastructure.Persistence;

namespace Kafe2.Web;

internal static class Ui13CustomerWallet
{
    internal const int Maximum=20;
    internal sealed record Movement(DateTime RecordedUtc,bool Credit,string AmountRial);
    internal sealed record View(string BalanceRial,string ReservedRial,string AvailableRial,bool ReconciliationRequired,
        IReadOnlyList<Movement> Recent,bool HasMore);
    internal static View? Project(CustomerWalletView wallet)
    {
        static bool ValidMoney(decimal value)=>value>=0&&value==decimal.Truncate(value);
        static string Rial(decimal value)=>value.ToString("0",CultureInfo.InvariantCulture);
        if(!ValidMoney(wallet.BalanceRial)||!ValidMoney(wallet.ReservedRial)||!ValidMoney(wallet.AvailableRial)||
            wallet.AvailableRial!=Math.Max(wallet.BalanceRial-wallet.ReservedRial,0)||wallet.Recent is null||wallet.Recent.Count>Maximum+1)return null;
        var items=new List<Movement>();var previous=DateTimeOffset.MaxValue;
        foreach(var row in wallet.Recent.Take(Maximum))
        {
            if(row is null||row.AmountRial<=0||row.RecordedUtc==default||row.RecordedUtc>previous)return null;
            previous=row.RecordedUtc;
            items.Add(new(row.RecordedUtc.UtcDateTime,row.Credit,Rial(row.AmountRial)));
        }
        // Reserved holds stay reserved until resolved/released, even after requested expiry.
        return new(Rial(wallet.BalanceRial),Rial(wallet.ReservedRial),Rial(wallet.AvailableRial),
            wallet.ReservedRial>wallet.BalanceRial,items,wallet.Recent.Count>Maximum);
    }
    internal static void Map(RouteGroupBuilder routes,string cookie)
    {
        routes.MapGet("/wallet",(CustomerSessions sessions,KafeDbContext db,TimeProvider clock,HttpContext http,CancellationToken ct)=>
            HandleAsync(http,http.Request.Cookies[cookie],clock,sessions.AuthenticateAsync,new CustomerWalletReader(db).ReadAsync,ct));
    }
    internal static async Task<IResult> HandleAsync(HttpContext http,string? token,TimeProvider clock,
        Func<string?,CancellationToken,Task<CustomerSessionPrincipal?>> authenticate,
        Func<Guid,int,CancellationToken,Task<CustomerWalletView?>> read,CancellationToken ct)
    {
        http.Response.Headers.CacheControl="private, no-store";
        if(!HttpMethods.IsGet(http.Request.Method))return Results.StatusCode(405);
        if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
        var origin=http.Request.Headers.Origin;
        if(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))
            return Results.StatusCode(403);
        if(string.IsNullOrEmpty(token))return Results.Unauthorized();
        if(http.Request.Query.Count!=0)return Results.BadRequest();
        try
        {
            var actor=await authenticate(token,ct);
            if(actor is null||actor.CustomerId==Guid.Empty||actor.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            var value=await read(actor.CustomerId,Maximum+1,ct);
            var current=await authenticate(token,ct);
            if(current is null||current.CustomerId!=actor.CustomerId||current.ExpiresUtc!=actor.ExpiresUtc||current.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            if(value is null||Project(value) is not { } view)return PortalAvailability.Unavailable();
            return Results.Ok(view);
        }
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
        catch(OverflowException){return PortalAvailability.Unavailable();}
    }
}
