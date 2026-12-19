using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Kafe2.Infrastructure.RestaurantWeb;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web.Api;

public static partial class RestaurantPrivateV1
{
    internal static void MapAuthorizedCustomer(WebApplication app)
    {
        if(!app.Environment.IsEnvironment("AuthorizedClientAcceptance"))
            throw new InvalidOperationException("The private API profile was not selected.");
        var routes=app.MapGroup("/api/v1");
        var actorKey=new object();
        var tokenKey=new object();
        routes.AddEndpointFilter(async (call,next)=>{
            var http=call.HttpContext;
            http.Response.Headers.CacheControl="private, no-store";
            if(!http.Request.IsHttps || !Equals(http.Connection.RemoteIpAddress,IPAddress.Loopback) ||
               !string.Equals(http.Request.Host.Host,"127.0.0.1",StringComparison.Ordinal) ||
               http.Request.Headers.ContainsKey("Origin"))
                return Error(403,"forbidden");
            var a=http.Request.Headers.Authorization;
            if(a.Count!=1 || !AuthenticationHeaderValue.TryParse(a[0],out var auth) ||
               !string.Equals(auth.Scheme,"Bearer",StringComparison.OrdinalIgnoreCase))
            { http.Response.Headers.WWWAuthenticate="Bearer"; return Error(401,"unauthenticated"); }
            try
            {
                var db=http.RequestServices.GetRequiredService<KafeDbContext>();
                if(await CustomerSessions.AuthenticateStoredAsync(db,TimeProvider.System,auth.Parameter,http.RequestAborted)
                    is not {} principal)
                { http.Response.Headers.WWWAuthenticate="Bearer"; return Error(401,"unauthenticated"); }
                http.Items[actorKey]=principal.CustomerId;
                http.Items[tokenKey]=auth.Parameter;
                return await next(call);
            }
            catch(DbException) { return Error(503,"catalog_unavailable"); }
        });
        Guid Customer(HttpContext http)=>(Guid)http.Items[actorKey]!;
        MapCentralCustomerRecords(routes,Customer);
        MapLocationConsent(routes,Customer);
        MapAuthorizedAvailability(routes);
        MapDirectContract(routes,Customer);
        MapSyntheticPaymentStart(routes,Customer);
        MapTransferPreview(routes,Customer);
        MapVisitCredentials(routes,Customer);
        MapStaffVisitPreview(app, requireNativeHttps:true);
        MapRatings(app,routes,Customer,mapPublic:false);
        MapSupport(routes,Customer);
        routes.MapDelete("/auth/session",async (HttpContext http,KafeDbContext db,CancellationToken ct)=>{
            await CustomerSessions.RevokeStoredAsync(db,TimeProvider.System,(string?)http.Items[tokenKey],ct);
            return Results.NoContent();
        });
    }

    private static void MapAuthorizedAvailability(RouteGroupBuilder routes)
    {
        routes.MapGet("/branches/{branchId}/availability",async (string branchId,HttpContext http,
            KafeDbContext db,TimeProvider clock,CancellationToken ct)=>{
            var q=http.Request.Query;
            if(q.Any(x=>x.Value.Count!=1 || x.Key is not ("offerId" or "date" or "party")) ||
                !Guid.TryParseExact(branchId,"D",out var branch) || branch==Guid.Empty ||
                !Guid.TryParseExact(q["offerId"].ToString(),"D",out var offer) || offer==Guid.Empty ||
                !DateOnly.TryParseExact(q["date"].ToString(),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
                return Error(400,"invalid_request");
            var party=2;
            if(q.ContainsKey("party") && (!int.TryParse(q["party"].ToString(),NumberStyles.None,CultureInfo.InvariantCulture,
                out party) || party is <1 or >12)) return Error(400,"invalid_request");
            var availability=await new AvailabilityGridReader(db,clock).ReadAsync(branch,offer,date,party,ct);
            if(availability is null)return Error(404,"not_found");
            return Results.Ok(new{availability.LocalDate,availability.TimeZone,
                slots=availability.Slots.Take(96).Select(s=>new{s.StartsUtc,tables=s.Tables.Count,
                    minimumRial=s.Tables.Min(x=>x.MinimumRial)})});
        });
    }
    private static void MapLocationConsent(RouteGroupBuilder routes,Func<HttpContext,Guid> Customer)
    {
        routes.MapGet("/me/location-consent",
            async (HttpContext http, WebLocationConsentWriter writer, CancellationToken ct) =>
                Results.Ok(await writer.ReadAsync(Customer(http), ct)));
        routes.MapPut("/me/location-consent", async (HttpContext http, WebLocationConsentWriter writer, CancellationToken ct) =>
        {
            if (!IdempotencyKey(http.Request,out var key)) return Error(400,"invalid_request");
            var fields=await ReadFields(http.Request,ct);
            if (fields?.Count!=3 || !fields.TryGetValue("expectedRevision",out var e) || e.ValueKind!=JsonValueKind.Number ||
                !e.TryGetInt32(out var expected) || expected<0 ||
                !fields.TryGetValue("shownPolicyRevision",out var s) || s.ValueKind!=JsonValueKind.Number ||
                !s.TryGetInt32(out var policy) || policy<1 ||
                !fields.TryGetValue("isAllowed",out var a) || a.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return Error(400,"invalid_request");
            var actor = Customer(http);
            return await writer.RecordAsync(actor, key, expected, policy, a.GetBoolean(), ct) switch
            {
                LocationConsentChange.Recorded or LocationConsentChange.Replayed => Results.Ok(await writer.ReadAsync(actor,ct)),
                LocationConsentChange.Conflict => Error(409, "conflict"),
                _ => Error(422, "invalid_request")
            };
        });
    }

    private static void MapCentralCustomerRecords(RouteGroupBuilder routes,Func<HttpContext,Guid> Customer)
    {
        routes.MapGet("/orders", async (HttpContext http,KafeDbContext db,CancellationToken ct) =>
        {
            var limit=30;
            var query=http.Request.Query;
            var limitValues=query["limit"];
            var cursorValues=query["cursor"];
            if(limitValues.Count>1 || cursorValues.Count>1 ||
                (limitValues.Count==1 && !int.TryParse(limitValues[0],System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out limit)))
                return Error(400,"invalid_request");
            var result=await new CentralOrderReader(db).ListAsync(Customer(http),limit,cursorValues.Count==1?cursorValues[0]:null,ct);
            return result is null ? Error(400,"invalid_request") : Results.Ok(result);
        });
        routes.MapGet("/orders/{orderId}",async (string orderId,HttpContext http,KafeDbContext db,CancellationToken ct) =>
        {
            if(!Guid.TryParseExact(orderId,"D",out var order)||order==Guid.Empty)return Error(400,"invalid_request");
            var result=await new CentralOrderReader(db).FindAsync(Customer(http),order,ct);
            return result is null ? Error(404,"not_found") : Results.Ok(result);
        });

        routes.MapGet("/reservations/{reservationId}",async (string reservationId,HttpContext http,
            KafeDbContext db,TimeProvider clock,CancellationToken ct) =>
        {
            if(!Guid.TryParseExact(reservationId,"D",out var id) || id==Guid.Empty)return Error(400,"invalid_request");
            var result=await new CentralReservationPaymentReader(db,clock).ReservationAsync(Customer(http),id,ct);
            return result is null ? Error(404,"not_found") : Results.Ok(result);
        });
        routes.MapGet("/payments/{paymentId}",async (string paymentId,HttpContext http,
            KafeDbContext db,TimeProvider clock,CancellationToken ct) =>
        {
            if(!Guid.TryParseExact(paymentId,"D",out var id)||id==Guid.Empty)return Error(400,"invalid_request");
            var result=await new CentralReservationPaymentReader(db,clock).PaymentAsync(Customer(http),id,ct);
            return result is null ? Error(404,"not_found") : Results.Ok(result);
        });
        routes.MapGet("/me",async (HttpContext http,KafeDbContext db,CancellationToken ct) =>
        {
            var id=Customer(http);
            var displayName=await db.Database.SqlQuery<string>(
                $"SELECT DisplayName AS [Value] FROM dbo.CustomerProfileNames WHERE UserId={id}").SingleOrDefaultAsync(ct);
            return Results.Ok(new{customerId=id,displayName,messengerLinks=Array.Empty<object>()});
        });
        routes.MapGet("/me/wallet",async (HttpContext http,KafeDbContext db,CancellationToken ct) =>
        {
            var result=await new CustomerWalletReader(db).ReadAsync(Customer(http),1,ct);
            if(result is null)return Error(404,"not_found");
            if(result.AvailableRial>long.MaxValue || result.ReservedRial>long.MaxValue || result.ReservedRial<0)
                return Error(503,"payment_unverified");
            return Results.Ok(new{availableRial=(long)result.AvailableRial,heldRial=(long)result.ReservedRial,currency="IRR"});
        });

        routes.MapPatch("/me",async (HttpContext http,KafeDbContext db,TimeProvider clock,CancellationToken ct) =>
        {
            var fields=await ReadFields(http.Request,ct);
            if(fields?.Count!=1 || !fields.TryGetValue("displayName",out var field) ||
                field.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))return Error(400,"invalid_request");
            var displayName=field.ValueKind==JsonValueKind.Null?null:field.GetString()!.Trim();
            if(displayName is not null && (displayName.Length is <2 or >80 || displayName.Any(c=>char.IsControl(c) ||
                c is '\u202A' or '\u202B' or '\u202C' or '\u202D' or '\u202E' or '\u2066' or '\u2067' or '\u2068' or '\u2069')))
                return Error(422,"invalid_request");
            var id=Customer(http);
            var now=clock.GetUtcNow();
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                IF {displayName} IS NULL DELETE dbo.CustomerProfileNames WHERE UserId={id}
                ELSE IF EXISTS(SELECT 1 FROM dbo.CustomerProfileNames WITH(UPDLOCK,HOLDLOCK) WHERE UserId={id})
                    UPDATE dbo.CustomerProfileNames SET DisplayName={displayName},UpdatedUtc={now} WHERE UserId={id}
                ELSE INSERT dbo.CustomerProfileNames(UserId,DisplayName,UpdatedUtc) VALUES({id},{displayName},{now});
                """,ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new{customerId=id,displayName,messengerLinks=Array.Empty<object>()});
        });
        MapInvoicePreview(routes,Customer);
    }
}
