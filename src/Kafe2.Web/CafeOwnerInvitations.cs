using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

// Pending invitations never create an organization session. Only the invitation
// record selects the editable branch; the submitted profile has no branch field.
internal static class CafeOwnerInvitations
{
    private const string Cookie = "__Host-kafe2-invitation";
    private const string Prefix = "/api/discovery/cafe-enrollment";
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record Invite(Guid BranchId, string? Login, string? Temporary);
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record Credentials(string? Login, string? Password);
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record Profile(string? OwnerName, string? ContactPhone, string? Description);

    internal static void Map(WebApplication app)
    {
        var routes = app.MapGroup(Prefix);
        var services = app.Services.GetRequiredService<IServiceProviderIsService>();
        if (!services.IsService(typeof(KafeDbContext)) || !services.IsService(typeof(OrganizationSessions)))
        {
            PortalAvailability.MapUnavailable(routes);
            return;
        }
        var protector = new EphemeralDataProtectionProvider().CreateProtector("Kafe2.OwnerInvitation.v1");
        string? Token(HttpContext http)
        {
            if (http.Request.Cookies[Cookie] is not { } ticket) return null;
            try { return protector.Unprotect(ticket); }
            catch (CryptographicException) { return null; }
        }
        static CookieOptions Options() => new()
        {
            Path = "/", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict
        };
        var limiter = new FixedWindowRateLimiter(new()
        {
            PermitLimit = 12, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
        });
        app.Lifetime.ApplicationStopped.Register(limiter.Dispose);
        routes.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            if (!HttpMethods.IsGet(http.Request.Method) &&
                (!http.Request.HasJsonContentType() || !string.Equals(http.Request.Headers.Origin.ToString(),
                    $"https://{http.Request.Host.Value}", StringComparison.Ordinal))) return Results.StatusCode(403);
            var db = http.RequestServices.GetRequiredService<KafeDbContext>();
            if (!db.Database.IsSqlServer()) return PortalAvailability.Unavailable();
            try
            {
                var available = await db.Database.SqlQuery<int>($"""
                    SELECT CASE WHEN OBJECT_ID(N'dbo.CafeOwnerEnrollmentDrafts',N'U') IS NULL THEN 0 ELSE 1 END AS [Value]
                    """).SingleAsync(http.RequestAborted);
                if (available != 1) return PortalAvailability.Unavailable();
                return await next(context);
            }
            catch (SqlException) { return PortalAvailability.Unavailable(); }
        });

        routes.MapPost("/issue", async Task<IResult> (Invite input, OrganizationSessions sessions,
            CafeOwnerEnrollmentStore store, HttpContext http, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[Ui13OrganizationPortal.MarketerCookie],
                OrganizationPortalRole.Marketer, ct);
            if (actor is null) return Results.Unauthorized();
            return await store.IssueAsync(actor.UserId, input.BranchId, input.Login, input.Temporary, ct) switch
            {
                CafeEnrollmentResult.Saved => Results.NoContent(),
                CafeEnrollmentResult.Conflict => Results.Conflict(),
                CafeEnrollmentResult.Forbidden => Results.StatusCode(403),
                _ => Results.BadRequest()
            };
        });
        routes.MapPost("/signin", async Task<IResult> (Credentials input, CafeOwnerEnrollmentStore store,
            HttpContext http, CancellationToken ct) =>
        {
            using var permit = limiter.AttemptAcquire();
            if (!permit.IsAcquired) return Results.StatusCode(429);
            var session = await store.SignInAsync(input.Login, input.Password, ct);
            if (session is null) return Results.Unauthorized();
            await store.LogoutAsync(Token(http), ct);
            var options = Options();
            options.MaxAge = TimeSpan.FromMinutes(30);
            http.Response.Cookies.Append(Cookie, protector.Protect(session.Token), options);
            return Results.Ok(new { session.BranchId });
        });
        routes.MapGet("/profile", async Task<IResult> (CafeOwnerEnrollmentStore store, HttpContext http, CancellationToken ct) =>
            await store.ReadAsync(Token(http), ct) is { } profile ? Results.Ok(profile) : Results.Unauthorized());
        routes.MapPost("/profile", async Task<IResult> (Profile input, CafeOwnerEnrollmentStore store,
            HttpContext http, CancellationToken ct) =>
        {
            var token = Token(http);
            if (await store.ReadAsync(token, ct) is null) return Results.Unauthorized();
            return await store.SaveAsync(token, input.OwnerName, input.ContactPhone, input.Description, ct)
                ? Results.Ok(new { saved = true }) : Results.BadRequest();
        });
        routes.MapPost("/logout", async (CafeOwnerEnrollmentStore store, HttpContext http, CancellationToken ct) =>
        {
            await store.LogoutAsync(Token(http), ct);
            http.Response.Cookies.Delete(Cookie, Options());
            return Results.NoContent();
        });
    }
}
