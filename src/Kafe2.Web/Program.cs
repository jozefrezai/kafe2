using System.Net;
using Kafe2.Web.Api;
using System.Text.RegularExpressions;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
// Set-HostedPreview.ps1 marks the published package, independently of portal settings.
const string previewMarker = "Kafe2.AnonymousPreview";
var anonymousPreview = File.Exists(Path.Combine(AppContext.BaseDirectory, previewMarker)) ||
    File.Exists(Path.Combine(builder.Environment.ContentRootPath, previewMarker));
var stagingMarkers=new[]{Path.Combine(AppContext.BaseDirectory,Kafe2.Web.IsolatedStageProfile.MarkerFile),
    Path.Combine(builder.Environment.ContentRootPath,Kafe2.Web.IsolatedStageProfile.MarkerFile)}.Distinct(StringComparer.Ordinal).Where(File.Exists).ToArray();
var staging=stagingMarkers.Length!=0;
if(staging&&stagingMarkers.Any(p=>File.ReadAllText(p)!=Kafe2.Web.IsolatedStageProfile.MarkerValue))
    throw new InvalidOperationException("Invalid isolated staging package marker.");
var name = Environment.GetEnvironmentVariable("KAFE2_WEB_SANDBOX");
var sandbox = !string.IsNullOrEmpty(name);
using var authorized=Phase10AuthorizedClientProfile.FromEnvironment(builder.Environment,
    Environment.GetEnvironmentVariable,sandbox);
if (staging && (anonymousPreview || sandbox || authorized is not null))
    throw new InvalidOperationException("Isolated staging cannot host another profile.");
if (anonymousPreview && (sandbox || authorized is not null))
    throw new InvalidOperationException("Anonymous preview cannot host a test profile.");
if(authorized is not null)
    authorized.Register(builder);
var ui13BrowserRequested = Environment.GetEnvironmentVariable("KAFE2_UI13_ROLE_BROWSER");
if (ui13BrowserRequested is not null && (ui13BrowserRequested != "1" || authorized is null))
    throw new InvalidOperationException("Browser role acceptance requires the guarded independent HTTPS profile.");
var ui13Browser = ui13BrowserRequested == "1";
if(ui13Browser) Kafe2.Web.Ui13CustomerPortal.Register(builder.Services);
var phase10Profile=Environment.GetEnvironmentVariable("KAFE2_PHASE10_WEB_ACCEPTANCE");
var integratedPrivate=phase10Profile is not null;
if(integratedPrivate && (phase10Profile!="1" || !sandbox || !builder.Environment.IsEnvironment("V3LocalProbe") ||
    name!=Environment.GetEnvironmentVariable("KAFE2_PHASE10_WEB_DATABASE") || name!=Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB") ||
    Kafe2.Web.LocalMarketerGate.AnyRestriction(Environment.GetEnvironmentVariable)))
    throw new InvalidOperationException("Private API acceptance requires the explicit isolated V3 sandbox.");
var port = int.TryParse(Environment.GetEnvironmentVariable("KAFE2_WEB_PREVIEW_PORT"), out var requestedPort) && requestedPort is >= 5189 and <= 5202 ? requestedPort : 5189;
if (sandbox)
{
    if (!OperatingSystem.IsWindows() || !Regex.IsMatch(name!, @"\AKafe2_Demo_[a-f0-9]{12}\z", RegexOptions.CultureInvariant))
        throw new InvalidOperationException("For visual testing use only a dedicated Kafe2 Demo LocalDB.");
    builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
    var connection = new SqlConnectionStringBuilder { DataSource = @"(localdb)\MSSQLLocalDB", InitialCatalog = name,
        IntegratedSecurity = true, TrustServerCertificate = true, ConnectTimeout = 5 };
    builder.Services.AddDbContext<KafeDbContext>(options => options.UseSqlServer(connection.ConnectionString));
    GrowthSandboxUi.RegisterPreviewReportWorker(builder.Services);
    if(integratedPrivate) Phase10WebAcceptance.Register(builder.Services,connection.ConnectionString);
}
var localGoogle=Kafe2.Web.LocalMarketerGoogleLogin.TryConfigure(Environment.GetEnvironmentVariable,sandbox,port);
if(localGoogle is not null)
{
    builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics",LogLevel.Warning);
    localGoogle.Register(builder.Services);
}
var normalPortals = !anonymousPreview && !sandbox && authorized is null;
if (normalPortals)
    CafeOwnerEnrollmentStore.RegisterInvitations(builder.Services);
// An isolated package with missing or invalid staging proof remains usable only as a closed portal shell.
// Do not connect on an unconfigured package or auto-migrate.
var verifiedStageConnection = staging && Kafe2.Web.IsolatedStageProfile.TryRead(builder.Configuration) is { } stageProfile
    ? await stageProfile.VerifyAsync() : null;
var portalOnlyDatabase = normalPortals && (!staging || verifiedStageConnection is not null) &&
    Kafe2.Web.NormalPortalBootstrap.Register(builder,verifiedStageConnection);
var app = builder.Build();
var googleMarket = staging ? null : Kafe2.Web.GoogleMapMarketGate.FromEnvironment(sandbox, Environment.GetEnvironmentVariable);
if(staging)app.Use(async (http,next)=>{
    if(!Kafe2.Web.IsolatedStageProfile.IsExpectedRequest(http)){http.Response.Headers.CacheControl="private, no-store";http.Response.StatusCode=403;return;}
    await next();
});
if(authorized is not null)
    app.Use(async (http,next)=>{
        if(!authorized.IsExpectedRequest(http)){http.Response.StatusCode=403;return;}
        if(!http.Request.Path.StartsWithSegments("/api/v1") && !(ui13Browser && (Kafe2.Web.Ui13OrganizationPortal.IsBrowserRoute(http.Request.Path) || Kafe2.Web.Ui13CustomerPortal.IsPage(http.Request.Path) || Kafe2.Web.Ui13CustomerPortal.IsAsset(http.Request.Path) || Kafe2.Web.Ui13CustomerPortal.IsEndpoint(http.Request.Path)))){http.Response.StatusCode=404;return;}
        await next();
    });
app.Use(async (http, next) =>
{
    if (sandbox && (http.Request.Host.Value != $"127.0.0.1:{port}" || !Equals(http.Connection.RemoteIpAddress, IPAddress.Loopback)))
    { http.Response.StatusCode = 403; return; }
    http.Response.Headers["X-Content-Type-Options"] = "nosniff";
    var mapEligible = googleMarket?.CanUse(http) == true;
    if (http.Request.Path is { Value: "/" or "/index.html" }) http.Response.Headers.CacheControl = "private, no-store";
    http.Response.Headers["Referrer-Policy"] = mapEligible ? "strict-origin-when-cross-origin" : "no-referrer";
    const string basePolicy = "default-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'; ";
    var mapHome = http.Request.Path is { Value: "/" or "/index.html" or "/ops.html" or "/vendor/maplibre-5.24.0/maplibre-gl-csp-worker.js" };
    http.Response.Headers["Content-Security-Policy"] = basePolicy + (mapHome ?
        "connect-src 'self' https://tiles.openfreemap.org; img-src 'self' data: blob: https://tiles.openfreemap.org; worker-src 'self';" :
        mapEligible ?
        "script-src 'self' https://maps.googleapis.com https://maps.gstatic.com; " +
        "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; font-src 'self' https://fonts.gstatic.com; " +
        "connect-src 'self' https://*.googleapis.com https://*.gstatic.com https://*.google.com; " +
        "img-src 'self' data: blob: https://*.googleapis.com https://*.gstatic.com https://*.google.com https://*.googleusercontent.com;" :
        "img-src 'self' data:;");
    await next();
});
app.Use(async (http,next) =>
{
    if(http.Request.Path.Equals(new PathString("/ui13-enter.html"), StringComparison.OrdinalIgnoreCase) ||
       http.Request.Path.Value is "/ui13-organization.html" or "/ui13-customer.html" ||
       (!ui13Browser && (sandbox || authorized is not null) && (http.Request.Path.Value is "/ui13-organization.js" or "/ui13-customer.js")))
    { http.Response.StatusCode=404; return; }
    await next();
});
if(localGoogle is not null) app.UseAuthentication();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/discovery/map-provider", (HttpContext http) =>
{
    http.Response.Headers.CacheControl = "no-store";
    return googleMarket?.CanUse(http) == true ? Results.Ok(new { enabled = true, publicKey = googleMarket.PublicKey, mapId = googleMarket.MapId }) :
        Results.Ok(new { enabled = false });
});
app.MapGet("/api/discovery", async (HttpContext http, string? q, string? sort, decimal? lat, decimal? lon, CancellationToken ct) =>
{
    http.Response.Headers.CacheControl = "no-store";
    if (q?.Length > 120 || lat.HasValue != lon.HasValue || lat is < -90 or > 90 || lon is < -180 or > 180)
        return Results.BadRequest(new { message = "جست‌وجو یا موقعیت معتبر نیست." });
    if (portalOnlyDatabase) return await Kafe2.Web.NormalPublicDiscovery.ListAsync(http, q, sort, lat, lon, ct);
    var context = http.RequestServices.GetService<KafeDbContext>();
    if (context is null) return Results.Ok(new { preview = false, offers = Array.Empty<PublicOffer>() });
    var city = await context.Cities.AsNoTracking().Where(c => c.Name == "بوشهر نمونه").Select(c => c.Id).SingleOrDefaultAsync(ct);
    if (city == Guid.Empty) return Results.Ok(new { preview = true, offers = Array.Empty<PublicOffer>() });
    var clock = SandboxElapsedClock.Instance;
    var offers = await new PublicOfferSearch(context, clock).BrowseAsync(new OfferSearch(city, q,
        sort == "name" ? OfferSort.Name : sort == "near" && lat.HasValue ? OfferSort.Distance : OfferSort.Discount, lat, lon), ct);
    if (GrowthSandboxUi.Enabled)
    {
        var advertising = await GrowthSandboxUi.DiscoveryAdvertising(context, city, offers.Select(o => o.BranchId).ToArray(), ct);
        return Results.Ok(new { preview = true, offers, advertising });
    }
    return Results.Ok(new { preview = true, offers });
});
app.MapGet("/api/discovery/branch/{branchId:guid}", async (Guid branchId, Guid offerId, int? party, DateOnly? date,
    HttpContext http, CancellationToken ct) =>
{
    http.Response.Headers.CacheControl = "no-store";
    if (party is < 1 or > 12) return Results.BadRequest(new { message = "تعداد نفرات معتبر نیست." });
    if (portalOnlyDatabase) return await Kafe2.Web.NormalPublicDiscovery.DetailAsync(http, branchId, offerId, date, ct);
    var context = http.RequestServices.GetService<KafeDbContext>();
    if (context is null) return Results.NotFound();
    var branch = await new PublicBranchReader(context).FindAsync(branchId, ct);
    if (branch is null) return Results.NotFound();
    var clock = SandboxElapsedClock.Instance;
    var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(),
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran")).DateTime);
    var latest = today.AddDays(6);
    var day = date ?? today;
    if (day < today || day > latest) return Results.BadRequest(new { message = "تاریخ مراجعه باید در هفت روز قابل انتخاب باشد." });
    var grid = await new AvailabilityGridReader(context, clock).ReadAsync(branchId, offerId, day, party ?? 2, ct);
    var menu = await new VersionedMenuPrices(context, clock).PublicMenuAsync(branchId, ct);
    var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
    return Results.Ok(new { preview = true, branch.Name, branch.Address, date = day, firstDate = today, lastDate = latest,
        slots = grid?.Slots.Take(16).Select(s => new { s.StartsUtc, time = TimeZoneInfo.ConvertTime(s.StartsUtc, zone).ToString("HH:mm"),
            tables = s.Tables.Count, minimumRial = s.Tables.Min(t => t.MinimumRial) }),
        menu = menu.Take(40).Select(i => new { i.VariantId, i.Name, i.Size, i.Ingredients, i.PriceRial, i.InStock, i.PreparationMinutes }) });
});
if (sandbox) DiscoverySandboxFlow.Map(app,integratedPrivate);
if (sandbox) Kafe2.Web.Api.CatalogV1.Map(app);
if(authorized is not null) RestaurantPrivateV1.MapAuthorizedCustomer(app);
if(ui13Browser)
{
    Kafe2.Web.Ui13OrganizationPortal.Map(app);
    Kafe2.Web.Ui13CustomerPortal.Map(app);
}
else if (normalPortals)
{
    Kafe2.Web.Ui13OrganizationPortal.Map(app, acceptance: false);
    Kafe2.Web.Ui13CustomerPortal.Map(app, acceptance: false);
    Kafe2.Web.CafeOwnerInvitations.Map(app);
}
app.Run();
