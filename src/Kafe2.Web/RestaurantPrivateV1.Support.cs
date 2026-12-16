using System.Text.Json;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.DataProtection;

namespace Kafe2.Web.Api;

public static partial class RestaurantPrivateV1
{
    private static void MapSupport(RouteGroupBuilder routes,Func<HttpContext,Guid> customer)
    {
        routes.MapGet("/me/support/tickets",async (HttpContext http,KafeDbContext core,KafeRestaurantWebDbContext v3,
            TimeProvider clock,CancellationToken ct)=>{
            if(http.RequestServices.GetService<IDataProtectionProvider>() is not { } keys)return Error(503,"catalog_unavailable");
            var list=http.Request.Query["limit"];var after=http.Request.Query["cursor"];int limit=30;
            if(list.Count>1||after.Count>1||(list.Count==1&&!int.TryParse(list[0],System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,out limit))||limit is <1 or >100)return Error(400,"invalid_request");
            var result=await new CentralEncryptedSupport(core,v3,keys,clock).ListAsync(customer(http),limit,after.Count==1?after[0]:null,ct);
            return result is null?Error(400,"invalid_request"):Results.Ok(result);
        });
        routes.MapPost("/me/support/tickets",async (HttpContext http,KafeDbContext core,KafeRestaurantWebDbContext v3,
            TimeProvider clock,CancellationToken ct)=>{
            if(http.RequestServices.GetService<IDataProtectionProvider>() is not { } keys)return Error(503,"catalog_unavailable");
            if(!CommandKey(http.Request,"create-ticket",out var key))return Error(400,"invalid_request");
            var f=await ReadFields(http.Request,ct,14000);
            if(f is null||f.Keys.Any(x=>x is not ("subject" or "message" or "orderId")) ||
                !ReadSupportText(f,"subject",120,false,out var title)||!ReadSupportText(f,"message",1800,true,out var body))
                return Error(400,"invalid_request");
            Guid? order=null;
            if(f.ContainsKey("orderId")){if(!ReadGuid(f,"orderId",out var id))return Error(400,"invalid_request");order=id;}
            var r=await new CentralEncryptedSupport(core,v3,keys,clock).OpenAsync(customer(http),key,title,body,order,ct);
            return r.Ticket is { } ticket?Results.Created($"/api/v1/me/support/tickets/{ticket.Id:D}",ticket):SupportError(r.Status);
        });
        routes.MapPost("/me/support/tickets/{ticketId}/messages",async (string ticketId,HttpContext http,KafeDbContext core,
            KafeRestaurantWebDbContext v3,TimeProvider clock,CancellationToken ct)=>{
            if(http.RequestServices.GetService<IDataProtectionProvider>() is not { } keys)return Error(503,"catalog_unavailable");
            if(!CommandKey(http.Request,"reply-ticket",out var key)||!Guid.TryParseExact(ticketId,"D",out var id)||id==Guid.Empty)
                return Error(400,"invalid_request");
            var f=await ReadFields(http.Request,ct,14000);
            if(f?.Count!=1 || !ReadSupportText(f,"message",1800,true,out var body))return Error(400,"invalid_request");
            var status=await new CentralEncryptedSupport(core,v3,keys,clock).AppendAsync(customer(http),id,key,body,ct);
            return status is CentralTicketStatus.Recorded or CentralTicketStatus.Replay?Results.NoContent():SupportError(status);
        });
    }

    private static bool ReadSupportText(Dictionary<string,JsonElement> f,string key,int max,bool multi,out string text)
    {
        text="";
        if(!f.TryGetValue(key,out var el)||el.ValueKind!=JsonValueKind.String)return false;
        text=el.GetString()!.Trim();
        return text.Length>=1&&text.Length<=max&&text.All(c=>!char.IsControl(c)||multi&&c is '\r' or '\n' or '\t');
    }
    private static IResult SupportError(CentralTicketStatus state)=>state switch
    {
        CentralTicketStatus.NotFound=>Error(404,"not_found"),
        CentralTicketStatus.Conflict=>Error(409,"idempotency_conflict"),
        _=>Error(503,"catalog_unavailable")
    };
}