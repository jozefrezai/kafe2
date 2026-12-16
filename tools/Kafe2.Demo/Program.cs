using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Kafe2.Application.Finance;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

const string Origin = "http://127.0.0.1:5187";
var name = Environment.GetEnvironmentVariable("KAFE2_DEMO_DATABASE");
if (!OperatingSystem.IsWindows() || name is null || !Regex.IsMatch(name, @"\AKafe2_Demo_[a-f0-9]{12}\z", RegexOptions.CultureInvariant))
    throw new InvalidOperationException("Run the local demo launcher with a fresh, isolated LocalDB name.");
var conn = new SqlConnectionStringBuilder { DataSource = @"(localdb)\MSSQLLocalDB", InitialCatalog = name,
    IntegratedSecurity = true, TrustServerCertificate = true, ConnectTimeout = 12 };
var storage = new LocalFactory(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn.ConnectionString).Options);
var clock = new DemoClock(new DateTimeOffset(2026, 12, 14, 10, 30, 0, TimeSpan.Zero));
var zones = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
var pinHasher = new VisitCredentialHasher(RandomNumberGenerator.GetBytes(32));
var deadlines = new VisitDeadlines();
var (city, customer, owners) = await SeedAsync();
if (args.Contains("--seed-only", StringComparer.Ordinal))
{
    Console.WriteLine("Isolated catalog created; no web listener was started.");
    return;
}
var slotTimes = new[] { new DateTimeOffset(2026, 12, 14, 13, 30, 0, TimeSpan.Zero),
    new DateTimeOffset(2026, 12, 14, 14, 30, 0, TimeSpan.Zero) };
const long nominal = 3_000_000;
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 5187));
var app = builder.Build();
app.Use(async (http, next) =>
{
    if (http.Request.Host.Value != "127.0.0.1:5187" || !Equals(http.Connection.RemoteIpAddress, IPAddress.Loopback))
    { http.Response.StatusCode = 403; return; }
    if (HttpMethods.IsPost(http.Request.Method) && http.Request.Headers.Origin != Origin)
    { http.Response.StatusCode = 403; return; }
    http.Response.Headers["Cache-Control"] = "no-store";
    http.Response.Headers["X-Content-Type-Options"] = "nosniff";
    http.Response.Headers["Content-Security-Policy"] = "default-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/demo/catalog", async (string? q, bool? near, CancellationToken ct) =>
{
    if (q?.Length > 120) return Results.BadRequest();
    await using var db = storage.CreateDbContext();
    var offers = await new PublicOfferSearch(db, clock).BrowseAsync(new OfferSearch(city, q,
        near == true ? OfferSort.Distance : OfferSort.Discount, 28.9234m, 50.8357m), ct);
    return Results.Ok(new { offers, nominal, slots = slotTimes.Select((s, i) => new
    { id = i, label = TimeZoneInfo.ConvertTime(s, zones).ToString("HH:mm"), available = s > clock.GetUtcNow() }) });
});

app.MapPost("/demo/checkout", async (DemoStart input, CancellationToken ct) =>
{
    if (!owners.ContainsKey(input.BranchId) || input.OfferId == Guid.Empty || input.StartKey == Guid.Empty ||
        input.Slot is <0 or >1 || input.Guests is <1 or >2) return Results.BadRequest();
    await using var db = storage.CreateDbContext();
    var planned = await new CheckoutStarter(db, clock).StartAsync(customer,
        new(input.StartKey, input.BranchId, input.OfferId, null, slotTimes[input.Slot], input.Guests,
            PurchaseKind.PrepaidCredit, nominal, null, 0), ct);
    if (planned.Outcome is not (CheckoutStartOutcome.Started or CheckoutStartOutcome.Replayed) || planned.PaymentId is null)
        return Results.Conflict(new { status = planned.Outcome.ToString() });
    var bank = new CheckoutSandboxFlow(storage, clock);
    var attempt = await bank.BeginAsync(customer, planned.PaymentId.Value, ct);
    return attempt.AttemptId is null ? Results.Conflict(new { status = attempt.Outcome.ToString() }) :
        Results.Ok(new { planned.BookingId, attempt.AttemptId, planned.TotalRial,
            label = TimeZoneInfo.ConvertTime(slotTimes[input.Slot], zones).ToString("HH:mm") });
});

app.MapPost("/demo/pay", async (DemoPay input, CancellationToken ct) =>
{
    await using var db = storage.CreateDbContext();
    var related = await (from a in db.Set<GatewayAttempt>() join p in db.Set<PurchasePayment>() on a.PaymentId equals p.Id
        join o in db.Set<Purchase>() on p.PurchaseId equals o.Id where a.Id == input.AttemptId &&
        o.BookingId == input.BookingId && p.RequestedById == customer select o.Id).AnyAsync(ct);
    if (!related) return Results.BadRequest();
    var status = await new CheckoutSandboxFlow(storage, clock)
        .RespondAsync(customer, input.AttemptId, BankReplyKind.Received, ct);
    if (status.Outcome != SandboxCheckoutOutcome.Reconciled ||
        status.Reconciliation is not (CheckoutReconciliationOutcome.Confirmed or CheckoutReconciliationOutcome.Replayed))
        return Results.Conflict(new { status = status.Outcome.ToString() });
    var issued = await new VisitCredentialIssueWriter(db, clock, pinHasher).IssueAsync(customer, input.BookingId, deadlines, false, ct);
    return Results.Ok(new { confirmed = true, issued.Pin, issued.Qr, status = issued.Outcome.ToString() });
});

app.MapPost("/demo/arrive", async (DemoArrive input, CancellationToken ct) =>
{
    await using var db = storage.CreateDbContext();
    var b = await db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == input.BookingId && b.CustomerId == customer, ct);
    if (b is null || !owners.TryGetValue(b.BranchId, out var owner)) return Results.BadRequest();
    clock.AdvanceTo(b.StartsUtc.AddMinutes(2)); // Only this fixture clock moves. Windows time is untouched.
    var outcome = await new VisitEntryWriter(db, clock, pinHasher).RecordAsync(owner, b.BranchId, b.Id,
        EntryCredentialKind.ShortCode, input.Pin ?? "", deadlines, ct);
    return Results.Ok(new { status = outcome.ToString() });
});
app.Run();

async Task<(Guid, Guid, Dictionary<Guid, Guid>)> SeedAsync()
{
    await using var db = storage.CreateDbContext();
    if (await db.Database.CanConnectAsync())
        throw new InvalidOperationException("The selected demo database already exists. The launcher must pick a fresh name.");
    await db.Database.MigrateAsync();
    var city = new City { Id = Guid.NewGuid(), Name = "بوشهر نمونه", TimeZoneId = "Asia/Tehran" };
    var customer = new KafeUser { Id = Guid.NewGuid(), UserName = "demo-customer", NormalizedUserName = "DEMO-CUSTOMER" };
    db.AddRange(city, customer, new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.GatewayClearing },
        new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.OrderPrepayment },
        new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.PlatformRevenue },
        new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = customer.Id });
    var owners = new Dictionary<Guid, Guid>();
    var fixtures = new[] { ("کافه موج", "کنار ساحل · بوشهر نمونه", 2000, 28.958m, 50.83m),
        ("کافه ماهور", "بافت قدیم · بوشهر نمونه", 1500, 28.9854m, 50.8390m) };
    foreach (var (title, address, discount, lat, lon) in fixtures)
    {
        var owner = new KafeUser { Id = Guid.NewGuid(), PhoneNumber = title == "کافه موج" ? "+989000000002" : "+989000000003", PhoneNumberConfirmed = true };
        var biz = new Business { Id = Guid.NewGuid(), PublicName = title, OwnerId = owner.Id, Type = VenueType.Cafe };
        var b = new Branch { Id = Guid.NewGuid(), BusinessId = biz.Id, CityId = city.Id, Name = title, Address = address,
            Latitude = lat, Longitude = lon, BusinessReview = ReviewState.Accepted, MapReview = ReviewState.Accepted, OwnerAcceptance = ReviewState.Accepted };
        owners.Add(b.Id, owner.Id);
        db.Add(new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.BranchPayable, BranchId = b.Id });
        var category = new MenuCategory { Id = Guid.NewGuid(), BranchId = b.Id, Name = "نوشیدنی‌های نمونه" };
        var menuItem = new MenuItem { Id = Guid.NewGuid(), BranchId = b.Id, CategoryId = category.Id, Kind = MenuItemKind.Product,
            Name = "قهوهٔ دمی", Ingredients = "قهوه و آب", PreparationMinutes = 10, IsActive = true };
        var variant = new MenuVariant { Id = Guid.NewGuid(), BranchId = b.Id, ItemId = menuItem.Id, SizeName = "معمولی", StockOnHand = 10 };
        db.AddRange(category, menuItem, variant, new MenuVariantPrice { Id = Guid.NewGuid(), VariantId = variant.Id,
            PriceRial = 750_000, EffectiveFromUtc = clock.GetUtcNow().AddDays(-1) });
        var cs = new CommissionSchedule { Id = Guid.NewGuid(), BranchId = b.Id, Revision = 1, EffectiveFromUtc = clock.GetUtcNow().AddDays(-1) };
        db.AddRange(owner, biz, b, cs, new CommissionTier { Id = Guid.NewGuid(), ScheduleId = cs.Id, MinimumRialInclusive = 0, RateBasisPoints = 800 },
            new SeatResource { Id = Guid.NewGuid(), BranchId = b.Id, Label = "میز دو نفره", Seats = 2,
                OnlineSeats = 2, DefaultVisitMinutes = 55, CleanupMinutes = 5 },
            new OperatingHours { Id = Guid.NewGuid(), BranchId = b.Id, Weekday = DayOfWeek.Monday,
                OpensAt = new(8, 0), ClosesAt = new(23, 0) },
            new BranchOffer { Id = Guid.NewGuid(), BranchId = b.Id, DraftedById = owner.Id, DiscountBasisPoints = discount,
                FirstLocalDate = new(2026, 12, 14), LastLocalDate = new(2026, 12, 14), StartsAtLocal = new(8, 0),
                EndsAtLocal = new(22, 0), QuotaPerWindow = 6, OwnerApproval = ReviewState.Accepted, ManagerApproval = ReviewState.Accepted });
    }
    await db.SaveChangesAsync();
    return (city.Id, customer.Id, owners);
}

sealed record DemoStart(Guid StartKey, Guid BranchId, Guid OfferId, int Slot, int Guests);
sealed record DemoPay(Guid BookingId, Guid AttemptId);
sealed record DemoArrive(Guid BookingId, string? Pin);
sealed class LocalFactory(DbContextOptions<KafeDbContext> configuration) : IDbContextFactory<KafeDbContext>
{
    public KafeDbContext CreateDbContext() => new(configuration);
}
sealed class DemoClock(DateTimeOffset start) : TimeProvider
{
    private long ticks = start.UtcTicks;
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
    public void AdvanceTo(DateTimeOffset candidate)
    {
        long current;
        do { current = Interlocked.Read(ref ticks); if (candidate.UtcTicks <= current) return; }
        while (Interlocked.CompareExchange(ref ticks, candidate.UtcTicks, current) != current);
    }
}
