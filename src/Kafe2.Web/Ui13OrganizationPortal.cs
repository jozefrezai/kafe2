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

    internal static void Map(WebApplication app, bool acceptance = true, bool initialOrganizationOnly = false) =>
        MapCore(app,acceptance,initialOrganizationOnly,null);

    internal static void MapInitialStage(WebApplication app,StageInitialOrganizationActivation.Verified activation)
    {
        if(!InitialLeaseReady(activation,DateTimeOffset.UtcNow))
            throw new InvalidOperationException("Initial stage requires actual verified activation evidence.");
        MapCore(app,false,true,activation);
    }
    private static bool InitialLeaseReady(StageInitialOrganizationActivation.Verified? activation,DateTimeOffset now)=>
        StageInitialOrganizationActivation.PinsReady&&activation is {Actual:true}&&activation.IsFresh(now);

    private static void MapCore(WebApplication app,bool acceptance,bool initialOrganizationOnly,
        StageInitialOrganizationActivation.Verified? initialActivation)
    {
        if (initialOrganizationOnly && acceptance) throw new InvalidOperationException("Initial organization-only UI requires normal portal mode.");
        if (acceptance && !app.Environment.IsEnvironment("AuthorizedClientAcceptance"))
            throw new InvalidOperationException("The browser proof requires the isolated HTTPS profile.");
        Ui13ManagerAppearance.MapPublic(app);
        var routes = app.MapGroup("/ui13/organization");
        routes.AddEndpointFilter(async (call, next) =>
        {
            var http = call.HttpContext;
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            // The three-argument Map renderer may display HTML for local fixtures, never
            // initial-stage APIs without the independently verified actual activation object.
            if(initialOrganizationOnly&&!InitialLeaseReady(initialActivation,DateTimeOffset.UtcNow))
                return PortalAvailability.Unavailable();
            if (!HttpMethods.IsGet(http.Request.Method) &&
                !string.Equals(http.Request.Headers.Origin.ToString(), $"https://{http.Request.Host.Value}", StringComparison.Ordinal))
                return Results.StatusCode(403);
            return await next(call);
        });
        var services = app.Services.GetRequiredService<IServiceProviderIsService>();
        var ready = acceptance || (services.IsService(typeof(KafeDbContext)) &&
            services.IsService(typeof(OrganizationSessions)));
        var pendingOwnerEnabled = ready && !acceptance && !initialOrganizationOnly && PendingOwnerOnboardingGate.IsEnabled(services);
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
                if (initialOrganizationOnly)
                    entry = entry.Replace("<a href=\"/\">بازگشت به نقشه</a>", "<p>در این مرحله فقط ورود سازمانی و نشست‌ها آزمایش می‌شوند؛ نقشهٔ عمومی هنوز فعال نیست.</p>", StringComparison.Ordinal)
                        .Replace("<a class=\"customer\" href=\"/login\">ورود مشتری با شمارهٔ همراه و کد پیامکی</a>", "<p>ورود مشتری در این مرحله فعال نیست.</p>", StringComparison.Ordinal);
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
                if (destination is null || result.SinglePortal is not { } signedRole || remaining <= TimeSpan.Zero ||
                    !OrganizationSessions.IsPortalBearer(result.Bearer, signedRole)) return Results.Unauthorized();
                var cookieName = destination == "marketer" ? MarketerCookie : "__Host-kafe2-ui13-" + destination;
                await sessions.RevokeForPortalAsync(http.Request.Cookies[cookieName], signedRole, ct);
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
            if (initialOrganizationOnly)
                html = html.Replace($"data-role=\"{key}\"", $"data-role=\"{key}\" data-initial-organization-only=\"true\"", StringComparison.Ordinal)
                    .Replace("<script defer src=\"/ui13-neighborhood-map.js\"></script>", "", StringComparison.Ordinal)
                    .Replace("<script defer src=\"/ui13-manager-marketer-assignments.js\"></script>", "", StringComparison.Ordinal)
                    .Replace("<script defer src=\"/ui13-manager-report-layout.js\"></script>", "", StringComparison.Ordinal)
                    .Replace("<h1 id=\"portal-title\">", "<p role=\"note\">مرحلهٔ محدود آزمایشی: ورود و نشست‌ها فعال‌اند. بازیابی رمز، ثبت کافه و عملیات مدیریتی یا مالی هنوز فعال نیستند.</p><h1 id=\"portal-title\">", StringComparison.Ordinal)
                    .Replace("<details id=\"portal-recovery\">", "<details id=\"portal-recovery\" hidden>", StringComparison.Ordinal);
            if (ready && !initialOrganizationOnly && role == OrganizationPortalRole.Marketer)
                html = html.Replace("</body>", """<script type="module" src="/ui13-marketer-operations.js"></script></body>""",
                    StringComparison.Ordinal);
            if (ready && !acceptance && !initialOrganizationOnly && role == OrganizationPortalRole.Marketer && services.IsService(typeof(TimeProvider)))
                html = html.Replace("data-role=\"marketer\"", "data-role=\"marketer\" data-marketer-commission-records=\"true\"", StringComparison.Ordinal)
                    .Replace("</body>", """<script type="module" src="/ui13-marketer-commission-records.js"></script></body>""", StringComparison.Ordinal);
            if (ready && !acceptance && !initialOrganizationOnly && role == OrganizationPortalRole.Owner)
                html = html.Replace("</body>", """<script type="module" src="/ui13-owner-invitation.js"></script></body>""",
                    StringComparison.Ordinal);
            if (ready && !acceptance && !initialOrganizationOnly && role == OrganizationPortalRole.Owner)
                html = html.Replace("data-role=\"owner\"", "data-role=\"owner\" data-operational-notices=\"true\"", StringComparison.Ordinal);
            if (ready && !acceptance && !initialOrganizationOnly && role == OrganizationPortalRole.Owner && services.IsService(typeof(TimeProvider)))
                html = html.Replace("data-role=\"owner\"", "data-role=\"owner\" data-owner-settlements=\"true\"", StringComparison.Ordinal);
            if (ready && !acceptance && !initialOrganizationOnly && role == OrganizationPortalRole.Owner && services.IsService(typeof(TimeProvider)))
                html = html.Replace("data-role=\"owner\"", "data-role=\"owner\" data-owner-today-reservations=\"true\"", StringComparison.Ordinal);
            if (ready && !acceptance && !initialOrganizationOnly && role == OrganizationPortalRole.Owner && services.IsService(typeof(TimeProvider)))
                html = html.Replace("data-role=\"owner\"", "data-role=\"owner\" data-owner-reservation-calendar=\"true\"", StringComparison.Ordinal);
            if (pendingOwnerEnabled &&
                role is OrganizationPortalRole.Marketer or OrganizationPortalRole.Owner)
            {
                html = html.Replace($"data-role=\"{key}\"", $"data-role=\"{key}\" data-pending-owner-onboarding=\"true\"" ,StringComparison.Ordinal);
                if(role==OrganizationPortalRole.Marketer)
                    html = html.Replace("</body>", """<script type="module" src="/ui13-marketer-registration.js"></script></body>""",
                        StringComparison.Ordinal);
            }
            if (ready && !acceptance && !initialOrganizationOnly && Ui13CommissionPolicyEditor.Accepted &&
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
                if (remaining <= TimeSpan.Zero || !OrganizationSessions.IsPortalBearer(result.Bearer, role)) return Results.Unauthorized();
                await sessions.RevokeForPortalAsync(http.Request.Cookies[cookie], role, ct);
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
                var initialPrincipal=await sessions.AuthenticateForPortalAsync(token, role, ct);
                if (initialPrincipal is null)
                {
                    if (token is not null) http.Response.Cookies.Delete(cookie, Cookie());
                    return Results.Unauthorized();
                }
                var active = await sessions.ListActiveForPortalAsync(token, role, ct);
                if (active is not null && active.Any(s => s.IsCurrent) &&
                    await sessions.LastSuccessfulLoginForPortalAsync(token, role, ct) is { } lastLogin)
                {
                    if(!initialOrganizationOnly)return Results.Ok(new { sessions = active, lastSuccessfulLoginUtc = lastLogin });
                    var current=active.Where(s=>s.IsCurrent).ToArray();
                    var clock=http.RequestServices.GetRequiredService<TimeProvider>();
                    var rechecked=await sessions.AuthenticateForPortalAsync(token,role,ct);
                    if(current.Length!=1||rechecked!=initialPrincipal||current[0].ExpiresUtc!=initialPrincipal.ExpiresUtc)
                        return Results.Unauthorized();
                    var now=clock.GetUtcNow();
                    if(!InitialLeaseReady(initialActivation,now))return PortalAvailability.Unavailable();
                    var provider=http.RequestServices.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>();
                    var expiry=current[0].ExpiresUtc.ToUniversalTime();var lease=initialActivation!.ActivationDeadline;
                    var signout=InitialOrganizationSessionActionEvidence.Seal(provider,token,role,
                        InitialOrganizationSessionActionEvidence.Action.Signout,expiry,lease,now);
                    var revokeOthers=InitialOrganizationSessionActionEvidence.Seal(provider,token,role,
                        InitialOrganizationSessionActionEvidence.Action.RevokeOthers,expiry,lease,now);
                    if(signout is null||revokeOthers is null)return PortalAvailability.Unavailable();
                    return Results.Ok(new{sessions=active,lastSuccessfulLoginUtc=lastLogin,actionEvidence=new{signout,revokeOthers}});
                }
                http.Response.Cookies.Delete(cookie, Cookie());
                return Results.Unauthorized();
            });
            area.MapPost("/revoke-others", async (OrganizationSessions sessions, HttpContext http, CancellationToken ct) =>
            {
                var token = http.Request.Cookies[cookie];
                if(initialOrganizationOnly)
                {
                    var clock=http.RequestServices.GetRequiredService<TimeProvider>();
                    if(!InitialLeaseReady(initialActivation,clock.GetUtcNow()))return PortalAvailability.Unavailable();
                    var provider=http.RequestServices.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>();
                    return await InitialOrganizationSessionActionEvidence.ExecuteAsync(http,provider,token,role,
                        InitialOrganizationSessionActionEvidence.Action.RevokeOthers,initialActivation!.ActivationDeadline,clock,
                        (permit,stop)=>sessions.RevokeOthersForInitialPortalAsync(token,role,permit.IssuedUtc,permit.ExpiresUtc,
                            permit.SessionExpiresUtc,permit.StageLeaseExpiresUtc,stop),null,ct);
                }
                if (await sessions.AuthenticateForPortalAsync(token, role, ct) is null) return Results.Unauthorized();
                var count = await sessions.RevokeOthersForPortalAsync(token, role, ct);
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
            if (role == OrganizationPortalRole.Marketer && !acceptance && services.IsService(typeof(TimeProvider))) Ui13MarketerCommissionRecords.Map(area,cookie);
            Ui13CommissionPolicyEditor.Map(area,cookie,role);
            if (role == OrganizationPortalRole.Owner)
            {
                Ui13OwnerOperations.Map(area, cookie);
                if (!acceptance && services.IsService(typeof(TimeProvider))) Ui13OwnerSettlements.Map(area,cookie);
                if (!acceptance && services.IsService(typeof(TimeProvider))) Ui13OwnerTodayReservations.Map(area,cookie);
                if (!acceptance && !initialOrganizationOnly && services.IsService(typeof(TimeProvider))) Ui13OwnerReservationCalendar.Map(area,cookie);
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
                var token=http.Request.Cookies[cookie];
                if(initialOrganizationOnly)
                {
                    var clock=http.RequestServices.GetRequiredService<TimeProvider>();
                    if(!InitialLeaseReady(initialActivation,clock.GetUtcNow()))return PortalAvailability.Unavailable();
                    var provider=http.RequestServices.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>();
                    // Only a matching committed/idempotent initial logout may clear this cookie.
                    // A delayed successful response can still erase a later replacement cookie
                    // locally; the replacement SERVER session is never revoked by this proof.
                    return await InitialOrganizationSessionActionEvidence.ExecuteAsync(http,provider,token,role,
                        InitialOrganizationSessionActionEvidence.Action.Signout,initialActivation!.ActivationDeadline,clock,
                        async (permit,stop)=>{
                            var changed=await sessions.RevokeForInitialPortalAsync(token,role,permit.IssuedUtc,permit.ExpiresUtc,
                                permit.SessionExpiresUtc,permit.StageLeaseExpiresUtc,stop);
                            return changed is bool acted?(int?)(acted?1:0):null;
                        },()=>http.Response.Cookies.Delete(cookie,Cookie()),ct);
                }
                await sessions.RevokeForPortalAsync(token,role,ct);
                http.Response.Cookies.Delete(cookie, Cookie());
                return Results.NoContent();
            });
        }
    }
}
