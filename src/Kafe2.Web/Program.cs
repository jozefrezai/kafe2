using System.Net;
using System.Text.RegularExpressions;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var name = Environment.GetEnvironmentVariable("KAFE2_WEB_SANDBOX");
var sandbox = !string.IsNullOrEmpty(name);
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
}
var app = builder.Build();
var googleMarket = Kafe2.Web.GoogleMapMarketGate.FromEnvironment(sandbox, Environment.GetEnvironmentVariable);
app.Use(async (http, next) =>
{
    if (sandbox && (http.Request.Host.Value != $"127.0.0.1:{port}" || !Equals(http.Connection.RemoteIpAddress, IPAddress.Loopback)))
    { http.Response.StatusCode = 403; return; }
    http.Response.Headers["X-Content-Type-Options"] = "nosniff";
    var mapEligible = googleMarket?.CanUse(http) == true;
    if (http.Request.Path is { Value: "/" or "/index.html" }) http.Response.Headers.CacheControl = "private, no-store";
    http.Response.Headers["Referrer-Policy"] = mapEligible ? "strict-origin-when-cross-origin" : "no-referrer";
    const string basePolicy = "default-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'; ";
    var mapHome = http.Request.Path is { Value: "/" or "/index.html" or "/vendor/maplibre-5.24.0/maplibre-gl-csp-worker.js" };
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
app.MapGet("/api/discovery/branch/{branchId:guid}", async (Guid branchId, Guid offerId, int? party,
    HttpContext http, CancellationToken ct) =>
{
    http.Response.Headers.CacheControl = "no-store";
    if (party is < 1 or > 12) return Results.BadRequest(new { message = "تعداد نفرات معتبر نیست." });
    var context = http.RequestServices.GetService<KafeDbContext>();
    if (context is null) return Results.NotFound();
    var branch = await new PublicBranchReader(context).FindAsync(branchId, ct);
    if (branch is null) return Results.NotFound();
    var clock = SandboxElapsedClock.Instance;
    var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(),
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran")).DateTime);
    var grid = await new AvailabilityGridReader(context, clock).ReadAsync(branchId, offerId, day, party ?? 2, ct);
    var menu = await new VersionedMenuPrices(context, clock).PublicMenuAsync(branchId, ct);
    var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
    return Results.Ok(new { preview = true, branch.Name, branch.Address, date = day,
        slots = grid?.Slots.Take(16).Select(s => new { s.StartsUtc, time = TimeZoneInfo.ConvertTime(s.StartsUtc, zone).ToString("HH:mm"),
            tables = s.Tables.Count, minimumRial = s.Tables.Min(t => t.MinimumRial) }),
        menu = menu.Take(40).Select(i => new { i.VariantId, i.Name, i.Size, i.Ingredients, i.PriceRial, i.InStock, i.PreparationMinutes }) });
});
if (sandbox) DiscoverySandboxFlow.Map(app);
if (sandbox) Kafe2.Web.Api.CatalogV1.Map(app);
app.Run();

