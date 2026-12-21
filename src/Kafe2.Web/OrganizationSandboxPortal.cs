using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using Kafe2.Application.Fulfillment;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class OrganizationSandboxPortal
{
    private const string Cookie = "kafe2-preview-organization";
    private const string GroupPath = "/api/discovery/ops";
    private enum Role { Owner = 1, Marketer, Manager }
    private sealed record Fixture(Guid Actor, Role Role, string Login, string Pass, byte[] Secret, Guid City, Guid Branch);
    private sealed record RoleRequest(string Role, int? Alias, string? Username, string? Password);
    private sealed record DraftRequest(Guid BranchId, int Discount, string Starts, string Ends);
    private sealed record OwnerRequest(Guid OfferId, bool Approve);
    private sealed record ManagerRequest(Guid OfferId, string Decision);
    private sealed record OfferRuleInput(int ExpectedRevision, int MaximumPercent);
    private sealed record MenuRequest(Guid ItemId, bool Publish, Guid? BranchId);
    private sealed record MenuPriceRequest(Guid BranchId, Guid VariantId, long PriceRial);
    private sealed record WeeklyRequest(Guid BranchId, string Opens, string Closes);
    private sealed record NewItem(Guid BranchId, string Title, string Size, string? Ingredients,
        long PriceRial, int Preparation, int? Stock);
    private sealed record NewSeat(Guid BranchId, string Label, int Seats, int OnlineSeats, int Minutes, long MinimumRial);
    private sealed record CalendarRequest(Guid RequestId, Guid? SeatId, string Starts, string Ends, bool WalkIn, Guid? BranchId);
    private sealed record BranchRequest(Guid RequestId, string Name, string Address, decimal? Latitude, decimal? Longitude);
    private sealed record BranchReview(Guid BranchId, string Decision);
    private sealed record BranchSample(Guid BranchId);
    private sealed record AdmitRequest(Guid BookingId, string Pin, string? Format);
    private sealed record IssueRequest(Guid RequestId, Guid PurchaseId, long ConsumedRial);
    private sealed record RefundReview(Guid CaseId, bool Approve);
    private sealed record IntegrationInput(Guid RequestId, string Kind, bool Enable, int Timeout);
    private sealed record CommissionInput(Guid RequestId, Guid BranchId, MoneyBand[] Bands);
    private sealed record MarketerGrant(Guid RequestId, Guid BranchId, bool Draft, bool Commission);
    // Synthetic role switching advances only this preview clock, never Windows or real account time.
    private sealed class StaffPreviewClock : TimeProvider
    {
        private long ticks;
        public override DateTimeOffset GetUtcNow() => new(Math.Max(TimeProvider.System.GetUtcNow().UtcTicks,
            Interlocked.Read(ref ticks)), TimeSpan.Zero);
        public void AdvanceOneTotpPeriod() =>
            Interlocked.Exchange(ref ticks, GetUtcNow().AddSeconds(30).UtcTicks);
    }
    private static readonly DateOnly DemoDay = new(2026, 12, 14);

    internal static void Map(WebApplication app, VisitCredentialHasher visitHasher)
    {
        // This method is registered only for the loopback preview after the application has enforced a Demo LocalDB name.
        var marketerGate = new Kafe2.Web.LocalMarketerGate(
            Environment.GetEnvironmentVariable("KAFE2_LOCAL_MARKETER_ONLY"),
            Environment.GetEnvironmentVariable("KAFE2_LOCAL_MARKETER_PASSWORD_SHA256"),
            Environment.GetEnvironmentVariable("KAFE2_LOCAL_OWNER_ONLY"),
            Environment.GetEnvironmentVariable("KAFE2_LOCAL_OWNER_PASSWORD_SHA256"));
        var scopedActorKey = new object();
        var fixtures = new ConcurrentDictionary<(Role Role, int Alias), Fixture>();
        var initializer = new SemaphoreSlim(1, 1);
        var authClock = new StaffPreviewClock();
        var protect = new EphemeralDataProtectionProvider();
        var hasher = new PasswordHasher<KafeUser>();
        OrganizationSessions Sessions(KafeDbContext db) => new(db, authClock, protect, hasher);
        var roleCookie = Cookie + "-" + RandomNumberGenerator.GetHexString(12);
        var publicRoot = app.Environment.WebRootPath;
        var vaultRoot = Path.Combine(Path.GetTempPath(), "kafe2-preview-evidence", Guid.NewGuid().ToString("N"));
        var localGoogle=marketerGate.DedicatedRole=="Marketer"?app.Services.GetService<Kafe2.Web.LocalMarketerGoogleLogin>():null;
        if(localGoogle is not null)
            localGoogle.IssueLocalSession=(http,ct)=>IssueLogin(Role.Marketer,1,
                http.RequestServices.GetRequiredService<KafeDbContext>(),http,ct);
        app.MapGet(GroupPath + "/google/status",(HttpContext http)=>
        {
            http.Response.Headers.CacheControl="no-store";
            return Results.Ok(new {enabled=localGoogle?.CanUse(http)==true});
        });
        app.MapGet(GroupPath + "/google/start",async (HttpContext http)=>
        {
            http.Response.Headers.CacheControl="no-store";
            if(localGoogle?.CanUse(http)!=true)
            { http.Response.StatusCode=404; return; }
            await http.ChallengeAsync(Kafe2.Web.LocalMarketerGoogleLogin.Scheme,
                new AuthenticationProperties { RedirectUri=Kafe2.Web.LocalMarketerGoogleLogin.BrowserReturn });
        });
        var sharedJourney=!marketerGate.RestrictsSessions &&
            Environment.GetEnvironmentVariable("KAFE2_UI13_SHARED_JOURNEY") == "1";
        var enrollmentCookie="kafe2-owner-enroll-"+RandomNumberGenerator.GetHexString(12);
        Kafe2.Web.CafeOwnerEnrollmentPreview.Map(app,enrollmentCookie,sharedJourney,async (db,http,ct)=>{
            // Staff cookie is scoped below the enrollment path; the browser can
            // explicitly sign out from the staff panel when it changes roles.
            await Sessions(db).RevokeAsync(http.Request.Cookies[roleCookie],ct);
            http.Response.Cookies.Delete(roleCookie,new CookieOptions { Path=GroupPath });
        });
        if(sharedJourney)
            app.MapGet("/shared-demo", (HttpContext http) =>
            {
                http.Response.Headers.CacheControl="no-store";
                return Results.Content("""
                    <!doctype html><html lang="fa" dir="rtl"><meta charset="utf-8">
                    <meta name="viewport" content="width=device-width,initial-scale=1">
                    <title>دموی چهار نقش کافه‌یاب</title><link rel="stylesheet" href="/discovery.css">
                    <main class="ops"><h1>دموی چهار نقش کافه‌یاب</h1>
                    <p>چهار نقش، یک پایگاه آزمایشی. برای پیگیری، به کافهٔ تازه نامی منحصربه‌فرد بدهید.</p>
                    <ol><li><a href="/ops.html?panel=marketer">ورود بازاریاب</a> و ثبت کافه و حساب کافه‌دار</li>
                    <li><a href="/cafe-owner-enrollment.html">ورود کافه‌دار</a> با حسابی که بازاریاب ساخت</li>
                    <li><a href="/ops.html?panel=manager">ورود مدیر</a> برای بررسی همان پرونده و پیشنهاد</li>
                    <li><a href="/?customer=login">ورود مشتری</a> با کد نمایشی، سپس جست‌وجوی کافه روی نقشه</li></ol>
                    <p>برای جابه‌جایی، از پنل نقش قبلی خارج شوید. اطلاعات واقعی وارد نکنید.</p></main></html>
                    ""","text/html; charset=utf-8");
            });
        var ownerPaths=new HashSet<string>(StringComparer.Ordinal)
        {
            "/dashboard","/owner-workspace","/sample-evidence","/review-branch","/sample-venue",
            "/new-menu-item","/new-seat","/owner-menu","/menu-price","/weekly-hours","/owner-calendar",
            "/draft","/owner"
        };
        var routes = app.MapGroup(GroupPath);
        routes.MapPost("/cafe-enrollment/issue", async Task<IResult> (Kafe2.Web.CafeOwnerEnrollmentPreview.Invitation input,
            KafeDbContext db,HttpContext http,CancellationToken ct)=>
        {
            if(!Kafe2.Web.CafeOwnerEnrollmentPreview.IsSameLocalPost(http))return Results.StatusCode(403);
            var actor=await Actor(db,http,ct);
            if(actor is null)return Results.Unauthorized();
            if(actor.Role!=Role.Marketer)return Results.StatusCode(403);
            var result=await new CafeOwnerEnrollmentStore(db,TimeProvider.System)
                .IssueAsync(actor.Actor,input.BranchId,input.Login,input.Temporary,ct);
            return result switch {
                CafeEnrollmentResult.Saved=>Results.Ok(new{saved=true}),
                CafeEnrollmentResult.Forbidden=>Results.StatusCode(403),
                CafeEnrollmentResult.Conflict=>Results.Conflict(new {message="برای این کافه حسابی تعریف شده یا نام کاربری در دسترس نیست."}),
                _=>Results.BadRequest(new {message="نام کاربری یا رمز عبور معتبر نیست."})
            };
        });
        routes.AddEndpointFilter(async (execution, next) =>
        {
            var http = execution.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (!HttpMethods.IsGet(http.Request.Method) && http.Request.Headers.Origin.ToString() != $"http://{http.Request.Host.Value}")
                return Results.StatusCode(403);
            if (marketerGate.RestrictsSessions)
            {
                if (!Kafe2.Web.LocalMarketerGate.IsLoopbackRequest(http)) return Results.StatusCode(403);
                var isSignIn = HttpMethods.IsPost(http.Request.Method) &&
                    string.Equals(http.Request.Path.Value, GroupPath + "/signin", StringComparison.OrdinalIgnoreCase);
                if (!isSignIn)
                {
                    if (!http.Request.Cookies.ContainsKey(roleCookie)) return Results.Unauthorized();
                    var db = http.RequestServices.GetRequiredService<KafeDbContext>();
                    var actor = await Actor(db,http,http.RequestAborted);
                    if (actor is null) return Results.Unauthorized();
                    http.Items[scopedActorKey]=actor;
                }
            }
            return await next(execution);
        });

        routes.MapPost("/signin", async (RoleRequest input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            if (!Enum.TryParse<Role>(input.Role, true, out var role) || !Enum.IsDefined(role)) return Results.BadRequest();
            var alias = input.Alias ?? 1;
            if (alias != 1 && (alias != 2 || role != Role.Owner || !GrowthSandboxUi.Enabled)) return Results.BadRequest();
            if (sharedJourney)
            {
                var demoUser=role==Role.Marketer ? "market-demo" : role==Role.Manager ? "admin-demo" : null;
                var configured=Environment.GetEnvironmentVariable(role==Role.Marketer ?
                    "KAFE2_UI13_DEMO_MARKETER_PASSWORD" : "KAFE2_UI13_DEMO_MANAGER_PASSWORD");
                if (!Kafe2.Web.LocalMarketerGate.IsLoopbackRequest(http) || alias!=1 ||
                    demoUser is null || input.Username!=demoUser ||
                    configured is not {Length:>=12 and <=128} || input.Password is not {Length:>=12 and <=128} ||
                    !CryptographicOperations.FixedTimeEquals(
                        SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(configured)),
                        SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input.Password))))
                    return Results.Unauthorized();
                await new CafeOwnerEnrollmentStore(db,TimeProvider.System).LogoutAsync(http.Request.Cookies[enrollmentCookie],ct);
                http.Response.Cookies.Delete(enrollmentCookie,new CookieOptions { Path="/" });
            }
            if (!marketerGate.AuthorizeSignIn(http,input.Role,input.Alias,input.Username,input.Password))
                return Results.Unauthorized();
            if (!await IssueLogin(role,alias,db,http,ct))
                return Results.Json(new { message = "ورود نقش آزمایشی فعلاً ممکن نیست؛ چند لحظه بعد تکرار کنید." }, statusCode: 409);
            return Results.Ok(new { role = role.ToString(), preview = true });
        });

        async Task<bool> IssueLogin(Role role,int alias,KafeDbContext db,HttpContext http,CancellationToken ct)
        {
            var identity = (role, alias);
            await initializer.WaitAsync(ct);
            OrganizationSignInResult signIn;
            try
            {
                if (!fixtures.TryGetValue(identity, out var f))
                {
                    Guid? resumed = null;
                    if (marketerGate.DedicatedRole == "Marketer" && role == Role.Marketer && alias == 1 &&
                        Environment.GetEnvironmentVariable("KAFE2_LOCAL_MARKETER_RESUME_ID") is { Length: >0 } resume)
                    {
                        if (!Guid.TryParseExact(resume,"D",out var id) || id == Guid.Empty)
                            return false;
                        resumed = id;
                    }
                    f = await Setup(db, role, protect, hasher, alias, ct, resumed);
                    fixtures[identity] = f;
                    db.ChangeTracker.Clear();
                }
                authClock.AdvanceOneTotpPeriod();
                signIn = await Sessions(db).SignInAsync(f.Login, f.Pass, Code(f.Secret, authClock.GetUtcNow()), ct);
            }
            finally { initializer.Release(); }
            if (signIn.Bearer is null) return false;
            await Sessions(db).RevokeAsync(http.Request.Cookies[roleCookie], ct);
            http.Response.Cookies.Append(roleCookie, signIn.Bearer, new CookieOptions
            {
                Path = GroupPath, HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromMinutes(90)
            });
            return true;
        }

        async Task<Fixture?> Actor(KafeDbContext db, HttpContext http, CancellationToken ct)
        {
            if (http.Items.TryGetValue(scopedActorKey,out var cached) && cached is Fixture saved) return saved;
            var principal = await Sessions(db).AuthenticateAsync(http.Request.Cookies[roleCookie], ct);
            if (principal is not null)
                return fixtures.Values.FirstOrDefault(x => x.Actor == principal.UserId && marketerGate.AcceptsAuthenticatedRole(x.Role.ToString()));
            if (!sharedJourney || !Kafe2.Web.LocalMarketerGate.IsLoopbackRequest(http) ||
                !http.Request.Path.StartsWithSegments(GroupPath,out var endpoint) ||
                !ownerPaths.Contains(endpoint.Value ?? "")) return null;
            var enrolled=await new CafeOwnerEnrollmentStore(db,TimeProvider.System,sharedJourney)
                .ReadDemoOwnerAsync(http.Request.Cookies[enrollmentCookie],ct);
            return enrolled is { } owner
                ? new Fixture(owner.UserId,Role.Owner,"","",Array.Empty<byte>(),owner.CityId,owner.BranchId) : null;
        }

        if (GrowthSandboxUi.Enabled)
            routes.MapGet("/growth-v2", async (KafeDbContext db, HttpContext http, DateTimeOffset? from, DateTimeOffset? until, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Staff(db, actor.Actor, actor.Role.ToString(), actor.City, from, until, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapGet("/growth-v2/download/{format}", async (string format, KafeDbContext db, HttpContext http, DateTimeOffset? from, DateTimeOffset? until, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Export(db, actor.Actor, actor.Role.ToString(), actor.City, format, from, until, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/content", async (GrowthSandboxUi.ContentInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Content(db, actor.Actor, actor.Role.ToString(), actor.City, input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/chat", async (GrowthSandboxUi.SupportInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Chat(db, actor.Actor, actor.Role.ToString(), input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/owner", async (GrowthSandboxUi.OwnerGrowthInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.OwnerGrowth(db, actor.Actor, actor.Role.ToString(), input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/region", async (GrowthSandboxUi.RegionInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Region(db, actor.Actor, actor.Role.ToString(), input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapGet("/growth-v2/backup-health", async (KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.BackupHealth(db, actor.Actor, actor.Role.ToString(), app.Environment.ContentRootPath, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/backup-plan", async (GrowthSandboxUi.BackupPlanInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.SaveBackupPlan(db, actor.Actor, actor.Role.ToString(), input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/integration-priority", async (GrowthSandboxUi.PriorityInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                if(actor is null)return Results.Unauthorized();
                http.Response.Headers.CacheControl = "no-store";
                return await GrowthSandboxUi.IntegrationPriority(db,actor.Actor,actor.Role.ToString(),actor.City,actor.Branch,input,app.Environment,ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapGet("/growth-v2/reports", async (Guid? city, DateTimeOffset? from, DateTimeOffset? until, bool? compare, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.CompareReports(db, actor.Actor, actor.Role.ToString(), city, from, until, compare??false, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/report-schedule", async (GrowthSandboxUi.ReportScheduleInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.ReportSchedule(db, actor.Actor, actor.Role.ToString(), actor.City, input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapGet("/growth-v2/report-schedule/file/{run:guid}", async (Guid run, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.ReportSchedule(db, actor.Actor, actor.Role.ToString(), actor.City,
                    new("file",null,null,null,run,null), ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/promo", async (GrowthSandboxUi.PromoInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Promo(db, actor.Actor, actor.Role.ToString(), actor.City, input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/media", async (GrowthSandboxUi.MediaInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Media(db, actor.Actor, actor.Role.ToString(), input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/marketer-payout", async (GrowthSandboxUi.MarketerPayoutInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.MarketerPayout(db, actor.Actor, actor.Role.ToString(), input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/ads", async (GrowthSandboxUi.AdInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Ads(db, actor.Actor, actor.Role.ToString(), input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/notify-test", async (GrowthSandboxUi.NotifyTestInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.NotifyTest(db, actor.Actor, actor.Role.ToString(), actor.City, input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/risk", async (GrowthSandboxUi.RiskInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Risk(db, actor.Actor, actor.Role.ToString(), input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            routes.MapPost("/growth-v2/ad-tariff", async (GrowthSandboxUi.AdTariffInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Actor(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.AdTariff(db, actor.Actor, actor.Role.ToString(), actor.City, input, ct);
            });
        routes.MapGet("/account/sessions", async (KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            if (await Actor(db, http, ct) is null) return Results.Unauthorized();
            var active = await Sessions(db).ListActiveAsync(http.Request.Cookies[roleCookie], ct);
            return active is null ? Results.Unauthorized() : Results.Ok(new { sessions = active });
        });
        routes.MapPost("/account/sessions/revoke-others", async (KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            if (await Actor(db, http, ct) is null) return Results.Unauthorized();
            var revoked = await Sessions(db).RevokeOthersAsync(http.Request.Cookies[roleCookie], ct);
            return revoked is null ? Results.Unauthorized() : Results.Ok(new { revoked = revoked.Value });
        });

        routes.MapPost("/logout", async (KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            await Sessions(db).RevokeAsync(http.Request.Cookies[roleCookie], ct);
            http.Response.Cookies.Delete(roleCookie, new CookieOptions { Path = GroupPath });
            if (sharedJourney)
            {
                await new CafeOwnerEnrollmentStore(db,TimeProvider.System).LogoutAsync(http.Request.Cookies[enrollmentCookie],ct);
                http.Response.Cookies.Delete(enrollmentCookie,new CookieOptions { Path="/" });
            }
            return Results.Ok(new { signedIn = false });
        });
        routes.MapGet("/marketer-insights", async (KafeDbContext db,HttpContext http,CancellationToken ct)=>
        {
            var actor=await Actor(db,http,ct);
            if(actor is null)return Results.Unauthorized();
            if(!Kafe2.Web.MarketerInsightsRange.MayReadRole(actor.Role.ToString()))return Results.StatusCode(403);
            if(!Kafe2.Web.MarketerInsightsRange.ReadDays(http.Request.Query,out var days))return Results.BadRequest();
            return await GrowthSandboxUi.MarketerInsights(db,actor.Actor,actor.City,days,TimeProvider.System.GetUtcNow(),ct);
        });

        routes.MapGet("/dashboard", async (KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            var access = new BranchAccessReader(db);
            var view = new List<object>();
            var delegated = from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
                join permission in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals permission.RoleId
                where assignment.UserId == actor.Actor && assignment.BranchId != null &&
                    (permission.PermissionKey == "Offers.Draft" || permission.PermissionKey == "Commission.Configure")
                select assignment.BranchId;
            var managerBranches = access.ScopedBranchIds(actor.Actor, "Branch.Admission", "Offers.Review", "Branch.MapApprove");
            var ids = await (from b in db.Branches.AsNoTracking() join v in db.Businesses.AsNoTracking()
                on b.BusinessId equals v.Id where b.CityId == actor.City &&
                (actor.Role == Role.Manager && managerBranches.Contains(b.Id) || actor.Role == Role.Owner && v.OwnerId == actor.Actor ||
                    actor.Role == Role.Marketer && (v.RecruitedById == actor.Actor || delegated.Contains(b.Id)))
                orderby b.Name select new { b.Id, b.Name, b.OwnerAcceptance, b.MapReview, b.BusinessReview, v.RecruitedById })
                .Take(40).ToListAsync(ct);
            foreach (var b in ids)
            {
                var canDraft=actor.Role==Role.Marketer && await access.HasScopedPermissionAsync(actor.Actor,b.Id,"Offers.Draft",ct);
                var canConfigureCommission=actor.Role==Role.Marketer && await access.HasScopedPermissionAsync(actor.Actor,b.Id,"Commission.Configure",ct);
                var canReviewMap=actor.Role==Role.Marketer && await access.HasScopedPermissionAsync(actor.Actor,b.Id,"Branch.MapMarketer",ct);
                var canIssueOwnerLogin=actor.Role==Role.Marketer && b.RecruitedById==actor.Actor &&
                    b.OwnerAcceptance==ReviewState.Pending && b.BusinessReview==ReviewState.Pending;
                var ownerLoginReady=canIssueOwnerLogin && await new CafeOwnerEnrollmentStore(db,TimeProvider.System)
                    .HasUsableAccountAsync(actor.Actor,b.Id,ct);
                var canReviewAdmission = actor.Role == Role.Manager && await access.HasScopedPermissionAsync(actor.Actor, b.Id, "Branch.Admission", ct);
                var canReviewOffers = actor.Role == Role.Manager && await access.HasScopedPermissionAsync(actor.Actor, b.Id, "Offers.Review", ct);
                var canApproveMap = actor.Role == Role.Manager && await access.HasScopedPermissionAsync(actor.Actor, b.Id, "Branch.MapApprove", ct);
                var allowed = actor.Role switch
                {
                    Role.Owner => await access.CanOwnerReadAsync(actor.Actor, b.Id, ct),
                    Role.Marketer => canDraft || canConfigureCommission || canReviewMap,
                    Role.Manager => canReviewAdmission || canReviewOffers || canApproveMap,
                    _ => false
                };
                if (!allowed) continue;
                var offers = await db.Set<BranchOffer>().AsNoTracking().Where(o => o.BranchId == b.Id &&
                    (actor.Role != Role.Manager || canReviewOffers) &&
                    (actor.Role != Role.Marketer || o.DraftedById == actor.Actor)).OrderByDescending(o => o.DiscountBasisPoints)
                    .Select(o => new { o.Id, o.DiscountBasisPoints, owner = o.OwnerApproval.ToString(),
                        manager = o.ManagerApproval.ToString(), stopped = o.StoppedUtc.HasValue }).Take(25).ToListAsync(ct);
                view.Add(new { b.Id, b.Name, owner = b.OwnerAcceptance.ToString(), map = b.MapReview.ToString(), business = b.BusinessReview.ToString(), offers, canDraft, canConfigureCommission, canReviewMap, canApproveMap, canReviewAdmission, canIssueOwnerLogin, ownerLoginReady });
            }
            return Results.Ok(new { preview = true, role = actor.Role.ToString(), growthEnabled = GrowthSandboxUi.Enabled, branches = view });
        });
        routes.MapPost("/register-branch", async (BranchRequest input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role is not (Role.Owner or Role.Marketer)) return Results.StatusCode(403);
            var fixedOwner = actor.Role == Role.Owner ? actor.Actor : await (from b in db.Branches.AsNoTracking()
                join v in db.Businesses.AsNoTracking() on b.BusinessId equals v.Id
                where b.Id == actor.Branch select v.OwnerId).SingleAsync(ct);
            var r = await new BranchRegistrationWriter(db, new PreviewClock()).RegisterAsync(actor.Actor,
                new(input.RequestId, fixedOwner, actor.City, VenueType.Cafe, input.Name, input.Address, input.Latitude, input.Longitude), ct);
            if (r.Outcome is not (BranchRegistrationOutcome.Created or BranchRegistrationOutcome.Replayed) || r.BranchId is not { } newBranch)
                return Results.Conflict(new { message = "پرونده ثبت نشد؛ مالک و نشانی را بررسی کنید.", status = r.Outcome.ToString() });
            if (actor.Role == Role.Marketer)
            {
                var draftRole = await (from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
                    join p in db.Set<RolePermission>() on a.RoleId equals p.RoleId
                    where a.UserId == actor.Actor && a.BranchId == actor.Branch && p.PermissionKey == "Offers.Draft"
                    select a.RoleId).SingleAsync(ct);
                if (!await db.Set<ScopedRoleAssignment>().AnyAsync(a => a.UserId == actor.Actor &&
                    a.BranchId == newBranch && a.RoleId == draftRole, ct))
                {
                    db.Add(new ScopedRoleAssignment { Id = Guid.NewGuid(), BranchId = newBranch,
                        UserId = actor.Actor, RoleId = draftRole });
                    try { await db.SaveChangesAsync(ct); }
                    catch (DbUpdateException e) when (e.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
                    { /* Concurrent replay already granted exactly this branch. */ }
                }
            }
            return Results.Ok(new { branchId = newBranch, stage = "pending", preview = true });
        });
        routes.MapPost("/sample-evidence", async (BranchSample input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Owner || !await new BranchAccessReader(db).CanOwnerReadAsync(actor.Actor, input.BranchId, ct))
                return Results.StatusCode(403);
            var branch = await db.Branches.AsNoTracking().SingleAsync(b => b.Id == input.BranchId, ct);
            if (branch.BusinessReview == ReviewState.Accepted) return Results.Conflict(new { message = "پروندهٔ تأییدشده برای تغییر مدارک باید دوباره باز شود." });

            // Sample data only. This endpoint accepts no uploaded file and no national or banking identifier.
            var encoded = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j0XQAAAAASUVORK5CYII=";
            var vault = new PrivateBranchAssetStore(db, new PreviewClock(), protect, vaultRoot, publicRoot);
            var evidence = new BranchEvidenceWriter(db, new PreviewClock(), vault);
            foreach (var kind in new[] { BranchEvidenceKind.NationalCardPhoto, BranchEvidenceKind.BusinessLicensePhoto })
            {
                using var assetBody = new MemoryStream(Convert.FromBase64String(encoded), writable: false);
                var id = await vault.SaveAsync(actor.Actor, kind, assetBody, ct);
                if (id is null) return Results.Conflict(new { message = "مدرک نمونه ذخیره نشد." });
                var r = await evidence.StoreAsync(actor.Actor, input.BranchId, kind, id.Value, ct);
                if (r is not (BranchEvidenceOutcome.Saved or BranchEvidenceOutcome.Replayed))
                    return Results.Conflict(new { message = "پیوست پرونده کامل نشد.", status = r.ToString() });
                db.ChangeTracker.Clear();
            }
            await new BranchVerificationWriter(db, protect).StoreAsync(actor.Actor, input.BranchId,
                "مالک کاملاً نمونه", "0000000000", "0000000000", "IR000000000000000000000000", "preview-venue", ct);
            return Results.Ok(new { preview = true, count = 2 });
        });
        routes.MapGet("/private-evidence/{branchId:guid}", async (Guid branchId, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            var vault = new PrivateBranchAssetStore(db, new PreviewClock(), protect, vaultRoot, publicRoot);
            var references = await new BranchEvidenceWriter(db, new PreviewClock(), vault).ReadPrivateAsync(actor.Actor, branchId, ct);
            return references is null ? Results.StatusCode(403) : Results.Ok(new { preview = true, references });
        });
        routes.MapGet("/private-evidence/{branchId:guid}/{assetId:guid}", async (Guid branchId, Guid assetId,
            KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            var vault = new PrivateBranchAssetStore(db, new PreviewClock(), protect, vaultRoot, publicRoot);
            var image = await vault.OpenAsync(actor.Actor, branchId, assetId, ct);
            return image is null ? Results.NotFound() : Results.File(image.Body, image.Mime);
        });
        routes.MapPost("/review-branch", async (BranchReview input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (!Enum.TryParse<BranchDecisionKind>(input.Decision, true, out var d) || !Enum.IsDefined(d)) return Results.BadRequest();
            if (actor.Role == Role.Owner && d != BranchDecisionKind.AcceptAsOwner ||
                actor.Role == Role.Marketer && d != BranchDecisionKind.ApproveMap ||
                actor.Role == Role.Manager && d == BranchDecisionKind.AcceptAsOwner) return Results.StatusCode(403);
            var r = await new BranchAdmission(db, new PreviewClock()).DecideAsync(actor.Actor, input.BranchId, d, ct);
            return r switch
            {
                BranchDecisionOutcome.Changed or BranchDecisionOutcome.Unchanged => Results.Ok(new { status = r.ToString() }),
                BranchDecisionOutcome.Forbidden => Results.StatusCode(403),
                _ => Results.Conflict(new { message = r == BranchDecisionOutcome.PrerequisiteMissing ?
                    "تأیید نهایی هنوز ممکن نیست: مختصات، تأیید مالک یا مدارک کامل نیست." : "بررسی پرونده انجام نشد.", status = r.ToString() })
            };
        });
        routes.MapGet("/owner-workspace", async (Guid? branchId, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            var selectedBranch = branchId ?? actor.Branch;
            if (actor.Role != Role.Owner || !await new BranchAccessReader(db).CanOwnerReadAsync(actor.Actor, selectedBranch, ct))
                return Results.StatusCode(403);
            var time = SandboxElapsedClock.Instance.GetUtcNow();
            var menu = await db.Set<MenuItem>().AsNoTracking().Where(i => i.BranchId == selectedBranch)
                .OrderBy(i => i.Name).Select(i => new { i.Id, i.Name, published = i.IsActive,
                    variants = db.Set<MenuVariant>().Where(v => v.ItemId == i.Id && v.BranchId == selectedBranch).Select(v => new
                    { v.Id, v.SizeName, priceRial = db.Set<MenuVariantPrice>().Where(p => p.VariantId == v.Id &&
                        p.EffectiveFromUtc <= time && (!p.EffectiveUntilUtc.HasValue || p.EffectiveUntilUtc > time))
                        .OrderByDescending(p => p.EffectiveFromUtc).Select(p => (long?)p.PriceRial).FirstOrDefault() }).Take(10).ToArray()
                }).Take(40).ToListAsync(ct);
            var opening = await db.Set<OperatingHours>().AsNoTracking().Where(h => h.BranchId == selectedBranch && h.Weekday == DemoDay.DayOfWeek)
                .OrderBy(h => h.OpensAt).Select(h => new { h.OpensAt, h.ClosesAt }).Take(8).ToListAsync(ct);
            var seats = await db.SeatResources.AsNoTracking().Where(s => s.BranchId == selectedBranch)
                .OrderBy(s => s.Label).Select(s => new { s.Id, s.Label, s.Seats, s.OnlineSeats }).Take(40).ToListAsync(ct);
            var blocks = await db.Set<BranchClosure>().AsNoTracking().Where(c => c.BranchId == selectedBranch)
                .OrderBy(c => c.StartsUtc).Select(c => new { c.StartsUtc, c.EndsUtc, c.SeatResourceId }).Take(30).ToListAsync(ct);
            var walkIns = await db.Set<SeatOccupancy>().AsNoTracking().Where(c => c.BranchId == selectedBranch)
                .OrderBy(c => c.StartsUtc).Select(c => new { c.StartsUtc, c.EndsUtc, seatResourceId = c.SeatResourceId }).Take(30).ToListAsync(ct);
            var day = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
            var today = await new BranchOperationsReader(db).ReadAsync(actor.Actor, selectedBranch, day, day.AddDays(1), ct);
            var bookings = await (from b in db.Bookings.AsNoTracking() join o in db.Set<Purchase>() on b.Id equals o.BookingId
                where b.BranchId == selectedBranch && (b.State == BookingState.Confirmed || b.State == BookingState.Arrived)
                orderby b.StartsUtc select new { bookingId = b.Id, purchaseId = o.Id, b.PartySize, b.StartsUtc,
                    state = b.State.ToString(), o.NominalRial,
                    invoiceState = db.Set<PurchaseInvoice>().AsNoTracking()
                        .Where(i => i.PurchaseId == o.Id).OrderByDescending(i => i.Revision)
                        .Select(i => (InvoiceState?)i.State).FirstOrDefault() }).Take(30).ToListAsync(ct);
            var bookingRows = bookings.Select(b => new { b.bookingId, b.purchaseId, b.PartySize, b.StartsUtc,
                b.state, b.NominalRial, invoiceState = b.invoiceState?.ToString() }).ToArray();
            var keys = bookings.Select(b => $"booking-on-my-way:{b.bookingId:N}").ToArray();
            var enRoute = await db.Set<OutboxEvent>().AsNoTracking().Where(e => keys.Contains(e.EventKey))
                .Select(e => e.EventKey).ToListAsync(ct);
            var onMyWay = bookings.Where(b => enRoute.Contains($"booking-on-my-way:{b.bookingId:N}")).Select(b => b.bookingId).ToArray();
            var notices = await new OperationalNotices(db, SandboxElapsedClock.Instance).ReadOwnAsync(actor.Actor, ct);
            var settlements = await (from payment in db.Set<SettlementRequest>().AsNoTracking()
                join order in db.Set<Purchase>() on payment.PurchaseId equals order.Id
                where order.BranchId == selectedBranch orderby payment.EligibleUtc descending
                select new { payment.Id, payment.AmountRial, payment.EligibleUtc, payment.ConfirmedUtc,
                    state = payment.State.ToString() }).Take(25).ToListAsync(ct);
            return Results.Ok(new { preview = true, menu, opening, seats, blocks, walkIns, today, bookings = bookingRows, notices, onMyWay, settlements });
        });
        routes.MapPost("/sample-venue", async (BranchSample input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Owner || !await new BranchAccessReader(db).CanOwnerReadAsync(actor.Actor, input.BranchId, ct))
                return Results.StatusCode(403);
            await initializer.WaitAsync(ct);
            try
            {
                if (await db.SeatResources.AsNoTracking().AnyAsync(s => s.BranchId == input.BranchId, ct))
                    return Results.Ok(new { ready = true, repeated = true });
                var id = input.BranchId;
                var clock = new PreviewClock();
                var category = new MenuCategory { Id = Guid.NewGuid(), BranchId = id, Name = "صبحانهٔ نمونه" };
                var item = new MenuItem { Id = Guid.NewGuid(), BranchId = id, CategoryId = category.Id, Kind = MenuItemKind.Product,
                    Name = "صبحانه ساده", Ingredients = "نان و پنیر", IsActive = true, PreparationMinutes = 10 };
                var variant = new MenuVariant { Id = Guid.NewGuid(), BranchId = id, ItemId = item.Id, SizeName = "معمولی", StockOnHand = 10 };
                var commission = new CommissionSchedule { Id = Guid.NewGuid(), BranchId = id, Revision = 1,
                    EffectiveFromUtc = clock.GetUtcNow().AddDays(-1) };
                db.AddRange(category, item, variant,
                    new MenuVariantPrice { Id = Guid.NewGuid(), VariantId = variant.Id, PriceRial = 1_000_000,
                        EffectiveFromUtc = clock.GetUtcNow().AddDays(-1) },
                    new SeatResource { Id = Guid.NewGuid(), BranchId = id, Label = "میز نمونهٔ دو نفره", Seats = 2,
                        OnlineSeats = 2, DefaultVisitMinutes = 50, CleanupMinutes = 10 },
                    new OperatingHours { Id = Guid.NewGuid(), BranchId = id, Weekday = DemoDay.DayOfWeek,
                        OpensAt = new(8,0), ClosesAt = new(22,0) },
                    commission, new CommissionTier { Id = Guid.NewGuid(), ScheduleId = commission.Id,
                        MinimumRialInclusive = 0, RateBasisPoints = 800 });
                await db.SaveChangesAsync(ct);
                return Results.Ok(new { ready = true, sample = true });
            }
            finally { initializer.Release(); }
        });
        routes.MapPost("/owner-arrival", async (AdmitRequest input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Owner) return Results.StatusCode(403);
            var b = await db.Bookings.AsNoTracking().Where(b => b.Id == input.BookingId)
                .Select(b => new { b.StartsUtc, b.BranchId }).SingleOrDefaultAsync(ct);
            if (b is null || !await new BranchAccessReader(db).CanOwnerReadAsync(actor.Actor, b.BranchId, ct)) return Results.NotFound();
            var format = input.Format switch { null or "pin" => EntryCredentialKind.ShortCode, "qr" => EntryCredentialKind.Qr, _ => (EntryCredentialKind?)null };
            if (format is null) return Results.BadRequest();
            var r = await new VisitEntryWriter(db, new SandboxActionClock(b.StartsUtc.AddMinutes(1)), visitHasher)
                .RecordAsync(actor.Actor, b.BranchId, input.BookingId, format.Value, input.Pin, new VisitDeadlines(), ct);
            return r is EntryOutcome.Recorded or EntryOutcome.AlreadyRecorded ? Results.Ok(new { status = r.ToString() }) :
                Results.Conflict(new { message = "کد حضور معتبر نیست یا زمان رزرو تغییر کرده.", status = r.ToString() });
        });
        routes.MapPost("/owner-invoice", async (IssueRequest input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Owner) return Results.StatusCode(403);
            var time = await (from o in db.Set<Purchase>().AsNoTracking() join visit in db.Set<Visit>() on o.BookingId equals visit.BookingId
                where o.Id == input.PurchaseId select (DateTimeOffset?)visit.ArrivedUtc).SingleOrDefaultAsync(ct);
            if (time is null) return Results.Conflict(new { message = "ابتدا ورود مشتری ثبت شود." });
            var r = await new InvoiceIssueWriter(db, new SandboxActionClock(time.Value.AddMinutes(5)))
                .IssueAsync(actor.Actor, input.PurchaseId, input.RequestId, input.ConsumedRial, false, new InvoiceDeadlines(), ct);
            return r.Outcome is InvoiceIssueOutcome.Issued or InvoiceIssueOutcome.Replayed ?
                Results.Ok(new { invoiceId = r.InvoiceId, r.Revision }) :
                Results.Conflict(new { message = "فاکتور ثبت نشد.", status = r.Outcome.ToString() });
        });
        routes.MapPost("/new-menu-item", async (NewItem input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Owner || !await new BranchAccessReader(db).CanOwnerReadAsync(actor.Actor, input.BranchId, ct))
                return Results.StatusCode(403);
            var title = input.Title?.Trim();
            var size = input.Size?.Trim();
            var ingredients = input.Ingredients?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(title) || title.Length > 100 || string.IsNullOrWhiteSpace(size) ||
                size.Length > 60 || ingredients.Length > 300 || input.PriceRial is < 10 or > 1_000_000_000 ||
                input.Preparation is < 0 or > 180 || input.Stock is < 0 or > 100_000)
                return Results.BadRequest(new { message = "نام، اندازه، قیمت، موجودی و زمان آماده‌سازی را بررسی کنید." });
            await initializer.WaitAsync(ct);
            try
            {
                if (await db.Set<MenuItem>().AnyAsync(m => m.BranchId == input.BranchId && m.Name == title, ct))
                    return Results.Conflict(new { message = "آیتمی با این نام در منوی شعبه وجود دارد." });
                var category = await db.Set<MenuCategory>().FirstOrDefaultAsync(m => m.BranchId == input.BranchId && m.Name == "منوی کافه", ct);
                if (category is null)
                {
                    category = new MenuCategory { Id = Guid.NewGuid(), BranchId = input.BranchId, Name = "منوی کافه" };
                    db.Add(category);
                }
                var item = new MenuItem { Id = Guid.NewGuid(), BranchId = input.BranchId, CategoryId = category.Id,
                    Name = title, Ingredients = ingredients, PreparationMinutes = input.Preparation, Kind = MenuItemKind.Product, IsActive = false };
                var variant = new MenuVariant { Id = Guid.NewGuid(), BranchId = input.BranchId, ItemId = item.Id,
                    SizeName = size, StockOnHand = input.Stock };
                var now = new PreviewClock().GetUtcNow();
                db.AddRange(item, variant, new MenuVariantPrice { Id = Guid.NewGuid(), VariantId = variant.Id,
                    PriceRial = input.PriceRial, EffectiveFromUtc = now },
                    new AuditRecord { Id = Guid.NewGuid(), ActorId = actor.Actor, BranchId = input.BranchId, CorrelationId = Guid.NewGuid(),
                        TargetId = item.Id, TargetKind = "MenuItem", Action = "MenuItemDrafted", RecordedUtc = now });
                await db.SaveChangesAsync(ct);
                return Results.Ok(new { itemId = item.Id, published = false });
            }
            finally { initializer.Release(); }
        });
        routes.MapPost("/new-seat", async (NewSeat input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Owner || !await new BranchAccessReader(db).CanOwnerReadAsync(actor.Actor, input.BranchId, ct))
                return Results.StatusCode(403);
            var label = input.Label?.Trim();
            if (string.IsNullOrWhiteSpace(label) || label.Length > 80 || input.Seats is < 1 or > 100 ||
                input.OnlineSeats < 0 || input.OnlineSeats > input.Seats || input.Minutes is < 15 or > 240 ||
                input.MinimumRial is < 0 or > 1_000_000_000)
                return Results.BadRequest(new { message = "ظرفیت رزرو نباید از ظرفیت میز بیشتر باشد؛ مدت و حداقل خرید را هم بررسی کنید." });
            await initializer.WaitAsync(ct);
            try
            {
                if (await db.Set<SeatResource>().AnyAsync(s => s.BranchId == input.BranchId && s.Label == label, ct))
                    return Results.Conflict(new { message = "میزی با این نام در شعبه وجود دارد." });
                var seat = new SeatResource { Id = Guid.NewGuid(), BranchId = input.BranchId, Label = label,
                    Seats = input.Seats, OnlineSeats = input.OnlineSeats, DefaultVisitMinutes = input.Minutes,
                    CleanupMinutes = 10, MinimumKind = input.MinimumRial == 0 ? MinimumKind.None : MinimumKind.PerTable,
                    MinimumRial = input.MinimumRial };
                db.AddRange(seat, new AuditRecord { Id = Guid.NewGuid(), ActorId = actor.Actor, BranchId = input.BranchId,
                    CorrelationId = Guid.NewGuid(), TargetId = seat.Id, TargetKind = "SeatResource", Action = "SeatResourceCreated",
                    RecordedUtc = new PreviewClock().GetUtcNow() });
                await db.SaveChangesAsync(ct);
                return Results.Ok(new { seatId = seat.Id });
            }
            finally { initializer.Release(); }
        });
        routes.MapPost("/owner-menu", async (MenuRequest input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Owner) return Results.StatusCode(403);
            var outcome = await new MenuPublicationWriter(db, new PreviewClock())
                .SetPublishedAsync(actor.Actor, input.BranchId ?? actor.Branch, input.ItemId, input.Publish, ct);
            return outcome is MenuPublishOutcome.Changed or MenuPublishOutcome.Replayed ?
                Results.Ok(new { published = input.Publish }) : Results.Conflict(new { message = "وضعیت منو تغییر نکرد.", status = outcome.ToString() });
        });
        routes.MapPost("/menu-price", async (MenuPriceRequest input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Owner || !await new BranchAccessReader(db).CanOwnerReadAsync(actor.Actor,input.BranchId,ct))
                return Results.StatusCode(403);
            if (input.PriceRial is < 1000 or > 100_000_000) return Results.BadRequest();
            var stamp = SandboxElapsedClock.Instance.GetUtcNow();
            var r = await new VersionedMenuPrices(db, new SandboxActionClock(stamp)).AppendAsync(actor.Actor, input.BranchId, input.VariantId,
                input.PriceRial, stamp, 2000, ct);
            return r.Outcome is PriceWriteOutcome.Recorded or PriceWriteOutcome.Replayed ?
                Results.Ok(new { status = r.Outcome.ToString(), warning = r.IncreasedAboveThreshold }) :
                Results.Conflict(new { message = "نسخهٔ قیمت ثبت نشد؛ وضعیت منو را بررسی کنید.", status = r.Outcome.ToString() });
        });
        routes.MapPost("/weekly-hours", async (WeeklyRequest input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Owner || !await new BranchAccessReader(db).CanOwnerReadAsync(actor.Actor,input.BranchId,ct))
                return Results.StatusCode(403);
            if (!TimeOnly.TryParseExact(input.Opens, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) ||
                !TimeOnly.TryParseExact(input.Closes, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to) || from == to)
                return Results.BadRequest(new { message = "ساعت کاری معتبر نیست." });
            var other = await db.Set<OperatingHours>().AsNoTracking().Where(h => h.BranchId == input.BranchId && h.Weekday != DemoDay.DayOfWeek)
                .Select(h => new WeeklyOpening(h.Weekday, h.OpensAt, h.ClosesAt)).ToListAsync(ct);
            other.Add(new(DemoDay.DayOfWeek, from, to));
            var r = await new WeeklyHoursWriter(db, SandboxElapsedClock.Instance).ReplaceAsync(actor.Actor, input.BranchId, other, ct);
            return r is CalendarWriteOutcome.Recorded or CalendarWriteOutcome.Replayed ? Results.Ok(new { status = r.ToString() }) :
                Results.Conflict(new { message = r == CalendarWriteOutcome.Collision ? "ساعات جدید با رزرو ثبت‌شده تداخل دارد." : "ساعات کاری ثبت نشد.", status = r.ToString() });
        });
        routes.MapPost("/owner-calendar", async (CalendarRequest input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Owner) return Results.StatusCode(403);
            if (!TimeOnly.TryParseExact(input.Starts, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) ||
                !TimeOnly.TryParseExact(input.Ends, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until) || until <= from)
                return Results.BadRequest(new { message = "بازهٔ زمانی معتبر نیست." });
            var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
            var fromUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DemoDay.ToDateTime(from), zone));
            var untilUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DemoDay.ToDateTime(until), zone));
            var outcome = await new CapacityCalendarWriter(db, new PreviewClock()).BlockAsync(actor.Actor,
                new(input.RequestId, input.BranchId ?? actor.Branch, input.SeatId, fromUtc, untilUtc, input.WalkIn ? OccupancyKind.WalkIn : null), ct);
            return outcome is CalendarWriteOutcome.Recorded or CalendarWriteOutcome.Replayed ?
                Results.Ok(new { status = outcome.ToString() }) : Results.Conflict(new
                { message = outcome == CalendarWriteOutcome.Collision ? "این بازه با رزرو یا اشغال قبلی تداخل دارد." : "بازه ثبت نشد.", status = outcome.ToString() });
        });
        routes.MapPost("/draft", async (DraftRequest input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role is not (Role.Owner or Role.Marketer)) return Results.StatusCode(403);
            var access = new BranchAccessReader(db);
            if (!(actor.Role == Role.Owner ? await access.CanOwnerReadAsync(actor.Actor, input.BranchId, ct)
                : await access.HasScopedPermissionAsync(actor.Actor, input.BranchId, "Offers.Draft", ct)))
                return Results.StatusCode(403);
            if (input.Discount is < 10 or > 99 || !TimeOnly.TryParseExact(input.Starts, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var starts) ||
                !TimeOnly.TryParseExact(input.Ends, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var ends))
                return Results.BadRequest(new { message = "زمان یا درصد تخفیف معتبر نیست." });
            var city = await db.Branches.AsNoTracking().Where(b => b.Id == input.BranchId)
                .Select(b => (Guid?)b.CityId).SingleOrDefaultAsync(ct);
            if (city is null) return Results.NotFound();
            var policy = new SandboxOfferPolicyStore(db, new PreviewClock());
            return await policy.InCityLockAsync<IResult>(city.Value, async () =>
            {
                var limits = await policy.ReadAsync(city.Value, ct);
                if (input.Discount > limits.MaximumPercent)
                    return Results.Conflict(new { message = $"سقف فعلی تخفیف برای پیشنهاد تازه {limits.MaximumPercent} درصد است.",
                        code = "discount_above_limit", limits.MaximumPercent });
                var r = await new OfferWorkflow(db, new PreviewClock()).DraftAsync(actor.Actor,
                    new(input.BranchId, DemoDay, DemoDay, starts, ends, input.Discount * 100, 4),
                    new(SandboxOfferPolicyStore.MinimumPercent * 100, limits.MaximumPercent * 100), ct);
                return r.Outcome == OfferWriteOutcome.Created ? Results.Ok(new { offerId = r.OfferId }) :
                    Results.Conflict(new { message = "پیشنهاد ثبت نشد.", status = r.Outcome.ToString() });
            }, ct);
        });
        routes.MapPost("/owner", async (OwnerRequest input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Owner) return Results.StatusCode(403);
            var r = await new OfferWorkflow(db, new PreviewClock()).OwnerReviewAsync(actor.Actor, input.OfferId, input.Approve, ct);
            return OfferResult(r);
        });
        routes.MapGet("/commission/{branchId:guid}", async (Guid branchId, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role is not (Role.Marketer or Role.Manager) ||
                !await new BranchAccessReader(db).HasScopedPermissionAsync(actor.Actor, branchId, "Commission.Configure", ct))
                return Results.StatusCode(403);
            var active = await db.Set<CommissionSchedule>().AsNoTracking().Where(s => s.BranchId == branchId)
                .OrderByDescending(s => s.Revision).FirstOrDefaultAsync(ct);
            if (active is null) return Results.NotFound();
            var tiers = await db.Set<CommissionTier>().AsNoTracking().Where(t => t.ScheduleId == active.Id)
                .OrderBy(t => t.MinimumRialInclusive).Select(t => new MoneyBand(t.MinimumRialInclusive, t.MaximumRialInclusive, t.RateBasisPoints)).ToListAsync(ct);
            return Results.Ok(new { preview = true, active.Revision, bands = tiers });
        });
        routes.MapPost("/commission", async (CommissionInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role is not (Role.Marketer or Role.Manager) || input.RequestId == Guid.Empty || input.BranchId == Guid.Empty ||
                !await new BranchAccessReader(db).HasScopedPermissionAsync(actor.Actor, input.BranchId, "Commission.Configure", ct))
                return Results.StatusCode(403);
            if (input.Bands is not { Length: >=1 and <=8 } || input.Bands.Any(b => b.BasisPoints is <0 or >2500))
                return Results.BadRequest(new { message = "نرخ آزمایشی باید بین ۰ تا ۲۵ درصد و در یک تا هشت پلکان باشد." });
            var ordered = input.Bands.OrderBy(b => b.FromRial).ToArray();
            try { CommissionBook.SelectFullOrderBand(ordered, 0); }
            catch (ArgumentException) { return Results.BadRequest(new { message = "پلکان از صفر شروع شود و فاصله یا هم‌پوشانی نداشته باشد." }); }
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var locked = await db.Database.SqlQuery<Guid>($"""
                  SELECT Id AS [Value] FROM dbo.Branches WITH (UPDLOCK,HOLDLOCK) WHERE Id={input.BranchId}
                  """).SingleOrDefaultAsync(ct);
            if (locked == Guid.Empty) return Results.NotFound();
            var replay = await (from a in db.Set<AuditRecord>().AsNoTracking()
                join s in db.Set<CommissionSchedule>().AsNoTracking() on a.TargetId equals s.Id
                where a.ActorId == actor.Actor && a.CorrelationId == input.RequestId && a.TargetKind == "CommissionSchedule" &&
                    s.BranchId == input.BranchId select s).SingleOrDefaultAsync(ct);
            if (replay is not null)
            {
                var old = await db.Set<CommissionTier>().AsNoTracking().Where(t => t.ScheduleId == replay.Id)
                    .OrderBy(t => t.MinimumRialInclusive).Select(t => new MoneyBand(t.MinimumRialInclusive,t.MaximumRialInclusive,t.RateBasisPoints)).ToListAsync(ct);
                return old.SequenceEqual(ordered) ? Results.Ok(new { replay.Revision, preview = true }) :
                    Results.Conflict(new { message = "این درخواست برای ارقام دیگری ثبت شده بود." });
            }
            var prev = await db.Set<CommissionSchedule>().Where(s => s.BranchId == input.BranchId)
                .OrderByDescending(s => s.Revision).FirstOrDefaultAsync(ct);
            var now = new PreviewClock().GetUtcNow();
            var begin = prev is not null && prev.EffectiveFromUtc >= now ? prev.EffectiveFromUtc.AddTicks(1) : now;
            if (prev is not null)
            {
                if (prev.EffectiveUntilUtc is not null) return Results.Conflict(new { message = "نسخهٔ فعلی قابل بستن نیست." });
                prev.EffectiveUntilUtc = begin;
                await db.SaveChangesAsync(ct);
            }
            var schedule = new CommissionSchedule { Id = Guid.NewGuid(), BranchId = input.BranchId,
                Revision = checked((prev?.Revision ?? 0)+1), EffectiveFromUtc = begin };
            db.Add(schedule);
            db.AddRange(ordered.Select(b => new CommissionTier { Id = Guid.NewGuid(), ScheduleId = schedule.Id,
                MinimumRialInclusive = b.FromRial, MaximumRialInclusive = b.ThroughRial, RateBasisPoints = b.BasisPoints }));
            db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor.Actor, BranchId = input.BranchId,
                TargetId = schedule.Id, TargetKind = "CommissionSchedule", Action = "CommissionScheduleVersioned",
                CorrelationId = input.RequestId, RecordedUtc = now });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { schedule.Revision, preview = true });
        });
        routes.MapGet("/manager-access", async (KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Manager) return Results.StatusCode(403);
            if (!fixtures.TryGetValue((Role.Marketer, 1), out var marketer)) return Results.Ok(new { initialized = false, branches = Array.Empty<object>() });
            var rows = await db.Branches.AsNoTracking().Where(b => b.CityId == actor.City && b.Id != marketer.Branch)
                .Select(b => new { b.Id, b.Name }).Take(40).ToListAsync(ct);
            var view = new List<object>();
            var access = new BranchAccessReader(db);
            foreach (var b in rows)
                if (await access.HasScopedPermissionAsync(actor.Actor, b.Id, "Roles.AssignMarketer", ct))
                    view.Add(new { b.Id, b.Name, draft = await access.HasScopedPermissionAsync(marketer.Actor,b.Id,"Offers.Draft",ct),
                        commission = await access.HasScopedPermissionAsync(marketer.Actor,b.Id,"Commission.Configure",ct) });
            return Results.Ok(new { initialized = true, branches = view });
        });
        routes.MapPost("/manager-access", async (MarketerGrant input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Manager || input.RequestId == Guid.Empty || input.BranchId == Guid.Empty ||
                !await new BranchAccessReader(db).HasScopedPermissionAsync(actor.Actor, input.BranchId, "Roles.AssignMarketer", ct))
                return Results.StatusCode(403);
            if (!fixtures.TryGetValue((Role.Marketer, 1), out var marketer) || input.BranchId == marketer.Branch)
                return Results.Conflict(new { message = "بازاریاب نمونه هنوز وارد نشده یا این شعبهٔ پایه است." });
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var locked = await db.Database.SqlQuery<Guid>($"""
                SELECT Id AS [Value] FROM dbo.AspNetUsers WITH (UPDLOCK,HOLDLOCK) WHERE Id={marketer.Actor}
                """).SingleOrDefaultAsync(ct);
            if (locked == Guid.Empty) return Results.NotFound();
            var reason = $"draft:{input.Draft};commission:{input.Commission}";
            var old = await db.Set<AuditRecord>().AsNoTracking().SingleOrDefaultAsync(a => a.ActorId == actor.Actor &&
                a.CorrelationId == input.RequestId && a.TargetKind == "MarketerDemoScope", ct);
            if (old is not null)
                return old.BranchId == input.BranchId && old.ReasonCode == reason ? Results.Ok(new { saved = true, replay = true }) :
                    Results.Conflict(new { message = "این درخواست با تنظیم متفاوت قبلاً ثبت شده." });
            var removable = await db.Set<ScopedRoleAssignment>().Where(a => a.UserId == marketer.Actor && a.BranchId == input.BranchId &&
                db.Set<RolePermission>().Any(p => p.RoleId == a.RoleId && (p.PermissionKey == "Offers.Draft" || p.PermissionKey == "Commission.Configure")) &&
                !db.Set<RolePermission>().Any(p => p.RoleId == a.RoleId && p.PermissionKey != "Offers.Draft" && p.PermissionKey != "Commission.Configure"))
                .ToListAsync(ct);
            db.RemoveRange(removable);
            if (input.Draft || input.Commission)
            {
                var grant = new IdentityRole<Guid> { Id = Guid.NewGuid() };
                db.AddRange(grant, new ScopedRoleAssignment { Id = Guid.NewGuid(), BranchId = input.BranchId, UserId = marketer.Actor, RoleId = grant.Id });
                if (input.Draft) db.Add(new RolePermission { RoleId = grant.Id, PermissionKey = "Offers.Draft" });
                if (input.Commission) db.Add(new RolePermission { RoleId = grant.Id, PermissionKey = "Commission.Configure" });
            }
            db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor.Actor, TargetId = marketer.Actor, BranchId = input.BranchId,
                CorrelationId = input.RequestId, TargetKind = "MarketerDemoScope", Action = "SandboxRoleScopeChanged",
                ReasonCode = reason, RecordedUtc = new PreviewClock().GetUtcNow() });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { saved = true, replay = false });
        });
        routes.MapGet("/manager-workspace", async (KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Manager) return Results.StatusCode(403);
            var branches = await db.Branches.AsNoTracking().Where(b => b.CityId == actor.City).OrderBy(b => b.Name)
                .Select(b => new { b.Id, b.Name }).Take(40).ToListAsync(ct);
            var access = new BranchAccessReader(db);
            var reports = new List<object>();
            var cases = new List<object>();
            var ratings = new List<object>();
            var start = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
            foreach (var b in branches)
            {
                var report = await new BranchOperationsReader(db).ReadAsync(actor.Actor, b.Id, start, start.AddDays(1), ct);
                if (report is not null) reports.Add(new { b.Name, report });
                var refund = await access.HasScopedPermissionAsync(actor.Actor, b.Id, "Finance.NoShowRefund", ct);
                var dispute = await access.HasScopedPermissionAsync(actor.Actor, b.Id, "Invoices.Resolve", ct);
                var rows = await (from c in db.Set<PurchaseCase>().AsNoTracking()
                    join p in db.Set<Purchase>().AsNoTracking() on c.PurchaseId equals p.Id
                    where p.BranchId == b.Id && c.State == ReviewState.Pending &&
                        (refund && c.Kind == CaseKind.NoShowRefund || dispute && c.Kind == CaseKind.Dispute)
                    orderby c.OpenedUtc descending
                    select new { c.Id, c.PurchaseId, c.InvoiceId, kind = c.Kind.ToString(), reason = c.PrivateReason,
                        branch = b.Name, p.NominalRial }).Take(30).ToListAsync(ct);
                cases.AddRange(rows);
                var privateScores = await new CustomerEngagementWriter(db, authClock).ReviewCommentsAsync(actor.Actor, b.Id, ct);
                if (privateScores is not null)
                    ratings.AddRange(privateScores.Select(x => new { branch = b.Name, x.Stars, x.PrivateComment }));
            }
            return Results.Ok(new { preview = true, reports, cases, ratings, live = false });
        });
        routes.MapPost("/manager-refund", async (RefundReview form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Manager) return Results.StatusCode(403);
            var opened = await db.Set<PurchaseCase>().AsNoTracking().Where(c => c.Id == form.CaseId)
                .Select(c => (DateTimeOffset?)c.OpenedUtc).SingleOrDefaultAsync(ct);
            if (opened is null) return Results.NotFound();
            var r = await new NoShowRefundWriter(db, new SandboxActionClock(opened.Value.AddMinutes(1)))
                .DecideAsync(actor.Actor, form.CaseId, form.Approve, ct);
            return r.Outcome is NoShowRefundOutcome.Approved or NoShowRefundOutcome.Declined or NoShowRefundOutcome.Replayed ?
                Results.Ok(new { status = r.Outcome.ToString(), r.WalletRial }) :
                Results.Conflict(new { message = "بررسی درخواست به نتیجه نرسید.", status = r.Outcome.ToString() });
        });
        routes.MapPost("/manager-correct", async (IssueRequest input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Manager) return Results.StatusCode(403);
            var opened = await db.Set<PurchaseCase>().AsNoTracking()
                .Where(c => c.PurchaseId == input.PurchaseId && c.Kind == CaseKind.Dispute && c.State == ReviewState.Pending)
                .Select(c => (DateTimeOffset?)c.OpenedUtc).MaxAsync(ct);
            if (opened is null) return Results.Conflict(new { message = "اعتراض باز برای این سفارش وجود ندارد." });
            var r = await new InvoiceIssueWriter(db, new SandboxActionClock(opened.Value.AddMinutes(1)))
                .IssueAsync(actor.Actor, input.PurchaseId, input.RequestId, input.ConsumedRial, true, new InvoiceDeadlines(), ct);
            return r.Outcome is InvoiceIssueOutcome.Issued or InvoiceIssueOutcome.Replayed ?
                Results.Ok(new { invoiceId = r.InvoiceId, r.Revision }) :
                Results.Conflict(new { message = "اصلاح فاکتور ثبت نشد.", status = r.Outcome.ToString() });
        });
        routes.MapGet("/manager-integration-probe", async Task<IResult> (string? kind, Guid? branchId,
            KafeDbContext db, HttpContext http, IWebHostEnvironment env, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Manager) return Results.StatusCode(403);
            if (!Enum.TryParse<IntegrationKind>(kind, true, out var k) || !Enum.IsDefined(k))
                return Results.BadRequest(new { message = "نوع اتصال آزمایشی معتبر نیست." });
            var branch = branchId ?? actor.Branch;
            if (!await new BranchAccessReader(db).HasScopedPermissionAsync(actor.Actor, branch, "Integrations.Configure", ct))
                return Results.StatusCode(403);
            http.Response.Headers.CacheControl = "no-store";
            var selected = await new IntegrationConfigurationWriter(db, new PreviewClock()).ResolveSandboxAsync(k, branch, ct);
            if (selected is null) return Results.Ok(new { status = "disabled", live = false });
            // No outbound HTTP, payment, SMS, geolocation, routing provider or secret access.
            var ok = k switch
            {
                IntegrationKind.Payment => selected.Provider == "mock-payment" &&
                    selected.Options?.AmountUnit == GatewayMoneyUnit.Rial,
                IntegrationKind.Messaging => selected.Provider == "mock-messaging" &&
                    selected.Options?.Template == "preview-otp",
                IntegrationKind.Map => selected.Provider == "local-map" &&
                    selected.Options?.MapCenter is { } center && center.Latitude is >= -90 and <= 90 && center.Longitude is >= -180 and <= 180 &&
                    env.WebRootFileProvider.GetFileInfo("maps/bushehr-streets.json").Exists,
                _ => selected.Provider == "local-routing" && selected.Options?.TravelMode == RouteMode.Walking &&
                    env.WebRootFileProvider.GetFileInfo("maps/bushehr-streets.json").Exists
            };
            return Results.Ok(new { status = ok ? "ready" : "missing", selected.Revision,
                selected.TimeoutSeconds, live = false });
        });

        routes.MapPost("/manager-integration", async (IntegrationInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Manager) return Results.StatusCode(403);
            if (!Enum.TryParse<IntegrationKind>(input.Kind, true, out var kind) || !Enum.IsDefined(kind)) return Results.BadRequest();
            (string key, IntegrationPublicOptions cfg) = kind switch
            {
                IntegrationKind.Payment => ("mock-payment", new IntegrationPublicOptions(AmountUnit: GatewayMoneyUnit.Rial)),
                IntegrationKind.Messaging => ("mock-messaging", new IntegrationPublicOptions(Template: "preview-otp")),
                IntegrationKind.Map => ("local-map", new IntegrationPublicOptions(MapCenter: new(28.9234m, 50.8357m))),
                _ => ("local-routing", new IntegrationPublicOptions(TravelMode: RouteMode.Walking))
            };
            var r = await new IntegrationConfigurationWriter(db, new PreviewClock()).SaveAsync(actor.Actor,
                new(input.RequestId, kind, key, true, actor.City, null, input.Timeout, input.Enable, Options: cfg), ct);
            return r.Outcome is IntegrationRevisionOutcome.Changed or IntegrationRevisionOutcome.Replayed ?
                Results.Ok(new { r.Revision, live = false }) :
                Results.Conflict(new { message = "تنظیم آزمایشی ثبت نشد.", status = r.Outcome.ToString() });
        });
        routes.MapGet("/manager-offer-rules", async Task<IResult> (KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Manager || !await new BranchAccessReader(db)
                .HasScopedPermissionAsync(actor.Actor, actor.Branch, "Offers.Policy", ct)) return Results.StatusCode(403);
            var r = await new SandboxOfferPolicyStore(db, new PreviewClock()).ReadAsync(actor.City, ct);
            return Results.Ok(new { minimumPercent = SandboxOfferPolicyStore.MinimumPercent, r.MaximumPercent, r.Revision, live = false });
        });
        routes.MapPost("/manager-offer-rules", async Task<IResult>
            (OfferRuleInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Manager || !await new BranchAccessReader(db)
                .HasScopedPermissionAsync(actor.Actor, actor.Branch, "Offers.Policy", ct)) return Results.StatusCode(403);
            if (input.MaximumPercent is < 10 or > 99 || input.ExpectedRevision < 0)
                return Results.BadRequest(new { message = "سقف باید بین ۱۰ تا ۹۹ درصد باشد." });
            var policy = new SandboxOfferPolicyStore(db, new PreviewClock());
            return await policy.InCityLockAsync<IResult>(actor.City, async () =>
            {
                var r = await policy.SaveLockedAsync(actor.Actor, actor.City, input.ExpectedRevision, input.MaximumPercent, ct);
                return r is null ? Results.Conflict(new { message = "قواعد تغییر کرده‌اند؛ دوباره نسخهٔ فعلی را بخوانید.", code = "stale_rule" }) :
                    Results.Ok(new { minimumPercent = SandboxOfferPolicyStore.MinimumPercent, r.MaximumPercent, r.Revision, live = false });
            }, ct);
        });
        routes.MapPost("/manager", async (ManagerRequest input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await Actor(db, http, ct);
            if (actor is null) return Results.Unauthorized();
            if (actor.Role != Role.Manager) return Results.StatusCode(403);
            if (!Enum.TryParse<ManagerOfferCommand>(input.Decision, true, out var decision) || !Enum.IsDefined(decision))
                return Results.BadRequest();
            if (decision != ManagerOfferCommand.Approve)
                return OfferResult(await new OfferWorkflow(db, new PreviewClock()).ManagerReviewAsync(actor.Actor, input.OfferId, decision, ct));
            var offer = await db.Set<BranchOffer>().AsNoTracking().Where(o => o.Id == input.OfferId)
                .Select(o => new { o.BranchId }).SingleOrDefaultAsync(ct);
            if (offer is null) return Results.NotFound();
            if (!await new BranchAccessReader(db).HasScopedPermissionAsync(actor.Actor, offer.BranchId, "Offers.Review", ct))
                return Results.StatusCode(403);
            var city = await db.Branches.AsNoTracking().Where(b => b.Id == offer.BranchId)
                .Select(b => b.CityId).SingleAsync(ct);
            var policy = new SandboxOfferPolicyStore(db, new PreviewClock());
            return await policy.InCityLockAsync<IResult>(city, async () =>
            {
                var current = await db.Set<BranchOffer>().AsNoTracking().Where(o => o.Id == input.OfferId)
                    .Select(o => new { o.DiscountBasisPoints, o.ManagerApproval }).SingleOrDefaultAsync(ct);
                if (current is null) return Results.NotFound();
                var rule = await policy.ReadAsync(city, ct);
                if (current.ManagerApproval != ReviewState.Accepted && current.DiscountBasisPoints > rule.MaximumPercent * 100)
                    return Results.Conflict(new { message = "این پیش‌نویس از سقف فعلی تخفیف بالاتر است؛ نمی‌توان آن را منتشر کرد.",
                        code = "discount_above_limit", rule.MaximumPercent });
                return OfferResult(await new OfferWorkflow(db, new PreviewClock()).ManagerReviewAsync(actor.Actor, input.OfferId, decision, ct));
            }, ct);
        });
    }

    private static IResult OfferResult(OfferWriteOutcome outcome) => outcome switch
    {
        OfferWriteOutcome.Updated or OfferWriteOutcome.Unchanged => Results.Ok(new { status = outcome.ToString() }),
        OfferWriteOutcome.Forbidden => Results.StatusCode(403),
        _ => Results.Conflict(new { message = "پیشنهاد در وضعیت مناسب این اقدام نیست.", status = outcome.ToString() })
    };

    private static async Task<Fixture> Setup(KafeDbContext db, Role role, IDataProtectionProvider protection,
        IPasswordHasher<KafeUser> hashes, int alias, CancellationToken ct, Guid? resumedMarketer = null)
    {
        var anchorName = alias == 2 ? "کافه ماهور" : "کافه موج";
        var anchor = await (from b in db.Branches.AsNoTracking() join v in db.Businesses.AsNoTracking()
            on b.BusinessId equals v.Id where b.Name == anchorName select new { b.Id, b.CityId, v.OwnerId }).SingleAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var actual = role == Role.Owner ? await db.Users.SingleAsync(u => u.Id == anchor.OwnerId, ct) :
            resumedMarketer is Guid id ? await db.Users.SingleAsync(u=>u.Id==id,ct) : new KafeUser { Id = Guid.NewGuid() };
        if (resumedMarketer is not null &&
            (actual.UserName is not {Length:49} existing || !existing.StartsWith("PREVIEW-MARKETER-",StringComparison.Ordinal) ||
             !Guid.TryParseExact(existing[17..],"N",out _) ||
             !await (from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
                join p in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals p.RoleId
                where a.UserId==actual.Id && a.CityId==anchor.CityId && a.BranchId==null && p.PermissionKey=="Branch.RegisterMarketer"
                select a.Id).AnyAsync(ct)))
            throw new InvalidOperationException("The selected resumption account is not a scoped demo marketer.");
        if (role != Role.Owner && resumedMarketer is null) db.Users.Add(actual);
        else if(role==Role.Owner) { actual.PhoneNumber = alias == 2 ? "+989000000003" : "+989000000002"; actual.PhoneNumberConfirmed = true; }
        var pwd = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var secret = RandomNumberGenerator.GetBytes(32);
        var login = $"PREVIEW-{role.ToString().ToUpperInvariant()}-{Guid.NewGuid():N}";
        actual.UserName = actual.NormalizedUserName = login;
        actual.SecurityStamp = Guid.NewGuid().ToString("N");
        actual.TwoFactorEnabled = true;
        actual.PasswordHash = hashes.HashPassword(actual, pwd);
        if (role != Role.Owner && resumedMarketer is null)
        {
            async Task Grant(Guid? branchId, Guid? cityId, params string[] permissions)
            {
                var grant = new IdentityRole<Guid> { Id = Guid.NewGuid() };
                db.AddRange(grant, new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = actual.Id,
                    RoleId = grant.Id, BranchId = branchId, CityId = cityId });
                foreach (var permission in permissions)
                {
                    if (!await db.Set<Permission>().AsNoTracking().AnyAsync(p => p.Key == permission, ct))
                        db.Add(new Permission { Key = permission });
                    db.Add(new RolePermission { RoleId = grant.Id, PermissionKey = permission });
                }
            }
            if (role == Role.Manager)
                await Grant(null, anchor.CityId, "Offers.Review", "Offers.Policy", "Branch.MapApprove", "Branch.Admission",
                    "Reports.Branch", "Finance.NoShowRefund", "Invoices.Resolve", "Integrations.Configure", "Commission.Configure", "Roles.AssignMarketer", "Ratings.Review");
            else
            {
                await Grant(anchor.Id, null, "Offers.Draft", "Commission.Configure");
                await Grant(null, anchor.CityId, "Branch.RegisterMarketer", "Branch.MapMarketer");
            }
        }
        await db.SaveChangesAsync(ct);
        var encrypted = OrganizationSessions.ProtectProvisionedSecret(protection, actual.Id, secret);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.OrganizationMfa SET ProtectedSecret={encrypted},LastCounter=-1,FailedCount=0,LockedUntilUtc=NULL WHERE UserId={actual.Id};
            IF @@ROWCOUNT=0 INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount) VALUES ({actual.Id},{encrypted},-1,0);
            """, ct);
        await tx.CommitAsync(ct);
        return new(actual.Id, role, login, pwd, secret, anchor.CityId, anchor.Id);
    }

    private static string Code(byte[] secret, DateTimeOffset now)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, now.ToUnixTimeSeconds() / 30);
        var hash = HMACSHA1.HashData(secret, counter);
        var offset = hash[^1] & 15;
        var number = (BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(offset, 4)) & int.MaxValue) % 1_000_000;
        return number.ToString("D6", CultureInfo.InvariantCulture);
    }
    private sealed class PreviewClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 14, 10, 30, 0, TimeSpan.Zero);
    }
}