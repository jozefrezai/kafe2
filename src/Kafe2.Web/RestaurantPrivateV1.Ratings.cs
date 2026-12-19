using System.Net;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web.Api;

public static partial class RestaurantPrivateV1
{
    private static void MapRatings(WebApplication app,RouteGroupBuilder routes,Func<HttpContext,Guid> customer,bool mapPublic)
    {
        if(mapPublic) app.MapGet("/api/v1/branches/{branchId}/rating",async (string branchId,HttpContext http,
            KafeDbContext db,TimeProvider clock,CancellationToken ct)=>{
            http.Response.Headers.CacheControl="no-store";
            if(!Equals(http.Connection.RemoteIpAddress,IPAddress.Loopback)||http.Request.Host.Host!="127.0.0.1")
                return Error(403,"forbidden");
            if(!Guid.TryParseExact(branchId,"D",out var branch)||branch==Guid.Empty)return Error(400,"invalid_request");
            var stars=await new CustomerEngagementWriter(db,clock).PublicStarsAsync(branch,ct);
            return stars is null?Error(404,"not_found"):Results.Ok(new{branchId=branch,stars.Count,stars.Average});
        });
        routes.MapPost("/ratings",async (HttpContext http,KafeDbContext db,TimeProvider clock,CancellationToken ct)=>{
            if(!CommandKey(http.Request,"customer-rating",out _))return Error(400,"invalid_request");
            var fields=await ReadFields(http.Request,ct,8000);
            if(fields is null || fields.Keys.Any(x=>x is not ("reservationId" or "stars" or "privateComment")) ||
                !ReadGuid(fields,"reservationId",out var reservation)||!ReadLong(fields,"stars",out var stars)||stars is <1 or >5)
                return Error(400,"invalid_request");
            string? comment=null;
            if(fields.TryGetValue("privateComment",out var note))
            {
                if(note.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))return Error(400,"invalid_request");
                comment=note.GetString();
                if(comment?.Length>1200)return Error(400,"invalid_request");
            }
            var actor=customer(http);
            var visit=await (from v in db.Set<Visit>().AsNoTracking() join b in db.Bookings.AsNoTracking() on v.BookingId equals b.Id
                where v.BookingId==reservation && b.CustomerId==actor && b.State==BookingState.Arrived
                select v.Id).SingleOrDefaultAsync(ct);
            if(visit==Guid.Empty)return Error(404,"not_found");
            var outcome=await new CustomerEngagementWriter(db,clock).RateAsync(actor,visit,(int)stars,comment,ct);
            if(outcome is not(EngagementOutcome.Saved or EngagementOutcome.Replayed))
                return outcome==EngagementOutcome.ChangedRequest?Error(409,"idempotency_conflict"):
                       outcome==EngagementOutcome.Forbidden?Error(404,"not_found"):Error(422,"invalid_request");
            var rating=await db.Set<VisitRating>().AsNoTracking().Where(x=>x.VisitId==visit&&x.SubmittedById==actor)
                .Select(x=>new{x.Id,reservationId=reservation,x.Stars}).SingleAsync(ct);
            return Results.Created("/api/v1/ratings",rating);
        });
    }
}