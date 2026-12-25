using System.Collections.Concurrent;
using System.Security.Cryptography;
using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;

namespace Kafe2.Web;

// Registered only under the independent local TLS and database guard. Never sends a real message.
public sealed class Ui13CustomerAcceptanceDelivery : ICustomerCodeSender
{
    internal const string FixturePhone = "+12025550183"; // Fictional NANP 555-0100..0199 range.
    private readonly ConcurrentDictionary<Guid, (string Code, DateTimeOffset Expires)> pending = new();

    public Task SendAsync(Guid deliveryId, string destination, string code, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var now = TimeProvider.System.GetUtcNow();
        foreach (var item in pending)
            if (item.Value.Expires <= now) pending.TryRemove(item.Key, out _);
        if (destination != FixturePhone || !pending.TryAdd(deliveryId, (code, now.AddMinutes(5))))
            throw new InvalidOperationException("Delivery is limited to the independent customer fixture.");
        return Task.CompletedTask;
    }

    // Test harness reads once in process. There is intentionally no HTTP endpoint for this.
    public string? Take(Guid id) => pending.TryRemove(id, out var item) && item.Expires > TimeProvider.System.GetUtcNow() ? item.Code : null;
}

internal static class Ui13CustomerPortal
{
    private const string Cookie = "__Host-kafe2-ui13-customer";
    private sealed record StartRequest(string? Mobile);
    private sealed record VerifyRequest(Guid ChallengeId, string? Code, bool RememberBrowser, string? Mobile = null);

    internal static bool IsPage(PathString p) => p.Value is "/login";
    internal static bool IsAsset(PathString p) => p.Value is "/ui13-customer.js" or "/ui13-step09-mobile-nav.mjs";
    internal static bool IsEndpoint(PathString p) => p.StartsWithSegments("/ui13/customer");

    internal static void Register(IServiceCollection services)
    {
        var proofKey = RandomNumberGenerator.GetBytes(32);
        var identityKey = RandomNumberGenerator.GetBytes(32);
        services.AddSingleton<Ui13CustomerAcceptanceDelivery>();
        services.AddScoped<CustomerOtpCodes>(p => new(p.GetRequiredService<KafeDbContext>(), TimeProvider.System,
            p.GetRequiredService<Ui13CustomerAcceptanceDelivery>(), proofKey));
        services.AddScoped<CustomerSessions>(p => new(p.GetRequiredService<KafeDbContext>(), TimeProvider.System,
            p.GetRequiredService<CustomerOtpCodes>(), identityKey));
    }

    internal static void Map(WebApplication app, bool acceptance = true)
    {
        if (acceptance && !app.Environment.IsEnvironment("AuthorizedClientAcceptance"))
            throw new InvalidOperationException("Customer browser acceptance requires the independent HTTPS profile.");
        var services = app.Services.GetRequiredService<IServiceProviderIsService>();
        var ready = acceptance || (services.IsService(typeof(KafeDbContext)) &&
            services.IsService(typeof(CustomerSessions)) && services.IsService(typeof(CustomerOtpCodes)) && services.IsService(typeof(ICustomerCodeSender)));
        using var root = app.Environment.WebRootFileProvider.GetFileInfo("ui13-customer.html").CreateReadStream();
        using var reader = new StreamReader(root);
        var page = reader.ReadToEnd();
        app.MapGet("/login", (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!ready || !http.Request.IsHttps) return Results.Content(PortalAvailability.Disabled(page), "text/html; charset=utf-8");
            // The read-only history section exists only in the ready ordinary cookie portal.
            var rendered = !acceptance ? page.Replace("id=\"customer-reservation-history\" data-enabled=\"false\"",
                "id=\"customer-reservation-history\" data-enabled=\"true\"", StringComparison.Ordinal) : page;
            // This notice module is read-only and available solely in the ordinary ready portal.
            if (!acceptance && services.IsService(typeof(TimeProvider)))
                rendered = rendered.Replace("<body class=\"ops-page\">", "<body class=\"ops-page\" data-operational-notices=\"true\" data-customer-wallet=\"true\" data-customer-favorites=\"true\" data-customer-initial-purchases=\"true\" data-customer-support=\"true\">", StringComparison.Ordinal);
            return Results.Content(rendered, "text/html; charset=utf-8");
        });
        var routes = app.MapGroup("/ui13/customer");
        if (!ready) { PortalAvailability.MapUnavailable(routes); return; }
        routes.AddEndpointFilter(async (call, next) =>
        {
            var http = call.HttpContext;
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            if (!HttpMethods.IsGet(http.Request.Method) &&
                !string.Equals(http.Request.Headers.Origin.ToString(), $"https://{http.Request.Host.Value}", StringComparison.Ordinal))
                return Results.StatusCode(403);
            return await next(call);
        });
        routes.MapPost("/challenge", async (StartRequest input, CustomerOtpCodes codes, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Mobile) || acceptance && input.Mobile != Ui13CustomerAcceptanceDelivery.FixturePhone)
                return Results.UnprocessableEntity();
            var issued = await codes.IssueAsync(input.Mobile, ct);
            if (issued.Outcome == CustomerCodeSendOutcome.Throttled) return Results.StatusCode(429);
            return issued.Outcome == CustomerCodeSendOutcome.Sent && issued.ChallengeId is { } id
                ? Results.Ok(new { challengeId = id }) : Results.StatusCode(503);
        });
        routes.MapPost("/signin", async (VerifyRequest input, CustomerSessions sessions, HttpContext http, CancellationToken ct) =>
        {
            if (input.ChallengeId == Guid.Empty || input.Code is not { Length: 6 } || !input.Code.All(char.IsAsciiDigit))
                return Results.Unauthorized();
            var mobile = acceptance ? Ui13CustomerAcceptanceDelivery.FixturePhone : input.Mobile;
            if (string.IsNullOrWhiteSpace(mobile)) return Results.Unauthorized();
            var result = await sessions.SignInAsync(input.ChallengeId, mobile, input.Code, ct);
            if (result.Outcome != CustomerSessionOutcome.Issued || result.BearerToken is null || result.ExpiresUtc is not { } expiration)
                return Results.Unauthorized();
            var age = expiration - TimeProvider.System.GetUtcNow();
            if (age <= TimeSpan.Zero) return Results.Unauthorized();
            await sessions.RevokeAsync(http.Request.Cookies[Cookie], ct);
            http.Response.Cookies.Append(Cookie, result.BearerToken, Options(input.RememberBrowser ? age : null));
            return Results.NoContent();
        });
        // A verified, isolated owner account must finish organizational enrollment
        // before any customer role transition can be enabled in the normal portal.
        routes.MapPost("/cafe-registration-consent", () => PortalAvailability.Unavailable());
        routes.MapGet("/session", async (CustomerSessions sessions, HttpContext http, CancellationToken ct) =>
            await sessions.AuthenticateAsync(http.Request.Cookies[Cookie], ct) is null
                ? Results.Unauthorized() : Results.NoContent());
        routes.MapGet("/sessions", async (CustomerSessions sessions, HttpContext http, CancellationToken ct) =>
        {
            var token=http.Request.Cookies[Cookie];
            var devices=await sessions.ListActiveAsync(token,ct);
            if (devices is not null && devices.Any(s => s.IsCurrent) &&
                await sessions.LastSuccessfulLoginAsync(token, ct) is { } lastLogin)
                return Results.Ok(new { sessions = devices, lastSuccessfulLoginUtc = lastLogin });
            if (token is not null) http.Response.Cookies.Delete(Cookie, Options());
            return Results.Unauthorized();
        });
        // Only the ordinary, ready cookie portal gets this read-only route. The authorized native acceptance
        // profile and legacy sandbox retain their own separate route families.
        if (!acceptance)
            routes.MapGet("/reservation-history", (CustomerSessions sessions, KafeDbContext db, TimeProvider clock, HttpContext http, CancellationToken ct) =>
                Ui13CustomerReservationHistory.HandleAsync(http, http.Request.Cookies[Cookie], clock, sessions.AuthenticateAsync,
                    new Kafe2.Infrastructure.RestaurantWeb.CentralReservationHistoryReader(db,clock).ListAsync, ct));
        if (!acceptance && services.IsService(typeof(TimeProvider))) Ui13CustomerWallet.Map(routes,Cookie);
        if (!acceptance && services.IsService(typeof(TimeProvider))) Ui13CustomerFavorites.Map(routes,Cookie);
        if (!acceptance && services.IsService(typeof(TimeProvider))) Ui13CustomerInitialPurchases.Map(routes,Cookie);
        if (!acceptance && services.IsService(typeof(TimeProvider))) Ui13CustomerSupport.Map(routes,Cookie);
        routes.MapPost("/revoke-others", async (CustomerSessions sessions, HttpContext http, CancellationToken ct) =>
        {
            var count=await sessions.RevokeOthersAsync(http.Request.Cookies[Cookie],ct);
            return count is null ? Results.Unauthorized() : Results.Ok(new { revoked=count.Value });
        });

        routes.MapPost("/signout", async (CustomerSessions sessions, HttpContext http, CancellationToken ct) =>
        {
            await sessions.RevokeAsync(http.Request.Cookies[Cookie], ct);
            http.Response.Cookies.Delete(Cookie, Options());
            return Results.NoContent();
        });
    }

    private static CookieOptions Options(TimeSpan? age = null) =>
        new() { Path = "/", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = age };
}
