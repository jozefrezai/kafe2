using System.Threading.RateLimiting;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web.Api;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Shared role-bound pages. Session endpoints require the corresponding services and HTTPS.</summary>
internal static class Ui13OrganizationPortal
{
    internal const string MarketerCookie = "__Host-kafe2-ui13-marketer";
    private sealed record Credentials(string? Login, string? Password, string? Code, bool RememberBrowser);
    private sealed record Recovery(string? Login, string? BackupCode, string? Code, string? NewPassword);
    internal static bool IsPage(PathString path) => path.Value is "/admin/login" or "/marketer/login" or "/owner/login";
    internal static bool IsAsset(PathString path) => path.Value is "/ui13-organization.js" or "/ui13-marketer-operations.js" or "/ui13-owner-invitation.js" or "/ui13-owner-identity.js" or "/ui13-marketer-registration.js" or "/ui13-commission-policy-editor.js" or "/ui13-owner-operations.js" or "/ui13-owner-plan-readonly.js" or "/discovery.css" or
        "/ops-panels.css" or "/typography.css" or "/ui13-ocean.css" or "/cafe-icon.svg" or "/ui13-login-icon-cup.svg" or "/ui13-brand.js" or "/ui13-manager-appearance.js" or "/ui13-manager-admission.js" or "/ui13-manager-ratings.js" or "/ui13-manager-no-show-refunds.js" or "/ui13-manager-invoice-disputes.js" or "/ui13-manager-map-readiness.js" or "/ui13-manager-marketer-assignments.js" or "/ui13-manager-commission-tiers.js" or "/ui13-manager-offer-floor.js" or "/ui13-manager-report-layout.js" or "/ui13-neighborhood-map.js" or "/maps/bushehr-streets.json" ||
        (path.StartsWithSegments("/fonts") && path.Value!.EndsWith(".woff2", StringComparison.Ordinal));
    internal static bool IsBrowserRoute(PathString path) => IsPage(path) || IsAsset(path) ||
        path.StartsWithSegments("/ui13/organization") || path.StartsWithSegments("/ui13/appearance");

    internal static void Map(WebApplication app, bool acceptance = true)
    {
        if (acceptance && !app.Environment.IsEnvironment("AuthorizedClientAcceptance"))
            throw new InvalidOperationException("The browser proof requires the isolated HTTPS profile.");
        Ui13ManagerAppearance.MapPublic(app);
        var routes = app.MapGroup("/ui13/organization");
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
        var services = app.Services.GetRequiredService<IServiceProviderIsService>();
        var ready = acceptance || (services.IsService(typeof(KafeDbContext)) &&
            services.IsService(typeof(OrganizationSessions)));
        var pendingOwnerEnabled = ready && !acceptance && PendingOwnerOnboardingGate.IsEnabled(services);
        using var root = app.Environment.WebRootFileProvider.GetFileInfo("ui13-organization.html").CreateReadStream();
        using var reader = new StreamReader(root);
        var page = reader.ReadToEnd();
        var limiter = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = 12, QueueLimit = 0, Window = TimeSpan.FromMinutes(1), AutoReplenishment = true
        });
        app.Lifetime.ApplicationStopped.Register(limiter.Dispose);
        var recoveryLimiter = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = 12, QueueLimit = 0, Window = TimeSpan.FromMinutes(1), AutoReplenishment = true
        });
        app.Lifetime.ApplicationStopped.Register(recoveryLimiter.Dispose);

        if (!acceptance)
        {
            app.MapGet("/enter", (HttpContext http) =>
            {
                http.Response.Headers.CacheControl = "private, no-store";
                if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
                using var entryStream = app.Environment.WebRootFileProvider.GetFileInfo("ui13-enter.html").CreateReadStream();
                using var entryReader = new StreamReader(entryStream);
                var entry = entryReader.ReadToEnd();
                return Results.Content(ready ? entry.Replace("data-ready=\"false\"", "data-ready=\"true\"", StringComparison.Ordinal) : entry,
                    "text/html; charset=utf-8");
            });
        }

        if (!ready)
            routes.MapPost("/signin", () => PortalAvailability.Unavailable());
        else
            routes.MapPost("/signin", async (Credentials value, OrganizationSessions sessions, HttpContext http, CancellationToken ct) =>
            {
                using var permit = limiter.AttemptAcquire();
                if (!permit.IsAcquired) return Results.StatusCode(429);
                if (value.Login is not { Length: >=1 and <=256 } ||
                    value.Password is not { Length: >=1 and <=256 } || value.Code is not { Length: 6 })
                    return Results.Unauthorized();
                var result = await sessions.SignInForSinglePortalAsync(value.Login.Trim().ToUpperInvariant(),
                    value.Password, value.Code, ct);
                if (result.Bearer is null || result.ExpiresUtc is not { } expiration) return Results.Unauthorized();
                var destination = result.SinglePortal switch
                {
                    OrganizationPortalRole.Manager => "manager",
                    OrganizationPortalRole.Marketer => "marketer",
                    OrganizationPortalRole.Owner => "owner",
                    _ => null
                };
                var remaining = expiration - TimeProvider.System.GetUtcNow();
                if (destination is null || remaining <= TimeSpan.Zero) return Results.Unauthorized();
                var cookieName = destination == "marketer" ? MarketerCookie : "__Host-kafe2-ui13-" + destination;
                await sessions.RevokeAsync(http.Request.Cookies[cookieName], ct);
                http.Response.Cookies.Append(cookieName, result.Bearer, new CookieOptions
                {
                    Path = "/", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict,
                    MaxAge = value.RememberBrowser ? remaining : null
                });
                return Results.Ok(new { role = destination });
            });

        foreach (var (key, path, title, role) in new[]
        {
            ("manager", "/admin/login", "مدیر", OrganizationPortalRole.Manager),
            ("marketer", "/marketer/login", "بازاریاب", OrganizationPortalRole.Marketer),
            ("owner", "/owner/login", "کافه‌دار", OrganizationPortalRole.Owner)
        })
        {
            var html = page.Replace("{{role}}", title, StringComparison.Ordinal)
                .Replace("{{roleKey}}", key, StringComparison.Ordinal);
            if (ready && role == OrganizationPortalRole.Marketer)
                html = html.Replace("</body>", """<script type="module" src="/ui13-marketer-operations.js"></script></body>""",
                    StringComparison.Ordinal);
            if (ready && !acceptance && role == OrganizationPortalRole.Owner)
                html = html.Replace("</body>", """<script type="module" src="/ui13-owner-invitation.js"></script></body>""",
                    StringComparison.Ordinal);
            if (pendingOwnerEnabled &&
                role is OrganizationPortalRole.Marketer or OrganizationPortalRole.Owner)
            {
                html = html.Replace($"data-role=\"{key}\"", $"data-role=\"{key}\" data-pending-owner-onboarding=\"true\"" ,StringComparison.Ordinal);
                if(role==OrganizationPortalRole.Marketer)
                    html = html.Replace("</body>", """<script type="module" src="/ui13-marketer-registration.js"></script></body>""",
                        StringComparison.Ordinal);
            }
            if (ready && !acceptance && Ui13CommissionPolicyEditor.Accepted &&
                role is OrganizationPortalRole.Marketer or OrganizationPortalRole.Manager)
            {
                html = html.Replace($"data-role=\"{key}\"", $"data-role=\"{key}\" data-commission-policy-editor=\"true\"" ,StringComparison.Ordinal)
                    .Replace("</body>", """<script type="module" src="/ui13-commission-policy-editor.js"></script></body>""",
                        StringComparison.Ordinal);
            }
            var cookie = role == OrganizationPortalRole.Marketer ? MarketerCookie : "__Host-kafe2-ui13-" + key;
            CookieOptions Cookie(TimeSpan? age = null) =>
                new() { Path = "/", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = age };
            app.MapGet(path, (HttpContext http) =>
            {
                http.Response.Headers.CacheControl = "private, no-store";
                return Results.Content(ready && http.Request.IsHttps ? html : PortalAvailability.Disabled(html), "text/html; charset=utf-8");
            });
            var area = routes.MapGroup("/" + key);
            if (!ready) { PortalAvailability.MapUnavailable(area); continue; }
            area.MapPost("/signin", async (Credentials value, OrganizationSessions sessions, HttpContext http, CancellationToken ct) =>
            {
                using var permit = limiter.AttemptAcquire();
                if (!permit.IsAcquired) return Results.StatusCode(429);
                if (value.Login is not { Length: >=1 and <=256 } ||
                    value.Password is not { Length: >=1 and <=256 } || value.Code is not { Length: 6 })
                    return Results.Unauthorized();
                var result = await sessions.SignInForPortalAsync(value.Login.Trim().ToUpperInvariant(),
                    value.Password, value.Code, role, ct);
                if (result.Bearer is null || result.ExpiresUtc is not { } expiration) return Results.Unauthorized();
                var remaining = expiration - TimeProvider.System.GetUtcNow();
                if (remaining <= TimeSpan.Zero) return Results.Unauthorized();
                await sessions.RevokeAsync(http.Request.Cookies[cookie], ct);
                http.Response.Cookies.Append(cookie, result.Bearer, Cookie(value.RememberBrowser ? remaining : null));
                return Results.NoContent();
            });
            area.MapPost("/recover", async (Recovery value, OrganizationSessions sessions, HttpContext http, CancellationToken ct) =>
            {
                using var permit = recoveryLimiter.AttemptAcquire();
                if (!permit.IsAcquired) return Results.StatusCode(429);
                if (value.Login is not { Length: >=1 and <=256 } || value.BackupCode is not { Length: 64 } ||
                    value.Code is not { Length: 6 } || value.NewPassword is not { Length: >=14 and <=128 } ||
                    !await sessions.RecoverPortalPasswordAsync(value.Login.Trim().ToUpperInvariant(),
                        value.BackupCode, value.Code, value.NewPassword, role, ct))
                    return Results.Unauthorized();
                // Recovery never issues a session. The user must sign in again with MFA.
                return Results.NoContent();
            });
            area.MapGet("/sessions", async (OrganizationSessions sessions, HttpContext http, CancellationToken ct) =>
            {
                var token = http.Request.Cookies[cookie];
                if (await sessions.AuthenticateForPortalAsync(token, role, ct) is null)
                {
                    if (token is not null) http.Response.Cookies.Delete(cookie, Cookie());
                    return Results.Unauthorized();
                }
                var active = await sessions.ListActiveAsync(token, ct);
                if (active is not null && active.Any(s => s.IsCurrent) &&
                    await sessions.LastSuccessfulLoginAsync(token, ct) is { } lastLogin)
                    return Results.Ok(new { sessions = active, lastSuccessfulLoginUtc = lastLogin });
                http.Response.Cookies.Delete(cookie, Cookie());
                return Results.Unauthorized();
            });
            area.MapPost("/revoke-others", async (OrganizationSessions sessions, HttpContext http, CancellationToken ct) =>
            {
                var token = http.Request.Cookies[cookie];
                if (await sessions.AuthenticateForPortalAsync(token, role, ct) is null) return Results.Unauthorized();
                var count = await sessions.RevokeOthersAsync(token, ct);
                return count is null ? Results.Unauthorized() : Results.Ok(new { revoked = count.Value });
            });
            area.MapGet("/alternate-roles", async (OrganizationSessions sessions, HttpContext http, CancellationToken ct) =>
            {
                var roles = await sessions.ListPortalRolesAsync(http.Request.Cookies[cookie], role, ct);
                if (roles is null) return Results.Unauthorized();
                // Only expose supported destinations. A link does not mint a different session.
                var alternatives = roles.Select(r => r switch {
                    OrganizationPortalRole.Manager => "/admin/login",
                    OrganizationPortalRole.Marketer => "/marketer/login",
                    OrganizationPortalRole.Owner => "/owner/login",
                    _ => throw new InvalidOperationException("Unsupported organization role.")
                });
                return Results.Ok(alternatives);
            });
            if (role == OrganizationPortalRole.Manager) Ui13ManagerReports.Map(area, cookie);
            if (role == OrganizationPortalRole.Manager) Ui13ManagerAppearance.Map(area, cookie);
            if (role == OrganizationPortalRole.Manager) Ui13ManagerAdmission.Map(area, cookie);
            if (role == OrganizationPortalRole.Manager) Ui13ManagerOfferFloor.Map(area, cookie);
            if (role == OrganizationPortalRole.Manager) Ui13ManagerRegions.Map(area, cookie);
            if (role == OrganizationPortalRole.Manager) Ui13ManagerGatewayConfiguration.Map(area, cookie);
            if (role == OrganizationPortalRole.Manager) Ui13ManagerMarketerAssignments.Map(area, cookie);
            if (role == OrganizationPortalRole.Manager) Ui13ManagerCommissionTiers.Map(area, cookie);
            if (role == OrganizationPortalRole.Marketer) Ui13MarketerOperations.Map(area,pendingOwnerEnabled);
            Ui13CommissionPolicyEditor.Map(area,cookie,role);
            if (role == OrganizationPortalRole.Owner)
            {
                Ui13OwnerOperations.Map(area, cookie);
                area.MapGet("/branches", async (OrganizationSessions sessions, KafeDbContext db, HttpContext http, CancellationToken ct) =>
                {
                    if (await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], role, ct) is not { } actor)
                        return Results.Unauthorized();
                    return Results.Ok(await (from branch in db.Branches.AsNoTracking()
                        join business in db.Businesses.AsNoTracking() on branch.BusinessId equals business.Id
                        where business.OwnerId == actor.UserId
                        orderby branch.Name, branch.Id
                        select new { branch.Id, branch.Name }).Take(100).ToListAsync(ct));
                });
                area.MapGet("/branches/{branchId:guid}", async (Guid branchId, OrganizationSessions sessions, KafeDbContext db,
                    HttpContext http, CancellationToken ct) =>
                {
                    if (await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], role, ct) is not { } actor)
                        return Results.Unauthorized();
                    var branchProfile = await (from branch in db.Branches.AsNoTracking()
                        join business in db.Businesses.AsNoTracking() on branch.BusinessId equals business.Id
                        where branch.Id == branchId && business.OwnerId == actor.UserId
                        select new { branch.Name, isPublic = !branch.IsSuspended && branch.BusinessReview == Kafe2.Domain.Trading.ReviewState.Accepted &&
                            branch.MapReview == Kafe2.Domain.Trading.ReviewState.Accepted &&
                            branch.OwnerAcceptance == Kafe2.Domain.Trading.ReviewState.Accepted &&
                            branch.Latitude.HasValue && branch.Longitude.HasValue }).SingleOrDefaultAsync(ct);
                    return branchProfile is null ? Results.NotFound() : Results.Ok(branchProfile);
                });
            }
            area.MapPost("/signout", async (OrganizationSessions sessions, HttpContext http, CancellationToken ct) =>
            {
                await sessions.RevokeAsync(http.Request.Cookies[cookie], ct);
                http.Response.Cookies.Delete(cookie, Cookie());
                return Results.NoContent();
            });
        }
    }
}
