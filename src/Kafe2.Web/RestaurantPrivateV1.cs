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
    public static void MapPreview(WebApplication app,bool enableOwnerModelSettings=false,bool useExistingCatalog=false,
        Func<HttpContext,KafeDbContext,string?>? webSession=null,Func<KafeDbContext,CustomerSessions>? webSessions=null)
    {
        if (!app.Environment.IsEnvironment("V3LocalProbe"))
            throw new InvalidOperationException("V3 private HTTP preview is not a production route.");
        var routes = app.MapGroup("/api/v1");
        var actorKey = new object();
        var tokenKey = new object();
        routes.AddEndpointFilter(async (call, next) =>
        {
            var http = call.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (!Equals(http.Connection.RemoteIpAddress, IPAddress.Loopback) ||
                !string.Equals(http.Request.Host.Host, "127.0.0.1", StringComparison.Ordinal))
                return Error(403, "forbidden");
            var headers = http.Request.Headers.Authorization;
            var core=http.RequestServices.GetRequiredService<KafeDbContext>();
            var sessions=webSessions?.Invoke(core)??http.RequestServices.GetRequiredService<CustomerSessions>();
            string? token=null;
            if(headers.Count==0 && webSession is not null)
            {
                if(!HttpMethods.IsGet(http.Request.Method) &&
                    (http.Request.Headers.Origin.Count!=1 || http.Request.Headers.Origin[0]!=$"http://{http.Request.Host.Value}"))
                    return Error(403,"forbidden");
                token=webSession(http,core);
            }
            else if(headers.Count==1 && AuthenticationHeaderValue.TryParse(headers[0],out var header) &&
                string.Equals(header.Scheme,"Bearer",StringComparison.OrdinalIgnoreCase))
                token=header.Parameter;
            if(await sessions.AuthenticateAsync(token,http.RequestAborted) is not { } customer)
            {
                http.Response.Headers.WWWAuthenticate = "Bearer";
                return Error(401, "unauthenticated");
            }
            http.Items[actorKey] = customer.CustomerId;
            http.Items[tokenKey]=token;
            return await next(call);
        });
        Guid Customer(HttpContext http) => (Guid)http.Items[actorKey]!;
        MapDirectContract(routes,Customer);
        MapPurchaseGuidance(routes);
        MapRatings(app,routes,Customer,!useExistingCatalog);
        MapSupport(routes,Customer);
        MapVisitCredentials(routes,Customer);
        MapStaffVisitPreview(app);
        if(enableOwnerModelSettings) MapRestaurantModelSettings(app);
        MapCentralCustomerRecords(routes,Customer);
        MapTransferPreview(routes,Customer);

        routes.MapDelete("/auth/session", async (HttpContext http,KafeDbContext db,CancellationToken ct) =>
        {
            // The common filter already checked one fresh central customer bearer.
            var token=(string?)http.Items[tokenKey];
            var sessions=webSessions?.Invoke(db)??http.RequestServices.GetRequiredService<CustomerSessions>();
            await sessions.RevokeAsync(token,ct);
            return Results.NoContent();
        });

        MapSyntheticPaymentStart(routes,Customer);

        MapLocationConsent(routes,Customer);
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
    private static void MapSyntheticPaymentStart(RouteGroupBuilder routes,Func<HttpContext,Guid> Customer)
    {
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
    }
}
