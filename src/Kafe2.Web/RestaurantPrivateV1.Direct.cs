using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;

namespace Kafe2.Web.Api;

public static partial class RestaurantPrivateV1
{
    private static void MapDirectContract(RouteGroupBuilder routes,Func<HttpContext,Guid> customer)
    {
        routes.MapPost("/reservations",async (HttpContext http,KafeDbContext db,TimeProvider clock,CancellationToken ct)=>{
            if(!CommandKey(http.Request,"direct-reservation",out var key))return Error(400,"invalid_request");
            var fields=await ReadFields(http.Request,ct);
            if(fields?.Count!=4 || !ReadGuid(fields,"branchId",out var branch)||!ReadGuid(fields,"offerId",out var offer)||
                !ReadLong(fields,"party",out var party)||party is <1 or >12 ||
                !fields.TryGetValue("startsUtc",out var time) || time.ValueKind!=JsonValueKind.String ||
                time.GetString() is not { } iso || !(iso.EndsWith('Z')||iso.EndsWith("+00:00",StringComparison.Ordinal)) ||
                !time.TryGetDateTimeOffset(out var start) || start.Offset!=TimeSpan.Zero)
                return Error(400,"invalid_request");
            var payer=customer(http);
            var held=await new CentralDirectHold(db,clock).HoldAsync(payer,key,branch,offer,start,(int)party,ct);
            if(held.Id is not Guid id)return held.Status switch
            {
                DirectHoldStatus.Invalid=>Error(422,"invalid_request"),
                DirectHoldStatus.Conflict=>Error(409,"idempotency_conflict"),
                _=>Error(409,"unavailable_capacity")
            };
            var dto=await new CentralReservationPaymentReader(db,clock).ReservationAsync(payer,id,ct);
            return dto is null?Error(404,"not_found"):Results.Created($"/api/v1/reservations/{id:D}",dto);
        });
        routes.MapPost("/reservations/{reservationId}/cancel",async (string reservationId,HttpContext http,
            KafeDbContext db,TimeProvider clock,CancellationToken ct)=>{
            if(!CommandKey(http.Request,"direct-cancel",out _) ||
                !Guid.TryParseExact(reservationId,"D",out var id) || id==Guid.Empty)return Error(400,"invalid_request");
            var payer=customer(http);
            var outcome=await new CentralDirectHold(db,clock).CancelAsync(payer,id,ct);
            if(outcome==DirectHoldStatus.Unavailable)return Error(404,"not_found");
            if(outcome is not (DirectHoldStatus.Held or DirectHoldStatus.Replayed))return Error(409,"conflict");
            var result=await new CentralReservationPaymentReader(db,clock).ReservationAsync(payer,id,ct);
            return result is null?Error(404,"not_found"):Results.Ok(result);
        });
        routes.MapPost("/orders",async (HttpContext http,KafeDbContext db,TimeProvider clock,CancellationToken ct)=>{
            if(!CommandKey(http.Request,"direct-order",out var key))return Error(400,"invalid_request");
            var fields=await ReadFields(http.Request,ct,12000);
            if(fields is null || fields.Keys.Any(x=>x is not ("reservationId" or "mode" or "requestedCreditRial" or "walletUseRial" or "items")) ||
                !ReadGuid(fields,"reservationId",out var reservation)||!fields.TryGetValue("mode",out var m)||m.ValueKind!=JsonValueKind.String ||
                m.GetString() is not ("credit" or "preorder") ||
                !ReadAmount(fields,"requestedCreditRial",out var credit)||!ReadAmount(fields,"walletUseRial",out var wallet) ||
                !ReadOrderItems(fields,out var items))
                return Error(400,"invalid_request");
            var kind=m.GetString()=="credit"?PurchaseKind.PrepaidCredit:PurchaseKind.Preorder;
            if(kind==PurchaseKind.PrepaidCredit ? credit<1||items.Count>0 : credit!=0||items.Count==0)
                return Error(422,"invalid_request");
            var payer=customer(http);
            var hold=await new CentralDirectHold(db,clock).FindAsync(payer,reservation,ct);
            if(hold is null)return Error(404,"not_found");
            var start=await new CheckoutStarter(db,clock).StartDirectHoldAsync(payer,hold.Id,new CheckoutStartRequest(
                key,hold.BranchId,hold.OfferId,hold.SeatId,hold.StartsUtc.ToUniversalTime(),hold.Party,kind,credit,items,wallet),ct);
            if(start.Outcome is not (CheckoutStartOutcome.Started or CheckoutStartOutcome.Replayed))
                return start.Outcome switch
                {
                    CheckoutStartOutcome.ChangedRequest=>Error(409,"idempotency_conflict"),
                    CheckoutStartOutcome.CapacityUnavailable=>Error(409,"unavailable_capacity"),
                    CheckoutStartOutcome.FinanceSetupMissing=>Error(503,"payment_unverified"),
                    _=>Error(422,"invalid_request")
                };
            var order=await new CentralOrderReader(db).FindForReservationAsync(payer,hold.Id,ct);
            return order is null?Error(503,"payment_unverified"):Results.Created($"/api/v1/orders/{order.Id:D}",order);
        });
    }

    private static bool CommandKey(HttpRequest request,string operation,out Guid key)
    {
        key=Guid.Empty;
        var values=request.Headers["Idempotency-Key"];
        if(values.Count!=1 || values[0] is not {Length:>=16 and <=128} value ||
            value.Any(c=>!(char.IsAsciiLetterOrDigit(c)||c is '-' or '_')))return false;
        key=new Guid(SHA256.HashData(Encoding.ASCII.GetBytes("kafe2:"+operation+":"+value)).AsSpan(0,16));
        return true;
    }
    private static bool ReadGuid(Dictionary<string,JsonElement> data,string k,out Guid id)
    {
        id=Guid.Empty;
        return data.TryGetValue(k,out var el) && el.ValueKind==JsonValueKind.String && el.TryGetGuid(out id)&&id!=Guid.Empty;
    }
    private static bool ReadLong(Dictionary<string,JsonElement> data,string k,out long v)
    {
        v=0;
        return data.TryGetValue(k,out var el) && el.ValueKind==JsonValueKind.Number && el.TryGetInt64(out v);
    }
    private static bool ReadAmount(Dictionary<string,JsonElement> data,string k,out long v)
    {
        v=0;
        return !data.ContainsKey(k) || ReadLong(data,k,out v) && v is >=0 and <=1_000_000_000;
    }
    private static bool ReadOrderItems(Dictionary<string,JsonElement> data,out List<CheckoutItem> items)
    {
        items=[];
        if(!data.TryGetValue("items",out var list))return true;
        if(list.ValueKind!=JsonValueKind.Array || list.GetArrayLength()>25)return false;
        foreach(var entry in list.EnumerateArray())
        {
            if(entry.ValueKind!=JsonValueKind.Object)return false;
            var fields=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
            foreach(var field in entry.EnumerateObject())
                if(field.Name is not ("variantId" or "quantity" or "addOnIds") || !fields.TryAdd(field.Name,field.Value))return false;
            if(!ReadGuid(fields,"variantId",out var variant)||!ReadLong(fields,"quantity",out var q)||q is <1 or >100)return false;
            var keys=new List<Guid>();
            if(fields.TryGetValue("addOnIds",out var extras))
            {
                if(extras.ValueKind!=JsonValueKind.Array||extras.GetArrayLength()>8)return false;
                foreach(var e in extras.EnumerateArray())
                    if(e.ValueKind!=JsonValueKind.String||!e.TryGetGuid(out var id)||id==Guid.Empty||keys.Contains(id))
                        return false;
                    else keys.Add(id);
            }
            if(items.Any(x=>x.VariantId==variant))return false;
            items.Add(new(variant,(int)q,keys));
        }
        return true;
    }
}