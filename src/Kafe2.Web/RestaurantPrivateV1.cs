using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web.Api;

// Preview only; the stable V1 catalog and existing web sessions are not replaced.
public static partial class RestaurantPrivateV1
{
    public static void MapPreview(WebApplication app,bool enableOwnerModelSettings=false)
    {
        if (!app.Environment.IsEnvironment("V3LocalProbe"))
            throw new InvalidOperationException("V3 private HTTP preview is not a production route.");
        var routes = app.MapGroup("/api/v1");
        var actorKey = new object();
        routes.AddEndpointFilter(async (call, next) =>
        {
            var http = call.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (!Equals(http.Connection.RemoteIpAddress, IPAddress.Loopback) ||
                !string.Equals(http.Request.Host.Host, "127.0.0.1", StringComparison.Ordinal))
                return Error(403, "forbidden");
            var headers = http.Request.Headers.Authorization;
            if (headers.Count != 1 || !AuthenticationHeaderValue.TryParse(headers[0], out var header) ||
                !string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
                await http.RequestServices.GetRequiredService<CustomerSessions>()
                    .AuthenticateAsync(header.Parameter, http.RequestAborted) is not { } customer)
            {
                http.Response.Headers.WWWAuthenticate = "Bearer";
                return Error(401, "unauthenticated");
            }
            http.Items[actorKey] = customer.CustomerId;
            return await next(call);
        });
        Guid Customer(HttpContext http) => (Guid)http.Items[actorKey]!;
        MapDirectContract(routes,Customer);
        MapPurchaseGuidance(routes);
        MapRatings(app,routes,Customer);
        MapSupport(routes,Customer);
        MapVisitCredentials(routes,Customer);
        MapStaffVisitPreview(app);
        if(enableOwnerModelSettings) MapRestaurantModelSettings(app);
        MapInvoicePreview(routes,Customer);
        MapTransferPreview(routes,Customer);

        routes.MapDelete("/auth/session", async (HttpContext http,CustomerSessions sessions,CancellationToken ct) =>
        {
            // The common filter already checked one fresh central customer bearer.
            var token=AuthenticationHeaderValue.Parse(http.Request.Headers.Authorization[0]!).Parameter;
            await sessions.RevokeAsync(token,ct);
            return Results.NoContent();
        });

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
        routes.MapPost("/payments",async (HttpContext http,KafeDbContext db,TimeProvider clock,CancellationToken ct) =>
        {
            var key=http.Request.Headers["Idempotency-Key"];
            if(key.Count!=1 || key[0] is not {Length:>=16 and <=128} submission ||
                submission.Any(c=>!(char.IsAsciiLetterOrDigit(c)||c is '-' or '_')))return Error(400,"invalid_request");
            var field=await ReadFields(http.Request,ct);
            if(field?.Count!=1 || !field.TryGetValue("orderId",out var o) || o.ValueKind!=JsonValueKind.String ||
                !o.TryGetGuid(out var order)||order==Guid.Empty)return Error(400,"invalid_request");
            var reader=new CentralReservationPaymentReader(db,clock);
            var customer=Customer(http);
            var target=await reader.InitialPaymentAsync(customer,order,ct);
            if(target is null)return Error(404,"not_found");
            if(target.GatewayRial>0)
            {
                // In the isolated preview, a payment has one server-owned synthetic gateway attempt, regardless of retries.
                var flow=new CheckoutSandboxFlow(new PreviewCoreFactory(db.Database.GetConnectionString()!),clock);
                var outcome=await flow.BeginAsync(customer,target.Id,ct);
                if(outcome.Outcome is SandboxCheckoutOutcome.Missing or SandboxCheckoutOutcome.Forbidden)return Error(404,"not_found");
                if(outcome.Outcome!=SandboxCheckoutOutcome.Ready)return Error(409,"payment_unverified");
            }
            var result=await reader.PaymentAsync(customer,target.Id,ct);
            if(result is null)return Error(404,"not_found");
            return Results.Created("/api/v1/payments/"+target.Id,result);
        });

        routes.MapGet("/me",async (HttpContext http,KafeDbContext db,CancellationToken ct) =>
        {
            var id=Customer(http);
            var displayName=await db.Database.SqlQuery<string>(
                $"SELECT DisplayName AS [Value] FROM dbo.CustomerProfileNames WHERE UserId={id}").SingleOrDefaultAsync(ct);
            return Results.Ok(new{customerId=id,displayName,messengerLinks=Array.Empty<object>()});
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
        routes.MapGet("/me/wallet",async (HttpContext http,KafeDbContext db,CancellationToken ct) =>
        {
            var result=await new CustomerWalletReader(db).ReadAsync(Customer(http),1,ct);
            if(result is null)return Error(404,"not_found");
            if(result.AvailableRial>long.MaxValue || result.ReservedRial>long.MaxValue || result.ReservedRial<0)
                return Error(503,"payment_unverified");
            return Results.Ok(new{availableRial=(long)result.AvailableRial,heldRial=(long)result.ReservedRial,currency="IRR"});
        });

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
        routes.MapGet("/me/restaurant-invitations",
            async (HttpContext http, RestaurantWaitInvitationInbox inbox, CancellationToken ct) =>
                Results.Ok((await inbox.ReadAvailableAsync(Customer(http),ct)).Select(x => new
                {
                    x.InvitationId, x.BranchId, x.SeatId, x.PartySize,
                    startsUtc = x.StartsUtc.UtcDateTime,
                    expiresUtc = x.ExpiresUtc.UtcDateTime
                })));
        routes.MapPost("/me/restaurant-invitations/{invitationId}/accept", async (
            string invitationId, HttpContext http, RestaurantWaitInvitationCheckout checkout, CancellationToken ct) =>
        {
            if (!Guid.TryParseExact(invitationId,"D",out var invitation) || invitation==Guid.Empty ||
                !IdempotencyKey(http.Request,out var key)) return Error(400,"invalid_request");
            var p=await ReadFields(http.Request,ct);
            if (p?.Count!=3 || !p.TryGetValue("offerId",out var o) || o.ValueKind!=JsonValueKind.String ||
                !o.TryGetGuid(out var offer) || offer==Guid.Empty ||
                !p.TryGetValue("preferredCreditRial",out var c) || c.ValueKind!=JsonValueKind.Number ||
                !c.TryGetInt64(out var credit) || credit is <1 or >1_000_000_000 ||
                !p.TryGetValue("walletRequestedRial",out var w) || w.ValueKind!=JsonValueKind.Number ||
                !w.TryGetInt64(out var wallet) || wallet is <0 or >1_000_000_000)
                return Error(400,"invalid_request");

            var started=await checkout.StartAsync(Customer(http),invitation,key,offer,credit,wallet,ct);
            if (started is null) return Error(404,"not_found");
            return started.Outcome switch
            {
                CheckoutStartOutcome.Started or CheckoutStartOutcome.Replayed => Results.Ok(new
                {
                    started.BookingId, started.PaymentId, started.SeatId,
                    payableRial = started.TotalRial,
                    gatewayRial = started.GatewayRial
                }),
                CheckoutStartOutcome.ChangedRequest => Error(409,"idempotency_conflict"),
                CheckoutStartOutcome.CapacityUnavailable => Error(409,"unavailable_capacity"),
                CheckoutStartOutcome.FinanceSetupMissing => Error(503,"payment_unverified"),
                _ => Error(422,"invalid_request")
            };
        });
    }

    private sealed class PreviewCoreFactory(string connection):IDbContextFactory<KafeDbContext>
    {
        public KafeDbContext CreateDbContext()=>new(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer(connection).Options);
    }

    internal static async Task<Dictionary<string, JsonElement>?> ReadFields(HttpRequest request, CancellationToken ct, int maxBytes=512)
    {
        if (!request.HasJsonContentType() || (request.ContentLength is <=0 || request.ContentLength>maxBytes)) return null;
        using var body = new MemoryStream(maxBytes+1);
        var buffer = new byte[maxBytes+1];
        while (body.Length <= maxBytes)
        {
            var count = await request.Body.ReadAsync(buffer.AsMemory(0,maxBytes+1-(int)body.Length),ct);
            if (count == 0) break;
            body.Write(buffer,0,count);
        }
        if (body.Length==0 || body.Length>maxBytes) return null;
        try
        {
            using var document = JsonDocument.Parse(body.GetBuffer().AsMemory(0,(int)body.Length),new() { MaxDepth=4 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            var fields = new Dictionary<string,JsonElement>(StringComparer.Ordinal);
            foreach (var field in document.RootElement.EnumerateObject())
                if (!fields.TryAdd(field.Name,field.Value.Clone())) return null;
            return fields;
        }
        catch (JsonException) { return null; }
    }

    private static bool IdempotencyKey(HttpRequest request,out Guid key)
    {
        key=Guid.Empty;
        var values=request.Headers["Idempotency-Key"];
        return values.Count==1 && Guid.TryParseExact(values[0],"D",out key) && key!=Guid.Empty;
    }

    internal static IResult Error(int status,string code) => Results.Problem(
        statusCode:status,title:code,type:"about:blank",extensions:new Dictionary<string,object?> { ["code"] = code });
}
