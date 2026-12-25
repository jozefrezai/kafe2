using System.Data.Common;
using System.Globalization;
using Kafe2.Domain.Trading;
using Kafe2.Application.Finance;
using Kafe2.Infrastructure.Persistence;

namespace Kafe2.Web;

internal static class Ui13CustomerInitialPurchases
{
    internal const int Maximum=25;
    internal sealed record Item(Guid Id,DateTime PurchasedUtc,string Kind,string NominalRial,string PayableRial,int DiscountBasisPoints,string State,bool InitialProof);
    internal sealed record View(IReadOnlyList<Item> Items,bool HasMore);
    internal static View? Project(IReadOnlyList<CustomerInitialPurchase> rows)
    {
        if(rows.Count>Maximum+1)return null;
        var ids=new HashSet<Guid>();var previous=DateTimeOffset.MaxValue;var items=new List<Item>();
        foreach(var row in rows)
        {
            if(row is null||row.Id==Guid.Empty||!ids.Add(row.Id)||row.PurchasedUtc==default||row.PurchasedUtc>previous||
                row.Kind is not(PurchaseKind.PrepaidCredit or PurchaseKind.Preorder)||!Enum.IsDefined(row.State)||
                row.NominalRial<=0||row.PayableRial<0||row.PayableRial>row.NominalRial||row.DiscountBasisPoints is <0 or >10000||
                PriceAndRefundPolicy.ApplyDiscount(row.NominalRial,row.DiscountBasisPoints)!=row.PayableRial||row.InitialProof&&(row.State!=PaymentState.Received||row.PayableRial==0&&row.DiscountBasisPoints!=10000))return null;
            previous=row.PurchasedUtc;
            if(items.Count<Maximum)items.Add(new(row.Id,row.PurchasedUtc.UtcDateTime,row.Kind==PurchaseKind.PrepaidCredit?"credit":"preorder",
                row.NominalRial.ToString(CultureInfo.InvariantCulture),row.PayableRial.ToString(CultureInfo.InvariantCulture),row.DiscountBasisPoints,
                row.State.ToString().ToLowerInvariant(),row.InitialProof));
        }
        return new(items,rows.Count>Maximum);
    }
    internal static void Map(RouteGroupBuilder routes,string cookie)
    {
        routes.MapGet("/initial-purchases",(CustomerSessions sessions,KafeDbContext db,TimeProvider clock,HttpContext http,CancellationToken ct)=>
            HandleAsync(http,http.Request.Cookies[cookie],clock,sessions.AuthenticateAsync,new CustomerInitialPurchasesReader(db).ReadAsync,ct));
    }
    internal static async Task<IResult> HandleAsync(HttpContext http,string? token,TimeProvider clock,
        Func<string?,CancellationToken,Task<CustomerSessionPrincipal?>> authenticate,
        Func<Guid,int,CancellationToken,Task<IReadOnlyList<CustomerInitialPurchase>?>> read,CancellationToken ct)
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
