using System.Buffers.Binary;
using System.IO.Compression;
using System.Xml.Linq;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariables().Keys.Cast<string>()
    .Any(k => k.StartsWith("KAFE2_", StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("Run inside a fresh Windows process without KAFE2_* overrides.");
const string area = "/ui13/organization/manager";
const string path = area + "/reports";
const string day = "?from=2026-12-19&through=2026-12-19";
var name = "Kafe2_Demo_" + Guid.NewGuid().ToString("N")[..12];
var connection = $@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;TrustServerCertificate=true";
var options = new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options;
await using var db = new KafeDbContext(options);
Need(!await db.Database.CanConnectAsync(), "Only a fresh synthetic database may be used");
try
{
    await db.Database.MigrateAsync();
    var provider = new EphemeralDataProtectionProvider();
    var hashes = new PasswordHasher<KafeUser>();
    var cityA = new City { Id = Guid.NewGuid(), Name = "Report city A" };
    var cityB = new City { Id = Guid.NewGuid(), Name = "Report city B" };
    var owner = new KafeUser { Id = Guid.NewGuid() };
    var customer = new KafeUser { Id = Guid.NewGuid() };
    var business = new Business { Id = Guid.NewGuid(), OwnerId = owner.Id, Type = VenueType.Cafe };
    var branchA = new Branch { Id = Guid.NewGuid(), CityId = cityA.Id, BusinessId = business.Id, Name = "Report branch A" };
    var branchB = new Branch { Id = Guid.NewGuid(), CityId = cityB.Id, BusinessId = business.Id, Name = "Report branch B" };
    var branchBSecond = new Branch { Id = Guid.NewGuid(), CityId = cityB.Id, BusinessId = business.Id, Name = "Report branch B second" };
    var cityASibling = new Branch { Id = Guid.NewGuid(), CityId = cityA.Id, BusinessId = business.Id, Name = "Report branch A sibling" };
    var a = Fresh(); var b = Fresh(); var limited = Fresh(); var marketer = Fresh();
    db.AddRange(cityA, cityB, owner, customer, business, branchA, branchB, branchBSecond, cityASibling);
    foreach (var actor in new[] { a, b, limited, marketer })
    {
        var user = new KafeUser { Id = actor.Id, UserName = actor.Login, NormalizedUserName = actor.Login,
            TwoFactorEnabled = true, SecurityStamp = Guid.NewGuid().ToString("N") };
        user.PasswordHash = hashes.HashPassword(user, actor.Password);
        db.Add(user);
    }
    await db.SaveChangesAsync();
    foreach (var permission in new[] { "Branch.Admission", "Branch.RegisterMarketer", "Reports.Branch", "Reports.Finance", "Offers.Draft", "Offers.Review", "Commission.Configure", "Branch.MapApprove" })
        if (!await db.Set<Permission>().AnyAsync(p => p.Key == permission)) db.Add(new Permission { Key = permission });
    Grant(a, cityA.Id, null, "Branch.Admission");
    Grant(a, null, branchA.Id, "Reports.Branch");
    Grant(b, cityB.Id, null, "Branch.Admission", "Reports.Branch");
    var regionalFinance = Grant(b, cityB.Id, null, "Reports.Finance");
    Grant(b, null, branchA.Id, "Reports.Finance");
    Grant(limited, cityA.Id, null, "Branch.Admission");
    Grant(marketer, cityA.Id, null, "Branch.RegisterMarketer", "Reports.Branch");
    var seatA = AddSeat(branchA); var seatB = AddSeat(branchB);
    var midnight = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.FromMinutes(210)).ToUniversalTime();
    const string growthPermission = "Reports.CustomerGrowth";
    if (!await db.Set<Permission>().AnyAsync(p => p.Key == growthPermission)) db.Add(new Permission { Key = growthPermission });
    var growthGrant = Grant(limited, null, null, growthPermission);
    Grant(a, cityA.Id, null, growthPermission);
    Grant(a, null, branchA.Id, growthPermission);
    Grant(marketer, null, null, growthPermission);
    var pastCustomer = Guid.NewGuid();
    var firstCustomer = Guid.NewGuid();
    var secondCustomer = Guid.NewGuid();
    var nextCustomer = Guid.NewGuid();
    RecordRegistration(pastCustomer, midnight.AddTicks(-1));
    RecordRegistration(pastCustomer, midnight.AddHours(1));
    RecordRegistration(firstCustomer, midnight);
    RecordRegistration(firstCustomer, midnight.AddHours(1));
    RecordRegistration(secondCustomer, midnight.AddHours(23).ToOffset(TimeSpan.FromMinutes(210)));
    RecordRegistration(secondCustomer, midnight.AddDays(1));
    RecordRegistration(nextCustomer, midnight.AddDays(1));
    RecordRegistration(Guid.NewGuid(), midnight, action: "CustomerSignIn");
    RecordRegistration(Guid.NewGuid(), midnight, kind: "CustomerAccount ");
    RecordRegistration(Guid.NewGuid(), midnight, action: "CustomerAccountCreated ");
    RecordRegistration(Guid.NewGuid(), midnight, kind: "customerAccount");
    RecordRegistration(Guid.NewGuid(), midnight, withBranch: true);
    RecordRegistration(Guid.NewGuid(), midnight, withActor: true);
    RecordRegistration(Guid.NewGuid(), midnight, reason: "fixture-private");
    RecordRegistration(Guid.Empty, midnight);
    AddBooking(branchA, seatA, midnight.AddMinutes(-1), BookingState.Confirmed);
    AddBooking(branchA, seatA, midnight, BookingState.Arrived);
    AddBooking(branchA, seatA, midnight.AddHours(1), BookingState.Cancelled);
    AddBooking(branchA, seatA, midnight.AddHours(23), BookingState.NoShow);
    AddBooking(branchA, seatA, midnight.AddDays(1), BookingState.Confirmed);
    AddBooking(branchB, seatB, midnight.AddHours(3), BookingState.Confirmed);
    var seatBSecond = AddSeat(branchBSecond);
    AddBooking(branchBSecond, seatBSecond, midnight.AddHours(2), BookingState.Arrived);
    AddBooking(branchBSecond, seatBSecond, midnight.AddHours(4), BookingState.Cancelled);
    AddBooking(branchBSecond, seatBSecond, midnight.AddDays(1), BookingState.NoShow);
    AddBooking(branchBSecond, seatBSecond, midnight.AddDays(3), BookingState.Held);
    AddBooking(branchBSecond, seatBSecond, midnight.AddDays(3).AddHours(1), BookingState.Expired);
    AddBooking(branchBSecond, seatBSecond, midnight.AddDays(3).AddHours(2), BookingState.Transferred);
    await db.SaveChangesAsync();
    foreach (var actor in new[] { a, b, limited, marketer })
    {
        var protectedSecret = OrganizationSessions.ProtectProvisionedSecret(provider, actor.Id, actor.Key);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
            VALUES ({actor.Id},{protectedSecret},-1,0)
            """);
    }

    var revenue = await db.Set<LedgerAccount>().SingleOrDefaultAsync(a => a.Kind == LedgerAccountKind.PlatformRevenue && a.BranchId == null && a.CustomerId == null);
    if (revenue is null) db.Add(revenue = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.PlatformRevenue });
    var wallet = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = customer.Id };
    var prepaid = await db.Set<LedgerAccount>().SingleOrDefaultAsync(a => a.Kind == LedgerAccountKind.OrderPrepayment && a.BranchId == null && a.CustomerId == null);
    if (prepaid is null) db.Add(prepaid = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.OrderPrepayment });
    db.Add(wallet);
    var purchaseB = AddFinancialOrder(branchB);
    var purchaseB2 = AddFinancialOrder(branchBSecond);
    var outside = AddFinancialOrder(branchA);
    purchaseB.PurchasedUtc = midnight;
    purchaseB2.PurchasedUtc = midnight.AddHours(1);
    outside.PurchasedUtc = midnight;
    // Bookings may start on a different day than the purchase, and some purchases have no payment attempt.
    var selectedOrders = db.Bookings.Local.Where(x => x.BranchId == branchBSecond.Id && x.Id != purchaseB2.BookingId).ToArray();
    var laterRecorded = selectedOrders.Select(booking => AddRecordedOrder(booking, midnight.AddHours(23))).ToArray();
    // Latest revision, not the timestamp, and issue date is not the reporting date.
    AddInvoice(purchaseB, 1, InvoiceState.Superseded, midnight.AddHours(12));
    AddInvoice(purchaseB, 2, InvoiceState.Accepted, midnight.AddDays(2));
    AddInvoice(purchaseB2, 1, InvoiceState.Issued, midnight.AddDays(1));
    AddInvoice(laterRecorded[0], 1, InvoiceState.Disputed, midnight.AddHours(23));
    AddInvoice(laterRecorded[1], 1, InvoiceState.Superseded, midnight.AddHours(23));
    AddInvoice(outside, 1, InvoiceState.Issued, midnight);
    var early = new DateTimeOffset(2031, 1, 1, 10, 0, 0, TimeSpan.Zero);
    AddBooking(branchBSecond, seatBSecond, early, BookingState.Arrived);
    AddBooking(branchBSecond, seatBSecond, early.AddHours(2), BookingState.Expired);
    var beforeRangeOrder = AddRecordedOrder(db.Bookings.Local.Single(x => x.BranchId == branchBSecond.Id && x.StartsUtc == early), midnight.AddTicks(-1));
    var afterRangeOrder = AddRecordedOrder(db.Bookings.Local.Single(x => x.BranchId == branchBSecond.Id && x.StartsUtc == early.AddHours(2)), midnight.AddDays(1));
    AddInvoice(beforeRangeOrder, 1, InvoiceState.Issued, midnight);
    AddInvoice(afterRangeOrder, 1, InvoiceState.Disputed, midnight.AddDays(1));
    Audit(branchB, "ApproveBusiness", midnight);
    Audit(branchBSecond, "RejectBusiness", midnight.AddHours(1), id: Guid.Parse("00000000-0000-0000-0000-000000000001"));
    Audit(branchBSecond, "RequestCorrections", midnight.AddHours(1), id: Guid.Parse("00000000-0000-0000-0000-000000000002"));
    Audit(branchBSecond, "SuspendBranch", midnight.AddHours(2));
    Audit(branchBSecond, "ResumeBranch", midnight.AddHours(3).ToOffset(TimeSpan.FromMinutes(210)));
    Audit(branchA, "ApproveBusiness", midnight.AddHours(2));
    Audit(cityASibling, "ApproveBusiness", midnight.AddHours(5));
    Audit(branchB, "RejectBusiness", midnight.AddTicks(-1));
    Audit(branchB, "SuspendBranch", midnight.AddDays(1));
    Audit(branchB, "ApproveBusiness", midnight.AddHours(6), kind: "Invoice");
    Audit(branchB, "ApproveBusiness", midnight.AddHours(6), kind: "Branch ");
    Audit(branchB, "ApproveBusiness ", midnight.AddHours(6));
    Audit(branchB, "approveBusiness", midnight.AddHours(6));
    Audit(branchB, "InvoiceIssued", midnight.AddHours(6));
    Audit(branchB, "WeeklyHoursChanged", midnight.AddHours(6));
    Audit(branchB, "ApproveBusiness", midnight.AddHours(6), target: branchA.Id);
    Audit(null, "ApproveBusiness", midnight.AddHours(6), target: branchB.Id);
    for (var i = 1; i <= 21; i++) Audit(branchB, "ApproveBusiness", midnight.AddDays(2).AddMinutes(i));
    business.RecruitedById = marketer.Id;
    var currentMarketer = Fresh();
    db.Add(new KafeUser { Id = currentMarketer.Id, UserName = "fixture-private-marketer-login", Email = "hidden@sample.invalid", PhoneNumber = "123456789" });
    Grant(marketer, cityB.Id, null, "Branch.RegisterMarketer");
    Grant(marketer, null, branchB.Id, "Offers.Draft", "Commission.Configure");
    Grant(marketer, null, branchB.Id, "Offers.Draft");
    var currentAssignment = Grant(currentMarketer, null, branchBSecond.Id, "Branch.RegisterMarketer", "Commission.Configure");
    Grant(currentMarketer, null, branchA.Id, "Offers.Draft"); // No marketer scope in City A.
    Grant(limited, null, branchB.Id, "Offers.Draft"); // Not a marketer.
    Grant(limited, cityB.Id, null, "Commission.Configure"); // Not an explicit branch assignment.
    Audit(branchB, "BranchRegistered", midnight.AddMinutes(1), actor: marketer.Id);
    Audit(branchB, "BranchRegistered", midnight.AddMinutes(2), actor: marketer.Id);
    Audit(branchB, "BranchRegistered", midnight.AddDays(1).AddHours(1), actor: marketer.Id);
    Audit(branchBSecond, "branchRegistered", midnight.AddHours(2), actor: marketer.Id);
    Audit(branchBSecond, "BranchRegistered", midnight.AddHours(3), kind: "Branch ", actor: marketer.Id);
    Audit(branchBSecond, "BranchRegistered", midnight.AddTicks(-1), actor: marketer.Id);
    Audit(branchBSecond, "BranchRegistered", midnight.AddHours(1), actor: currentMarketer.Id);
    Audit(branchBSecond, "BranchRegistered ", midnight.AddHours(2), actor: marketer.Id);
    Audit(branchBSecond, "BranchRegistered", midnight.AddHours(2), target: branchB.Id, actor: marketer.Id);
    Audit(cityASibling, "BranchRegistered", midnight.AddHours(3), actor: marketer.Id);
    Post(purchaseB, midnight.AddMinutes(-1), prepaid.Id, revenue.Id, 35_000);
    Post(purchaseB, midnight, prepaid.Id, revenue.Id, 80_000);
    Post(purchaseB, midnight.AddHours(1), revenue.Id, wallet.Id, 20_000);
    Post(purchaseB, midnight.AddHours(2), prepaid.Id, wallet.Id, 30_000);
    Post(purchaseB2, midnight.AddHours(3), prepaid.Id, revenue.Id, 40_000);
    Post(purchaseB2, midnight.AddDays(1), prepaid.Id, revenue.Id, 90_000);
    Post(outside, midnight.AddHours(5), prepaid.Id, revenue.Id, 999_000);
    // A later reversal on its own Tehran day leaves the December totals unchanged.
    Post(purchaseB, midnight.AddDays(14), revenue.Id, wallet.Id, 15, "fixture:manager-finance:net-reversal:");
    foreach (var state in Enum.GetValues<SettlementState>())
        SeedSettlement(purchaseB, state, midnight);
    SeedSettlement(purchaseB, SettlementState.Paid, midnight.AddMinutes(-1));
    SeedSettlement(purchaseB2, SettlementState.Paid, midnight.AddHours(12));
    SeedSettlement(purchaseB2, SettlementState.Failed, midnight.AddDays(1));
    SeedSettlement(outside, SettlementState.Paid, midnight);
    var gatewayPayment = AddFixturePayment(purchaseB, PaymentState.Received, false);
    foreach (var state in Enum.GetValues<PaymentState>())
        SeedGatewayAttempt(gatewayPayment, state, midnight);
    SeedGatewayAttempt(gatewayPayment, PaymentState.Received, midnight.AddTicks(-1));
    SeedGatewayAttempt(gatewayPayment, PaymentState.Received, midnight.AddDays(1));
    SeedGatewayAttempt(AddFixturePayment(purchaseB2, PaymentState.Uncertain, true), PaymentState.Received, midnight.AddHours(23));
    SeedGatewayAttempt(AddFixturePayment(outside, PaymentState.Received, false), PaymentState.Received, midnight);
    _ = AddFixturePayment(purchaseB2, PaymentState.Received, false, walletOnly: true);
    Post(purchaseB, midnight.AddMinutes(-1), wallet.Id, prepaid.Id, 999, "checkout:initial:");
    Post(purchaseB, midnight, wallet.Id, prepaid.Id, 2_500_001, "checkout:initial:");
    Post(purchaseB, midnight.AddMinutes(59), wallet.Id, prepaid.Id, 304, "checkout:increase:");
    Post(purchaseB2, midnight.AddHours(13), wallet.Id, prepaid.Id, 1510, "checkout:initial:");
    Post(outside, midnight, wallet.Id, prepaid.Id, 7654, "checkout:initial:");
    Post(purchaseB, midnight.AddDays(1), wallet.Id, prepaid.Id, 8765, "checkout:increase:");
    Post(purchaseB, midnight, prepaid.Id, wallet.Id, 777, "checkout:initial:");
    Post(purchaseB, midnight, wallet.Id, prepaid.Id, 778, "checkout:increase-late:");
    await db.SaveChangesAsync();

    void RecordRegistration(Guid target, DateTimeOffset when, string kind = CustomerSessions.RegistrationAuditKind,
        string action = CustomerSessions.RegistrationAuditAction, bool withBranch = false, bool withActor = false, string? reason = null) =>
        db.Add(new AuditRecord { Id = Guid.NewGuid(), CorrelationId = Guid.NewGuid(), BranchId = withBranch ? branchB.Id : null,
            ActorId = withActor ? owner.Id : null, TargetId = target, TargetKind = kind, Action = action, RecordedUtc = when, ReasonCode = reason });

    void Audit(Branch? branch, string action, DateTimeOffset recorded, string kind = "Branch", Guid? id = null, Guid? target = null, Guid? actor = null) =>
        db.Add(new AuditRecord { Id = id ?? Guid.NewGuid(), BranchId = branch?.Id, ActorId = actor ?? owner.Id,
            TargetKind = kind, TargetId = target ?? branch?.Id ?? Guid.NewGuid(), CorrelationId = Guid.NewGuid(),
            RecordedUtc = recorded, Action = action, ReasonCode = "fixture-private-reason" });

    Purchase AddRecordedOrder(Booking booking, DateTimeOffset purchased)
    {
        var order = new Purchase { Id = Guid.NewGuid(), BookingId = booking.Id, PayerId = customer.Id,
            BranchId = booking.BranchId, OfferId = purchaseB2.OfferId, CommissionScheduleId = purchaseB2.CommissionScheduleId,
            Kind = PurchaseKind.PrepaidCredit, NominalRial = 1000, PayableRial = 900,
            DiscountBasisPoints = 1000, PurchasedUtc = purchased };
        db.Add(order);
        return order;
    }

    void AddInvoice(Purchase purchase, int revision, InvoiceState state, DateTimeOffset issued) =>
        db.Add(new PurchaseInvoice { Id = Guid.NewGuid(), PurchaseId = purchase.Id, IssuedById = owner.Id,
            NominalRial = 777000, Revision = revision, State = state, IssuedUtc = issued,
            AutoAcceptAtUtc = issued.AddHours(1), FinalizedAtUtc = state == InvoiceState.Accepted ? issued : null });

    PurchasePayment AddFixturePayment(Purchase purchase, PaymentState state, bool increase, bool walletOnly = false)
    {
        var payment = new PurchasePayment { Id = Guid.NewGuid(), PurchaseId = purchase.Id, RequestedById = customer.Id,
            RequestKey = Guid.NewGuid(), IsOnsiteIncrease = increase, NominalRial = 1000, TotalRial = 1000,
            WalletRial = walletOnly ? 1000 : 0, GatewayRial = walletOnly ? 0 : 1000, State = state };
        db.Add(payment);
        return payment;
    }

    void SeedGatewayAttempt(PurchasePayment payment, PaymentState state, DateTimeOffset started)
    {
        db.Add(new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = payment.Id, StartedUtc = started,
            FundsReceivedUtc = state == PaymentState.Received ? started.AddHours(24) : null,
            State = state, ProviderCode = "fixture-private-gateway",
            RequestReference = "fixture-private-request-" + Guid.NewGuid().ToString("N"),
            ProviderReference = "fixture-private-provider-" + Guid.NewGuid().ToString("N") });
    }

    void SeedSettlement(Purchase purchase, SettlementState state, DateTimeOffset eligible)
    {
        var document = new LedgerDocument { Id = Guid.NewGuid(), PurchaseId = purchase.Id,
            EventKey = "fixture:settlement:" + Guid.NewGuid().ToString("N"), CreatedUtc = eligible.AddHours(-2) };
        db.AddRange(document, new SettlementRequest { Id = Guid.NewGuid(), PurchaseId = purchase.Id,
            ObligationDocumentId = document.Id, EligibleUtc = eligible, AmountRial = 1000,
            State = state, ConfirmedUtc = state == SettlementState.Paid ? eligible.AddHours(1) : null,
            IdempotencyKey = Guid.NewGuid().ToString("N"), BankReference = "fixture-private-reference" });
    }

    Purchase AddFinancialOrder(Branch branch)
    {
        var booking = db.Bookings.Local.First(x => x.BranchId == branch.Id);
        var date = new DateOnly(2026, 12, 19);
        var offer = new BranchOffer { Id = Guid.NewGuid(), BranchId = branch.Id, DraftedById = owner.Id,
            DiscountBasisPoints = 1000, FirstLocalDate = date, LastLocalDate = date, StartsAtLocal = new(8,0),
            EndsAtLocal = new(23,0), QuotaPerWindow = 1 };
        var schedule = new CommissionSchedule { Id = Guid.NewGuid(), BranchId = branch.Id, Revision = 1, EffectiveFromUtc = midnight };
        var purchase = new Purchase { Id = Guid.NewGuid(), BookingId = booking.Id, PayerId = customer.Id,
            BranchId = branch.Id, OfferId = offer.Id, CommissionScheduleId = schedule.Id, Kind = PurchaseKind.PrepaidCredit,
            NominalRial = 2_000_000, PayableRial = 1_800_000, DiscountBasisPoints = 1000, PurchasedUtc = midnight.AddDays(-2) };
        db.AddRange(offer, schedule, purchase);
        return purchase;
    }

    void Post(Purchase purchase, DateTimeOffset when, Guid debit, Guid credit, long rial, string prefix = "fixture:manager-finance:")
    {
        var doc = new LedgerDocument { Id = Guid.NewGuid(), PurchaseId = purchase.Id,
            EventKey = prefix + Guid.NewGuid().ToString("N"), CreatedUtc = when };
        db.AddRange(doc,
            new LedgerEntry { DocumentId = doc.Id, LineNumber = 1, AccountId = debit, Side = EntrySide.Debit, AmountRial = rial },
            new LedgerEntry { DocumentId = doc.Id, LineNumber = 2, AccountId = credit, Side = EntrySide.Credit, AmountRial = rial });
    }

    await using var app = new ReportFactory(connection, provider);
    using var anon = Client(app);
    using var managerA = Client(app);
    using var managerB = Client(app);
    using var managerLimited = Client(app);
    using var marketing = Client(app);
    var page = await anon.GetStringAsync("/admin/login");
    Need(page.Contains("id=\"portal-form\"") && !page.Contains("id=\"portal-password\" disabled"), "Normal manager entry inactive");
    Need((await anon.GetAsync(path + day)).StatusCode == HttpStatusCode.Unauthorized, "Guest");
    Need((await anon.GetAsync("/api/discovery/ops/manager-workspace")).StatusCode == HttpStatusCode.NotFound, "Sandbox endpoint must not be mounted");
    await SignIn(managerA, area, a); await SignIn(managerB, area, b);
    await SignIn(managerLimited, area, limited);
    await SignIn(marketing, "/ui13/organization/marketer", marketer);

    // Chart administration must never be inherited from appearance or personal layout access.
    const string policyPermission = "Reports.ChartPolicy.Configure";
    const string appearancePermission = "Content.Publish";
    foreach (var key in new[] { policyPermission, appearancePermission })
        if (!await db.Set<Permission>().AnyAsync(x => x.Key == key)) db.Add(new Permission { Key = key });
    Grant(a, cityA.Id, null, policyPermission);
    Grant(b, null, branchB.Id, policyPermission);
    Grant(b, null, null, appearancePermission);
    Grant(marketer, null, null, policyPermission);
    await db.SaveChangesAsync();
    var policyAccess = path + "/chart-policy/access";
    Need((await anon.GetAsync(policyAccess)).StatusCode == HttpStatusCode.Unauthorized &&
        (await marketing.GetAsync(policyAccess)).StatusCode == HttpStatusCode.Unauthorized,
        "Chart policy access requires an authenticated manager portal session");
    Need((await managerA.GetAsync(policyAccess)).StatusCode == HttpStatusCode.Forbidden &&
        (await managerB.GetAsync(policyAccess)).StatusCode == HttpStatusCode.Forbidden &&
        (await managerLimited.GetAsync(policyAccess)).StatusCode == HttpStatusCode.Forbidden,
        "Regional or branch grants, appearance grants and no grants cannot configure chart policy");
    var actualPolicyGrant = Grant(limited, null, null, policyPermission);
    await db.SaveChangesAsync();
    using (var hasPolicyAccess = await managerLimited.GetAsync(policyAccess))
        Need(hasPolicyAccess.StatusCode == HttpStatusCode.NoContent && hasPolicyAccess.Headers.CacheControl is { NoStore: true, Private: true },
            "Separate platform scope is recognized live; no policy body is returned");
    // Configuring presentation never grants access to financial rows or their exports.
    foreach (var reportQuery in new[] { day, day + "&format=xlsx", day + "&format=print" })
    {
        using var privateReport = await managerLimited.GetAsync(path + "/finance" + reportQuery);
        Need(privateReport.StatusCode == HttpStatusCode.Forbidden &&
            privateReport.Content.Headers.ContentDisposition is null,
            "An active global chart-policy grant does not authorize financial data, XLSX or print");
    }
    Console.WriteLine("PASS 04-C chart configuration remains separate from finance rows, Excel and print");
    Need((await managerLimited.GetAsync(policyAccess + "?role=owner")).StatusCode == HttpStatusCode.BadRequest &&
        (await managerB.GetAsync(policyAccess + "?role=owner")).StatusCode == HttpStatusCode.Forbidden &&
        (await managerLimited.PutAsync(policyAccess, JsonContent.Create(new { role = "owner" }))).StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound,
        "Capability probe has no target role selector or writer");
    db.Remove(actualPolicyGrant);await db.SaveChangesAsync();
    Need((await managerLimited.GetAsync(policyAccess)).StatusCode == HttpStatusCode.Forbidden,
        "Revoking the global chart policy grant takes effect in the same session");
    Console.WriteLine("PASS 04-C separate chart policy access: manager, global grant, live revocation and no mutation");

    var layout = path + "/layout";
    async Task<(string Tag, (string Key, bool Hidden, bool Compact)[] Items)> GetLayout(HttpClient client)
    {
        using var r = await client.GetAsync(layout);
        Need(r.StatusCode == HttpStatusCode.OK, "Layout read: " + r.StatusCode);
        Need(r.Headers.CacheControl is { NoStore: true, Private: true }, "Layout data must not be cacheable");
        Need(r.Headers.ETag is { IsWeak: false }, "Layout revision required");
        var data = await r.Content.ReadFromJsonAsync<JsonElement>();
        Need(data.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(new[] { "items", "version" }) &&
             data.GetProperty("version").GetInt32() == 1, "Only schema and preferences may be disclosed");
        var items = data.GetProperty("items").EnumerateArray().Select(x =>
        {
            Need(x.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "compact", "hidden", "key" }),
                "Only preference fields may be disclosed");
            return (x.GetProperty("key").GetString()!, x.GetProperty("hidden").GetBoolean(), x.GetProperty("compact").GetBoolean());
        }).ToArray();
        return (r.Headers.ETag!.ToString(), items);
    }
    const string changedLayout = """{"version":1,"items":[{"key":"marketers","hidden":true,"compact":false},{"key":"activity","hidden":false,"compact":true}]}""";
    async Task<HttpStatusCode> WriteLayout(HttpClient client, HttpMethod method, string? revision, string? body = null, string? origin = null)
    {
        using var req = new HttpRequestMessage(method, layout);
        if (revision is not null) req.Headers.TryAddWithoutValidation("If-Match", revision);
        if (origin is not null) req.Headers.TryAddWithoutValidation("Origin", origin);
        if (body is not null)
        {
            req.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            req.Content.Headers.ContentLength = System.Text.Encoding.UTF8.GetByteCount(body);
        }
        using var r = await client.SendAsync(req);
        return r.StatusCode;
    }
    Need((await anon.GetAsync(layout)).StatusCode == HttpStatusCode.Unauthorized &&
        (await marketing.GetAsync(layout)).StatusCode == HttpStatusCode.Unauthorized &&
        (await managerA.GetAsync(layout + "?user=fixture-other")).StatusCode == HttpStatusCode.BadRequest,
        "Layout session type and no caller-selected identity");
    var initialA = await GetLayout(managerA);
    var initialB = await GetLayout(managerB);
    var growthOnly = await GetLayout(managerLimited);
    Need(initialA.Items.SequenceEqual(new[] { ("activity", false, false), ("marketers", false, false) }) &&
        initialB.Items.Select(x => x.Key).SequenceEqual(new[] { "activity", "marketers", "finance" }) &&
        growthOnly.Items.SequenceEqual(new[] { ("growth", false, false) }), "Defaults filtered to current scoped permissions");
    Need(await WriteLayout(managerA, HttpMethod.Put, null, changedLayout) == (HttpStatusCode)428 &&
        await WriteLayout(managerA, HttpMethod.Put, initialB.Tag, changedLayout) == HttpStatusCode.PreconditionFailed &&
        await WriteLayout(managerA, HttpMethod.Put, initialA.Tag, changedLayout.Replace("marketers", "unknown")) == HttpStatusCode.BadRequest &&
        await WriteLayout(managerA, HttpMethod.Put, initialA.Tag, changedLayout.Replace("marketers", "finance")) == HttpStatusCode.Forbidden &&
        await WriteLayout(managerA, HttpMethod.Put, initialA.Tag, changedLayout.Replace("marketers", "activity")) == HttpStatusCode.BadRequest &&
        await WriteLayout(managerA, HttpMethod.Put, initialA.Tag, changedLayout + new string(' ', 1024)) == HttpStatusCode.BadRequest &&
        await WriteLayout(managerA, HttpMethod.Put, initialA.Tag, changedLayout, "https://invalid.example") == HttpStatusCode.Forbidden,
        "Layout validates revision, account, permitted keys, body length and exact portal origin");
    var writes = await Task.WhenAll(WriteLayout(managerA, HttpMethod.Put, initialA.Tag, changedLayout),
        WriteLayout(managerA, HttpMethod.Put, initialA.Tag, changedLayout));
    Need(writes.Count(x => x == HttpStatusCode.NoContent) == 1 && writes.Count(x => x == HttpStatusCode.PreconditionFailed) == 1,
        "Concurrent insertion must accept exactly one writer");
    var placed = await GetLayout(managerA);
    Need(placed.Items.SequenceEqual(new[] { ("marketers", true, false), ("activity", false, true) }) &&
        (await GetLayout(managerB)).Items.SequenceEqual(initialB.Items),
        "Account preferences persist without changing the other account");
    db.Remove(regionalFinance);
    await db.SaveChangesAsync();
    Need((await GetLayout(managerB)).Items.Select(x => x.Key).SequenceEqual(new[] { "activity", "marketers" }) &&
        await WriteLayout(managerB, HttpMethod.Put, initialB.Tag, changedLayout) == HttpStatusCode.PreconditionFailed,
        "Live scope change removes unavailable widgets and invalidates the previous revision");
    db.Add(regionalFinance);
    await db.SaveChangesAsync();
    Need(await WriteLayout(managerA, HttpMethod.Delete, placed.Tag) == HttpStatusCode.NoContent &&
        (await GetLayout(managerA)).Items.SequenceEqual(initialA.Items) &&
        await WriteLayout(managerA, HttpMethod.Put, placed.Tag, changedLayout) == HttpStatusCode.PreconditionFailed,
        "Account reset invalidates earlier edits and restores defaults");
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.Ui13ManagerLayouts SET FormatVersion=2 WHERE UserId={a.Id}");
    Need((await managerA.GetAsync(layout)).StatusCode == HttpStatusCode.Conflict,
        "A future-format row must not be overwritten as current");
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.Ui13ManagerLayouts SET FormatVersion=1 WHERE UserId={a.Id}");
    await db.Database.ExecuteSqlRawAsync("EXEC sp_rename N'dbo.Ui13ManagerLayouts', N'Ui13ManagerLayoutsFixtureOnly'");
    try
    {
        Need((await managerA.GetAsync(layout)).StatusCode == HttpStatusCode.ServiceUnavailable &&
             (await managerA.GetAsync(path + day)).StatusCode == HttpStatusCode.OK,
            "If layout storage is absent the regular report must still work");
    }
    finally
    {
        await db.Database.ExecuteSqlRawAsync("EXEC sp_rename N'dbo.Ui13ManagerLayoutsFixtureOnly', N'Ui13ManagerLayouts'");
    }
    Console.WriteLine("PASS 04-C account layout: separate managers, current grant, input and origin, concurrent saves, reset, future format, missing table, and report fallback");

    Need((await anon.GetAsync(path+"/access")).StatusCode == HttpStatusCode.Unauthorized &&
        (await managerA.GetAsync(path+"/access")).StatusCode == HttpStatusCode.NoContent &&
        (await managerLimited.GetAsync(path+"/access")).StatusCode == HttpStatusCode.NoContent &&
        (await marketing.GetAsync(path+"/access")).StatusCode == HttpStatusCode.Unauthorized, "Manager report navigation authorization");
    Need((await marketing.GetAsync(path + day)).StatusCode == HttpStatusCode.Unauthorized, "Role gate must reject marketer who has a Reports.Branch grant");
    const string export = day + "&format=xlsx";
    Need((await anon.GetAsync(path + export)).StatusCode == HttpStatusCode.Unauthorized &&
        (await marketing.GetAsync(path + export)).StatusCode == HttpStatusCode.Unauthorized &&
        (await managerLimited.GetAsync(path + export)).StatusCode == HttpStatusCode.Forbidden &&
        (await managerA.GetAsync(path + export + "&branchId=" + branchB.Id)).StatusCode == HttpStatusCode.BadRequest &&
        (await managerA.GetAsync(path + export + "&format=xlsx")).StatusCode == HttpStatusCode.BadRequest &&
        (await managerA.GetAsync(path + day + "&format=pdf")).StatusCode == HttpStatusCode.BadRequest,
        "Workbook role, live scope, strict format and branch validation");
    using (var file = await managerA.GetAsync(path + export + "&branchId=" + branchA.Id))
    {
        Need(file.IsSuccessStatusCode && file.Headers.CacheControl is { NoStore: true, Private: true } &&
            file.Content.Headers.ContentType?.MediaType == "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" &&
            file.Content.Headers.ContentDisposition?.DispositionType == "attachment", "Workbook attachment and no-store");
        using var buffer = new MemoryStream(await file.Content.ReadAsByteArrayAsync());
        using var archive = new ZipArchive(buffer, ZipArchiveMode.Read);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = XDocument.Load(sheet);
        var workbookRows = xml.Descendants(ns + "row").ToArray();
        Need(xml.Descendants(ns + "sheetView").Single().Attribute("rightToLeft")?.Value == "1" &&
            !xml.Descendants(ns + "f").Any() && workbookRows.Length == 6, "RTL workbook, no formulas, exactly one branch");
        var cells = workbookRows[5].Elements(ns + "c").ToArray();
        var model = (await Read(managerA, day + "&branchId=" + branchA.Id)).GetProperty("branches")[0];
        var fields = new[] { "bookingRecords", "previousBookingRecords", "arrived", "cancelled", "noShow",
            "held", "confirmed", "expired", "transferred" };
        Need(cells[0].Attribute("t")?.Value == "inlineStr" && cells[0].Value == model.GetProperty("name").GetString() &&
            cells.Skip(1).Select(c => int.Parse(c.Element(ns + "v")!.Value, CultureInfo.InvariantCulture))
                .SequenceEqual(fields.Select(key => model.GetProperty(key).GetInt32())) &&
            !xml.ToString().Contains(branchB.Name, StringComparison.Ordinal), "Excel exactly matches scoped JSON totals");
    }
    const string print = day + "&format=print";
    Need((await anon.GetAsync(path + print)).StatusCode == HttpStatusCode.Unauthorized &&
        (await marketing.GetAsync(path + print)).StatusCode == HttpStatusCode.Unauthorized &&
        (await managerLimited.GetAsync(path + print)).StatusCode == HttpStatusCode.Forbidden &&
        (await managerA.GetAsync(path + print + "&branchId=" + branchB.Id)).StatusCode == HttpStatusCode.BadRequest &&
        (await managerA.GetAsync(path + print + "&format=print")).StatusCode == HttpStatusCode.BadRequest,
        "Print role, live scope, strict format and branch validation");
    using (var document = await managerA.GetAsync(path + print + "&branchId=" + branchA.Id))
    {
        var html = await document.Content.ReadAsStringAsync();
        Need(document.IsSuccessStatusCode && document.Headers.CacheControl is { NoStore: true, Private: true } &&
            document.Content.Headers.ContentType?.MediaType == "text/html" &&
            document.Headers.GetValues("Content-Security-Policy").Any(x => x.Contains("default-src 'none'", StringComparison.Ordinal)) &&
            html.Contains("<html lang=\"fa\" dir=\"rtl\"", StringComparison.Ordinal) &&
            html.Contains(branchA.Name, StringComparison.Ordinal) && !html.Contains(branchB.Name, StringComparison.Ordinal) &&
            !html.Contains("<script", StringComparison.OrdinalIgnoreCase), "Print HTML is scoped, private, static and RTL");
    }
    var encoded = Kafe2.Application.Growth.GrowthReportExport.BookingPrintHtml(new DateOnly(2026, 12, 19),
        new DateOnly(2026, 12, 19), null, null, false,
        [new Kafe2.Application.Growth.BookingExportLine("<img src=x onerror=alert(1)>", 0, null, 0, 0, 0, 0, 0, 0, 0)]);
    Need(encoded.Contains("&lt;img", StringComparison.Ordinal) && !encoded.Contains("<img", StringComparison.Ordinal),
        "Printable branch name must be literal text");
    Console.WriteLine("PASS 04-C export same scoped booking counts, strict filters, role and privacy");
    const string growth = path + "/customer-growth";
    Need((await anon.GetAsync(growth + day)).StatusCode == HttpStatusCode.Unauthorized &&
         (await marketing.GetAsync(growth + day)).StatusCode == HttpStatusCode.Unauthorized &&
         (await managerA.GetAsync(growth + day)).StatusCode == HttpStatusCode.Forbidden &&
         (await managerB.GetAsync(growth + day)).StatusCode == HttpStatusCode.Forbidden,
         "Growth rejects guest, wrong portal, only city/branch growth scope and other reporting scopes");
    Need((await managerLimited.GetAsync(path + "/access")).StatusCode == HttpStatusCode.NoContent,
        "Global growth-only manager can open reporting without inheriting branch reports");
    var growthPrint = growth + day + "&format=print";
    Need((await anon.GetAsync(growthPrint)).StatusCode == HttpStatusCode.Unauthorized &&
         (await marketing.GetAsync(growthPrint)).StatusCode == HttpStatusCode.Unauthorized &&
         (await managerA.GetAsync(growthPrint)).StatusCode == HttpStatusCode.Forbidden &&
         (await managerB.GetAsync(growthPrint)).StatusCode == HttpStatusCode.Forbidden &&
         (await managerLimited.GetAsync(growthPrint + "&branchId=" + branchA.Id)).StatusCode == HttpStatusCode.BadRequest &&
         (await managerLimited.GetAsync(growthPrint + "&format=xlsx")).StatusCode == HttpStatusCode.BadRequest,
         "Growth print denies guests, wrong portal, scoped grants, branch filters and duplicate formats");
    var growthFile = growth + day + "&format=xlsx";
    Need((await managerA.GetAsync(growthFile)).StatusCode == HttpStatusCode.Forbidden &&
         (await managerB.GetAsync(growthFile)).StatusCode == HttpStatusCode.Forbidden &&
         (await anon.GetAsync(growthFile)).StatusCode == HttpStatusCode.Unauthorized &&
         (await managerLimited.GetAsync(growthFile + "&branchId=" + branchA.Id)).StatusCode == HttpStatusCode.BadRequest &&
         (await managerLimited.GetAsync(growthFile + "&format=xlsx")).StatusCode == HttpStatusCode.BadRequest &&
         (await managerLimited.GetAsync(growth + day + "&format=csv")).StatusCode == HttpStatusCode.BadRequest,
         "Growth workbook rejects scoped managers, guests, branch filters and invalid formats");
    async Task AssertGrowth(string suffix, long? expected, (string day, long count)[] expectedRows)
    {
        using var file = await managerLimited.GetAsync(growth + suffix + "&format=xlsx");
        Need(file.StatusCode == HttpStatusCode.OK && file.Headers.CacheControl is { NoStore: true, Private: true } &&
             file.Content.Headers.ContentType?.MediaType == "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" &&
             file.Content.Headers.ContentDisposition is { DispositionType: "attachment", FileNameStar: "customer-growth.xlsx" },
             "Private growth workbook");
        using var archive = new ZipArchive(new MemoryStream(await file.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read);
        using var sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = XDocument.Load(sheet);
        XNamespace ns = xml.Root!.Name.Namespace;
        var lines = xml.Descendants(ns + "row").Select(row => row.Elements(ns + "c").Select(c => c.Value).ToArray()).ToArray();
        Need(lines.Length == 5 + expectedRows.Length && lines[2][1] == (expected?.ToString(CultureInfo.InvariantCulture) ?? "رویدادی در دست نیست") &&
             (suffix != day || lines[3].SequenceEqual(new[] { "جمع دورهٔ قبل", "1", "1405/09/27", "1405/09/27" })) &&
             lines.Skip(5).All(line => line.Length == 2) &&
             lines.Skip(5).Select(line => (line[0], long.Parse(line[1], CultureInfo.InvariantCulture))).SequenceEqual(
                expectedRows.Select(x => ("1405/09/" + (int.Parse(x.day[8..], CultureInfo.InvariantCulture) + 9), x.count))),
             "Growth workbook has only recorded days, exact totals and no identity columns");
        using var printed = await managerLimited.GetAsync(growth + suffix + "&format=print");
        var markup = await printed.Content.ReadAsStringAsync();
        Need(printed.StatusCode == HttpStatusCode.OK && printed.Headers.CacheControl is { NoStore: true, Private: true } &&
             printed.Content.Headers.ContentType?.MediaType == "text/html" && printed.Headers.Contains("Content-Security-Policy") &&
             !markup.Contains("<script", StringComparison.OrdinalIgnoreCase), "Private static growth print");
        var page = XElement.Parse(markup[markup.IndexOf("<html", StringComparison.Ordinal)..]);
        Need((string?)page.Attribute("dir") == "rtl" && (string?)page.Attribute("lang") == "fa" &&
             page.Descendants("bdi").Select(x => x.Value).SequenceEqual(lines.Skip(1).Take(3).SelectMany(row => row.Skip(1))) &&
             page.Descendants("tbody").Single().Elements("tr").Count() == expectedRows.Length &&
             page.Descendants("td").Select(x => x.Value).SequenceEqual(lines.Skip(5).SelectMany(row => row)),
             "Growth print matches workbook dates, current/prior totals and observed days including empty periods");
        using var r = await managerLimited.GetAsync(growth + suffix);
        Need(r.StatusCode == HttpStatusCode.OK && r.Headers.CacheControl is { NoStore: true, Private: true },
            "Authorized growth should be private, non-cacheable");
        var data = await r.Content.ReadFromJsonAsync<JsonElement>();
        var total = data.GetProperty("recordedTotal");
        var rows = data.GetProperty("daily").EnumerateArray().ToArray();
        Need(data.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(
                new[] { "coverage", "daily", "from", "previous", "recordedTotal", "through", "timeZone" }) &&
             data.GetProperty("coverage").GetString() == "recordedEventsOnly" && data.GetProperty("timeZone").GetString() == "Asia/Tehran" &&
             (expected.HasValue ? total.GetInt64() == expected.Value : total.ValueKind == JsonValueKind.Null) &&
             rows.All(row => row.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "date", "recorded" })) &&
             rows.Select(row => (row.GetProperty("date").GetString()!, row.GetProperty("recorded").GetInt64())).SequenceEqual(expectedRows),
             "Recorded aggregate only, accurate dates, no IDs and no inferred zero");
    }
    await AssertGrowth(day, 2, [("2026-12-19", 2)]);
    await AssertGrowth("?from=2026-12-18&through=2026-12-21", 4, [("2026-12-18", 1), ("2026-12-19", 2), ("2026-12-20", 1)]);
    await AssertGrowth("?from=2026-12-17&through=2026-12-17", null, []);
    async Task AssertPriorGrowth(string suffix, string first, string last, long? count)
    {
        var document = await managerLimited.GetFromJsonAsync<JsonElement>(growth + suffix);
        var prior = document.GetProperty("previous");
        var recorded = prior.GetProperty("recordedTotal");
        Need(prior.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(new[] { "from", "recordedTotal", "through" }) &&
             prior.GetProperty("from").GetString() == first && prior.GetProperty("through").GetString() == last &&
             (count.HasValue ? recorded.GetInt64() == count.Value : recorded.ValueKind == JsonValueKind.Null),
             "Growth prior period is adjacent and equal, excludes repeated accounts and never infers zero");
    }
    await AssertPriorGrowth(day, "2026-12-18", "2026-12-18", 1);
    await AssertPriorGrowth("?from=2026-12-20&through=2026-12-21", "2026-12-18", "2026-12-19", 3);
    await AssertPriorGrowth("?from=2026-12-18&through=2026-12-19", "2026-12-16", "2026-12-17", null);
    var firstGrowthDay = await managerLimited.GetFromJsonAsync<JsonElement>(growth + "?from=1900-01-01&through=1900-01-01");
    Need(firstGrowthDay.GetProperty("previous").ValueKind == JsonValueKind.Null, "Growth comparison stops at the historical floor");
    Need((await managerLimited.GetAsync(growth + day + "&branchId=" + branchA.Id)).StatusCode == HttpStatusCode.BadRequest &&
         (await managerLimited.GetAsync(growth + "?from=2026-12-01&through=2027-01-01")).StatusCode == HttpStatusCode.BadRequest,
         "Growth cannot be sliced by branch and cap at 31 days");
    db.Remove(growthGrant);
    await db.SaveChangesAsync();
    Need((await managerLimited.GetAsync(growthPrint)).StatusCode == HttpStatusCode.Forbidden &&
         (await managerLimited.GetAsync(growthFile)).StatusCode == HttpStatusCode.Forbidden &&
         (await managerLimited.GetAsync(growth + day)).StatusCode == HttpStatusCode.Forbidden &&
         (await managerLimited.GetAsync(path + "/access")).StatusCode == HttpStatusCode.Forbidden,
        "Revoking global grant hides growth in the current session");
    db.Add(growthGrant);
    await db.SaveChangesAsync();
    Console.WriteLine("PASS 04-C recorded customer growth: global grant, live revoke, provenance and dedup, local days, bounded, privacy and no inferred zero");
    const string finance = path + "/finance";
    Need((await anon.GetAsync(finance + day)).StatusCode == HttpStatusCode.Unauthorized, "Anonymous finance");
    Need((await marketing.GetAsync(finance + day)).StatusCode == HttpStatusCode.Unauthorized, "Marketer finance");
    Need((await managerA.GetAsync(finance + day)).StatusCode == HttpStatusCode.Forbidden, "Reservation permission cannot read finance");
    Need((await managerB.GetAsync(finance + day + "&branchId=" + branchA.Id)).StatusCode == HttpStatusCode.BadRequest, "Finance scope intersection must exclude a branch outside the reservation grant");
    await AssertFinance(day, "100000");
    await AssertFinance(day + "&branchId=" + branchB.Id, "60000");
    await AssertFinance(day + "&branchId=" + branchBSecond.Id, "40000");
    await AssertFinance("?from=2026-12-20&through=2026-12-20", "90000");
    await AssertFinance("?from=2026-12-21&through=2026-12-21", "0");
    var daily = await AssertFinance("?from=2026-12-18&through=2026-12-21", "225000");
    Need(daily.EnumerateArray().Select(p => p.GetProperty("date").GetString()).SequenceEqual(
            new[] { "2026-12-18", "2026-12-19", "2026-12-20", "2026-12-21" }) &&
        daily.EnumerateArray().Select(p => p.GetProperty("platformRevenueNetRial").GetString()).SequenceEqual(
            new[] { "35000", "100000", "90000", "0" }), "Daily local-midnight buckets, zero-fill and regional reconciliation");
    async Task CheckSettlements(HttpClient actor, string suffix, long[] expected)
    {
        var data = await actor.GetFromJsonAsync<JsonElement>(path + "/finance" + suffix);
        var item = data.GetProperty("settlements");
        var keys = new[] { "total", "queued", "sent", "unknown", "paid", "failed" };
        Need(item.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(keys.Append("dateBasis").Order()),
            "Settlement response must not expose sensitive records");
        Need(item.GetProperty("dateBasis").GetString() == "eligible" &&
            keys.Select(key => item.GetProperty(key).GetInt64()).SequenceEqual(expected),
            "Settlement snapshot must honor scope, exact state and local eligibility dates");
    }
    async Task CheckSettlementPrint(string suffix, string scope, long[] expected)
    {
        using var r = await managerB.GetAsync(finance + suffix + "&format=settlement-print");
        var html = await r.Content.ReadAsStringAsync();
        Need(r.IsSuccessStatusCode && r.Headers.CacheControl is {NoStore:true,Private:true} &&
             r.Headers.TryGetValues("Content-Security-Policy", out var csp) && csp.Single().Contains("default-src 'none'") &&
             r.Headers.TryGetValues("Referrer-Policy", out var referrer) && referrer.Single() == "no-referrer" &&
             r.Content.Headers.ContentType?.MediaType == "text/html" && html.Contains("dir=\"rtl\"") &&
             html.Contains(System.Text.Encodings.Web.HtmlEncoder.Default.Encode(scope)) &&
             !html.Contains("fixture-private") && !html.Contains("<script", StringComparison.OrdinalIgnoreCase),
             "Settlement print: protected static view and scoped display, no references");
        var cells = System.Text.RegularExpressions.Regex.Matches(html, "<td><bdi dir=\"ltr\">([0-9]+)</bdi></td>");
        Need(cells.Select(cell => long.Parse(cell.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).SequenceEqual(expected),
             "Settlement print and current report have exactly the same six scoped counts");
    }
    await CheckSettlementPrint(day, "تمام شعب مجاز مالی", [6, 1, 1, 1, 2, 1]);
    await CheckSettlementPrint(day + "&branchId=" + branchBSecond.Id, branchBSecond.Name, [1, 0, 0, 0, 1, 0]);
    await CheckSettlementPrint("?from=2026-12-21&through=2026-12-21", "تمام شعب مجاز مالی", [0, 0, 0, 0, 0, 0]);
    foreach (var (actor, suffix, status) in new[] {
        (anon, day, HttpStatusCode.Unauthorized), (marketing, day, HttpStatusCode.Unauthorized),
        (managerA, day, HttpStatusCode.Forbidden), (managerB, day + "&branchId=" + branchA.Id, HttpStatusCode.BadRequest),
        (managerB, day + "&format=settlement-print", HttpStatusCode.BadRequest) })
    {
        using var forbiddenPrint = await actor.GetAsync(finance + suffix + "&format=settlement-print");
        Need(forbiddenPrint.StatusCode == status && forbiddenPrint.Content.Headers.ContentType?.MediaType != "text/html",
            "Wrong actor, branch or format may not receive settlement print");
    }
    async Task CheckSettlementWorkbook(string suffix, string scope, string date, long[] expected)
    {
        using var r = await managerB.GetAsync(finance + suffix + "&format=settlement-xlsx");
        Need(r.IsSuccessStatusCode && r.Headers.CacheControl is {NoStore:true,Private:true} &&
             r.Content.Headers.ContentType?.MediaType == "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" &&
             r.Content.Headers.ContentDisposition?.FileNameStar == "settlement-counts.xlsx", "Settlement workbook attachment contract");
        using var buffer = new MemoryStream(await r.Content.ReadAsByteArrayAsync());
        using var archive = new ZipArchive(buffer, ZipArchiveMode.Read);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = XDocument.Load(sheet);
        var rows = xml.Descendants(ns + "row").Select(row => row.Elements(ns + "c").ToArray()).ToArray();
        string Value(XElement cell) => cell.Element(ns + "v")?.Value ?? cell.Descendants(ns + "t").Single().Value;
        Need(xml.Descendants(ns + "sheetView").Single().Attribute("rightToLeft")?.Value == "1" &&
             !xml.Descendants(ns + "f").Any() && !xml.Descendants(ns + "hyperlink").Any() &&
             rows.Select(row => row.Length).SequenceEqual([1, 3, 2, 1, 2, 2, 2, 2, 2, 2, 2]) &&
             Value(rows[1][1]) == date && Value(rows[1][2]) == date && Value(rows[2][1]) == scope &&
             rows.Skip(5).Select(row => Value(row[0])).SequenceEqual(["کل درخواست‌ها", "در صف", "ارسال‌شده", "نامشخص", "پرداخت‌شده", "ناموفق"]) &&
             rows.Skip(5).Select(row => long.Parse(row[1].Element(ns + "v")!.Value, CultureInfo.InvariantCulture)).SequenceEqual(expected),
             "Settlement workbook: only scoped metadata and exact numeric counts in same order as print");
    }
    await CheckSettlementWorkbook(day, "تمام شعب مجاز مالی", "1405/09/28", [6, 1, 1, 1, 2, 1]);
    await CheckSettlementWorkbook(day + "&branchId=" + branchBSecond.Id, branchBSecond.Name, "1405/09/28", [1, 0, 0, 0, 1, 0]);
    await CheckSettlementWorkbook("?from=2026-12-21&through=2026-12-21", "تمام شعب مجاز مالی", "1405/09/30", [0, 0, 0, 0, 0, 0]);
    foreach (var (actor, suffix, status) in new[] {
        (anon, day, HttpStatusCode.Unauthorized), (marketing, day, HttpStatusCode.Unauthorized),
        (managerA, day, HttpStatusCode.Forbidden), (managerB, day + "&branchId=" + branchA.Id, HttpStatusCode.BadRequest),
        (managerB, day + "&format=settlement-print", HttpStatusCode.BadRequest) })
    {
        using var r = await actor.GetAsync(finance + suffix + "&format=settlement-xlsx");
        Need(r.StatusCode == status && r.Content.Headers.ContentDisposition is null,
            "Wrong actor, branch or duplicate format cannot receive the settlement workbook");
    }
    Console.WriteLine("PASS 04-C settlement workbook: RTL, six exact counts, dates, same finance scope, safe cells, malformed/denied/empty cases");
    Console.WriteLine("PASS 04-C printable settlement counts: same date and finance scope, static/RTL and no PII or amounts; access and empty cases");
    await CheckSettlements(managerB, day, [6, 1, 1, 1, 2, 1]);
    await CheckSettlements(managerB, day + "&branchId=" + branchB.Id, [5, 1, 1, 1, 1, 1]);
    await CheckSettlements(managerB, day + "&branchId=" + branchBSecond.Id, [1, 0, 0, 0, 1, 0]);
    await CheckSettlements(managerB, "?from=2026-12-21&through=2026-12-21", [0, 0, 0, 0, 0, 0]);
    async Task CheckOrders(string suffix, long[] expected)
    {
        var data = await managerB.GetFromJsonAsync<JsonElement>(finance + suffix);
        var item = data.GetProperty("orders");
        var keys = new[] { "total", "held", "confirmed", "arrived", "cancelled", "noShow", "expired", "transferred" };
        Need(item.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(keys.Append("dateBasis").Order()),
            "Order response must expose aggregate counts only");
        Need(item.GetProperty("dateBasis").GetString() == "purchaseRecorded" &&
            keys.Select(key => item.GetProperty(key).GetInt64()).SequenceEqual(expected),
            "Orders must use current associated booking state and recorded purchase date");
    }
    await CheckOrders(day, [7, 1, 1, 1, 1, 1, 1, 1]);
    await CheckOrders(day + "&branchId=" + branchB.Id, [1, 0, 1, 0, 0, 0, 0, 0]);
    await CheckOrders(day + "&branchId=" + branchBSecond.Id, [6, 1, 0, 1, 1, 1, 1, 1]);
    await CheckOrders("?from=2026-12-18&through=2026-12-18", [1, 0, 0, 1, 0, 0, 0, 0]);
    await CheckOrders("?from=2026-12-20&through=2026-12-20", [1, 0, 0, 0, 0, 0, 1, 0]);
    await CheckOrders("?from=2026-12-21&through=2026-12-21", [0, 0, 0, 0, 0, 0, 0, 0]);
    Console.WriteLine("PASS 04-C recorded orders: current booking states, distinct purchase-date cohort, both boundaries, scope and aggregate privacy");
    async Task CheckLatestInvoices(string suffix, long[] expected)
    {
        var data = await managerB.GetFromJsonAsync<JsonElement>(finance + suffix);
        var item = data.GetProperty("latestInvoiceStates");
        var keys = new[] { "total", "notIssued", "issued", "accepted", "disputed", "supersededWithoutReplacement" };
        Need(item.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(keys.Append("dateBasis").Order()),
            "Latest invoices must expose aggregate counts only");
        Need(item.GetProperty("dateBasis").GetString() == "purchaseRecorded" &&
            keys.Select(key => item.GetProperty(key).GetInt64()).SequenceEqual(expected),
            "Count each scoped purchase once, use the highest invoice revision, and count missing and terminal superseded separately");
    }
    async Task CheckInvoiceExports(string suffix, long[] expected)
    {
        using var r = await managerB.GetAsync(finance + suffix + "&format=invoice-xlsx");
        Need(r.IsSuccessStatusCode && r.Headers.CacheControl is {NoStore:true,Private:true} &&
             r.Content.Headers.ContentType?.MediaType == "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" &&
             r.Content.Headers.ContentDisposition?.FileNameStar == "latest-invoice-counts.xlsx", "Invoice workbook attachment contract");
        using var memory = new MemoryStream(await r.Content.ReadAsByteArrayAsync());
        using var zip = new ZipArchive(memory, ZipArchiveMode.Read);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var sheet = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = XDocument.Load(sheet);
        var rows = xml.Descendants(ns + "row").Select(row => row.Elements(ns + "c").ToArray()).ToArray();
        Need(xml.Descendants(ns + "sheetView").Single().Attribute("rightToLeft")?.Value == "1" &&
             !xml.Descendants(ns + "f").Any() && !xml.Descendants(ns + "hyperlink").Any() &&
             rows.Select(row => row.Length).SequenceEqual([1, 3, 2, 1, 2, 2, 2, 2, 2, 2, 2]) &&
             rows.Skip(5).Select(row => row[0].Descendants(ns + "t").Single().Value).SequenceEqual(
                ["کل سفارش‌ها", "بدون فاکتور", "صادرشده", "پذیرفته‌شده", "مورد اعتراض", "جایگزین‌شده بدون نسخهٔ بعدی"]) &&
             rows.Skip(5).Select(row => long.Parse(row[1].Element(ns + "v")!.Value, CultureInfo.InvariantCulture)).SequenceEqual(expected),
             "Workbook uses the same scoped invoice counts and contains no detailed transaction rows");
        using var print = await managerB.GetAsync(finance + suffix + "&format=invoice-print");
        var html = await print.Content.ReadAsStringAsync();
        Need(print.IsSuccessStatusCode && print.Headers.CacheControl is {NoStore:true,Private:true} &&
             print.Content.Headers.ContentType?.MediaType == "text/html" &&
             html.Contains("dir=\"rtl\"") && html.Contains("این گزارش وضعیت پرداخت نیست.") &&
             !html.Contains("<script", StringComparison.OrdinalIgnoreCase) && !html.Contains("fixture-private") &&
             System.Text.RegularExpressions.Regex.Matches(html, "<td><bdi dir=\"ltr\">([0-9]+)</bdi></td>")
                .Select(match => long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)).SequenceEqual(expected),
             "Printable report has exactly the same aggregate invoice rows and static RTL output");
    }
    await CheckInvoiceExports(day, [7, 3, 1, 1, 1, 1]);
    await CheckInvoiceExports(day + "&branchId=" + branchB.Id, [1, 0, 0, 1, 0, 0]);
    await CheckInvoiceExports(day + "&branchId=" + branchBSecond.Id, [6, 3, 1, 0, 1, 1]);
    await CheckInvoiceExports("?from=2026-12-21&through=2026-12-21", [0, 0, 0, 0, 0, 0]);
    foreach (var (actor, suffix, status) in new[] {
        (anon, day, HttpStatusCode.Unauthorized), (marketing, day, HttpStatusCode.Unauthorized),
        (managerA, day, HttpStatusCode.Forbidden), (managerB, day + "&branchId=" + branchA.Id, HttpStatusCode.BadRequest),
        (managerB, day + "&format=settlement-print", HttpStatusCode.BadRequest) })
    foreach (var format in new[] { "invoice-xlsx", "invoice-print" })
    {
        using var response = await actor.GetAsync(finance + suffix + "&format=" + format);
        Need(response.StatusCode == status && response.Content.Headers.ContentDisposition is null &&
             response.Content.Headers.ContentType?.MediaType != "text/html", "Unauthorized invoice export must not emit a file or HTML");
    }
    Console.WriteLine("PASS 04-C latest invoice workbook and print: same purchase cohort, scoped six rows, no transaction detail, access and empty cases");
    await CheckLatestInvoices(day, [7, 3, 1, 1, 1, 1]);
    await CheckLatestInvoices(day + "&branchId=" + branchB.Id, [1, 0, 0, 1, 0, 0]);
    await CheckLatestInvoices(day + "&branchId=" + branchBSecond.Id, [6, 3, 1, 0, 1, 1]);
    await CheckLatestInvoices("?from=2026-12-18&through=2026-12-18", [1, 0, 1, 0, 0, 0]);
    await CheckLatestInvoices("?from=2026-12-20&through=2026-12-20", [1, 0, 0, 0, 1, 0]);
    await CheckLatestInvoices("?from=2026-12-21&through=2026-12-21", [0, 0, 0, 0, 0, 0]);
    Console.WriteLine("PASS 04-C latest invoice states: exact purchase-date cohort, branch access, latest revision, missing and anomalous states, aggregate privacy");
    async Task CheckGatewayAttempts(string suffix, long[] expected)
    {
        var data = await managerB.GetFromJsonAsync<JsonElement>(finance + suffix);
        var item = data.GetProperty("gatewayAttempts");
        var keys = new[] { "total", "created", "verifying", "received", "declined", "uncertain", "reversed" };
        Need(item.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(keys.Append("dateBasis").Order()),
            "Gateway response must expose aggregate counts only");
        Need(item.GetProperty("dateBasis").GetString() == "gatewayStarted" &&
            keys.Select(key => item.GetProperty(key).GetInt64()).SequenceEqual(expected),
            "Gateway counts must use attempt state and start time, not purchase or funding date");
    }
    await CheckGatewayAttempts(day, [7, 1, 1, 2, 1, 1, 1]);
    await CheckGatewayAttempts(day + "&branchId=" + branchB.Id, [6, 1, 1, 1, 1, 1, 1]);
    await CheckGatewayAttempts(day + "&branchId=" + branchBSecond.Id, [1, 0, 0, 1, 0, 0, 0]);
    await CheckGatewayAttempts("?from=2026-12-20&through=2026-12-20", [1, 0, 0, 1, 0, 0, 0]);
    await CheckGatewayAttempts("?from=2026-12-21&through=2026-12-21", [0, 0, 0, 0, 0, 0, 0]);
    Console.WriteLine("PASS 04-C gateway attempts: all six states, UTC boundaries, same payment multiple attempts, wallet exclusion, branch/city scope and privacy");
    Console.WriteLine("PASS 04-C actual settlement request states: all five, exact window boundaries, branch/city scope, zero and privacy");

    async Task CheckSales(string suffix, string rial, long count, long midnightCount, long afternoon, long[] counts)
    {
        using var response = await managerB.GetAsync(finance + suffix);
        Need(response.IsSuccessStatusCode, "Checkout report failed: " + response.StatusCode);
        var sales = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sales");
        Need(sales.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(
            new[]{"branches","branchesTruncated","daily","dateBasis","grossRial","hourly","previous","transactions"}), "Unexpected sale data");
        Need(sales.GetProperty("dateBasis").GetString() == "checkoutPosted" &&
            sales.GetProperty("grossRial").GetString() == rial && sales.GetProperty("transactions").GetInt64() == count,
            "Sales scope, paid credit only and gross exact rial");
        var hours = sales.GetProperty("hourly").EnumerateArray().ToArray();
        Need(hours.Select(h => h.GetProperty("hour").GetInt32()).SequenceEqual(Enumerable.Range(0,24)) &&
            hours.Sum(h=>h.GetProperty("transactions").GetInt64()) == count &&
            hours[0].GetProperty("transactions").GetInt64() == midnightCount &&
            hours[13].GetProperty("transactions").GetInt64() == afternoon, "Hourly totals at Iran local hours");
        var dailySales = sales.GetProperty("daily").EnumerateArray().ToArray();
        Need(dailySales.Select(h => h.GetProperty("transactions").GetInt64()).SequenceEqual(counts) &&
            dailySales.Sum(h => decimal.Parse(h.GetProperty("grossRial").GetString()!, System.Globalization.CultureInfo.InvariantCulture))
                .ToString("0", System.Globalization.CultureInfo.InvariantCulture) == rial, "Daily gross reconciles and gap is zero");
    }
    async Task CheckGrossPrevious(string suffix, string first, string last, string gross)
    {
        using var r = await managerB.GetAsync(finance + suffix);
        Need(r.IsSuccessStatusCode, "Gross previous comparison failed");
        var prior = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sales").GetProperty("previous");
        Need(prior.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(new[] { "from", "grossRial", "through" }) &&
             prior.GetProperty("from").GetString() == first && prior.GetProperty("through").GetString() == last &&
             prior.GetProperty("grossRial").GetString() == gross, "Prior gross is the adjacent equal-length period, scoped, precise and aggregate-only");
    }
    await CheckGrossPrevious(day, "2026-12-18", "2026-12-18", "999");
    await CheckGrossPrevious(day + "&branchId=" + branchBSecond.Id, "2026-12-18", "2026-12-18", "0");
    await CheckGrossPrevious("?from=2026-12-19&through=2026-12-20", "2026-12-17", "2026-12-18", "999");
    await CheckGrossPrevious("?from=2026-12-20&through=2026-12-20", "2026-12-19", "2026-12-19", "2501815");
    var historicalSales = await managerB.GetFromJsonAsync<JsonElement>(finance + "?from=1900-01-01&through=1900-01-01");
    Need(historicalSales.GetProperty("sales").GetProperty("previous").ValueKind == JsonValueKind.Null,
        "Comparison isn't available beyond supported dates");
    Console.WriteLine("PASS 04-C prior gross checkout amounts: equal-length adjacent scope, exact boundaries, zero, privacy and historical floor");
    async Task CheckBranches(string suffix, Guid[] ids, string[] amounts, long[] transactions)
    {
        using var response = await managerB.GetAsync(finance + suffix);
        Need(response.IsSuccessStatusCode, "Branch ranking report failed");
        var sales = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sales");
        var ranking = sales.GetProperty("branches").EnumerateArray().ToArray();
        Need(!sales.GetProperty("branchesTruncated").GetBoolean() &&
            ranking.Select(x => x.GetProperty("id").GetGuid()).SequenceEqual(ids) &&
            ranking.Select(x => x.GetProperty("grossRial").GetString()).SequenceEqual(amounts) &&
            ranking.Select(x => x.GetProperty("transactions").GetInt64()).SequenceEqual(transactions),
            "Branch sales independent scopes, order, exact amounts and counts");
        Need(ranking.All(x => x.EnumerateObject().Select(y => y.Name).Order()
            .SequenceEqual(new[] {"grossRial","id","name","transactions"})), "Only aggregate branch attributes");
    }
    await CheckBranches(day, [branchB.Id, branchBSecond.Id], ["2500305", "1510"], [2,1]);
    await CheckBranches(day + "&branchId=" + branchBSecond.Id, [branchBSecond.Id], ["1510"], [1]);
    await CheckBranches("?from=2026-12-21&through=2026-12-21", [], [], []);
    Console.WriteLine("PASS 04-C gross sales by permitted branch: deterministic ranking, exact values, scope, empty and data minimization");
    await CheckSales(day, "2501815", 3, 2, 1, [3]);
    await CheckSales(day + "&branchId=" + branchB.Id, "2500305", 2, 2, 0, [2]);
    await CheckSales(day + "&branchId=" + branchBSecond.Id, "1510", 1, 0, 1, [1]);
    await CheckSales("?from=2026-12-19&through=2026-12-21", "2510580", 4, 3, 1, [3,1,0]);
    Console.WriteLine("PASS 04-C posted checkout gross and hourly counts: scope, boundaries, refund/late exclusion and daily reconciliation");
    var branchDaily = await AssertFinance("?from=2026-12-18&through=2026-12-21&branchId=" + branchB.Id, "95000");
    Need(branchDaily.EnumerateArray().Select(p => p.GetProperty("platformRevenueNetRial").GetString())
        .SequenceEqual(new[] { "35000", "60000", "0", "0" }), "Daily branch scope and reversal");
    var reversalDaily = await AssertFinance("?from=2027-01-02&through=2027-01-03&branchId=" + branchB.Id, "-15");
    Need(reversalDaily.EnumerateArray().Select(p => p.GetProperty("date").GetString())
            .SequenceEqual(new[] { "2027-01-02", "2027-01-03" }) &&
        reversalDaily.EnumerateArray().Select(p => p.GetProperty("platformRevenueNetRial").GetString())
            .SequenceEqual(new[] { "-15", "0" }), "Net reversal stays negative and the following empty day is zero-filled");
    var maxDaily = await AssertFinance("?from=2026-12-01&through=2026-12-31", "225000");
    Need(maxDaily.GetArrayLength() == 31 &&
        (await managerB.GetAsync(finance + "?from=2026-12-01&through=2027-01-01")).StatusCode == HttpStatusCode.BadRequest,
        "Daily output is capped at 31 days");
    Console.WriteLine("PASS 04-C daily finance series: days in Tehran, zero fill, regional and branch reconciliation, 31-day cap");
    async Task CheckNetRevenueXlsx(string suffix, string scopeLabel)
    {
        using var display = await managerB.GetAsync(finance + suffix);
        var visible = await display.Content.ReadFromJsonAsync<JsonElement>();
        using var file = await managerB.GetAsync(finance + suffix + "&format=xlsx");
        Need(file.StatusCode == HttpStatusCode.OK && file.Headers.CacheControl is {NoStore:true,Private:true} &&
             file.Content.Headers.ContentType?.MediaType == "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" &&
             file.Content.Headers.ContentDisposition?.FileNameStar == "platform-net-revenue.xlsx", "Net revenue attachment contract");
        using var buffer = new MemoryStream(await file.Content.ReadAsByteArrayAsync());
        using var archive = new ZipArchive(buffer, ZipArchiveMode.Read);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = XDocument.Load(sheet);
        Need(xml.Descendants(ns + "sheetView").Single().Attribute("rightToLeft")?.Value == "1" &&
             !xml.Descendants(ns + "f").Any() && !xml.Descendants(ns + "hyperlink").Any() &&
             !xml.ToString().Contains("fixture-private"), "RTL, non-executable and aggregates only");
        var rows = xml.Descendants(ns + "row").Select(row => row.Elements(ns + "c").ToArray()).ToArray();
        string Value(XElement cell) => cell.Element(ns + "v")?.Value ?? cell.Descendants(ns + "t").Single().Value;
        static string Toman(string rial) => (decimal.Parse(rial, System.Globalization.CultureInfo.InvariantCulture)/10)
            .ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        var calendar = new System.Globalization.PersianCalendar();
        string Persian(string value)
        {
            var t = DateOnly.ParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue);
            return FormattableString.Invariant($"{calendar.GetYear(t):0000}/{calendar.GetMonth(t):00}/{calendar.GetDayOfMonth(t):00}");
        }
        var expected = visible.GetProperty("daily").EnumerateArray().ToArray();
        Need(rows.Length == expected.Length + 6 && Value(rows[2][1]) == scopeLabel &&
             Value(rows[1][1]) == Persian(visible.GetProperty("from").GetString()!) &&
             Value(rows[1][2]) == Persian(visible.GetProperty("through").GetString()!) &&
             Value(rows[4][1]) == Toman(visible.GetProperty("platformRevenueNetRial").GetString()!) &&
             rows.Skip(6).Zip(expected).All(pair => Value(pair.First[0]) == Persian(pair.Second.GetProperty("date").GetString()!) &&
                 Value(pair.First[1]) == Toman(pair.Second.GetProperty("platformRevenueNetRial").GetString()!)),
             "Date, current scoped total, and daily net revenue must reconcile to JSON");
    }
    await CheckNetRevenueXlsx(day, "تمام شعب مجاز مالی");
    await CheckNetRevenueXlsx(day + "&branchId=" + branchB.Id, branchB.Name);
    await CheckNetRevenueXlsx("?from=2026-12-01&through=2026-12-31", "تمام شعب مجاز مالی");
    foreach (var (actor, suffix, status) in new[] {
        (anon, day, HttpStatusCode.Unauthorized), (managerA, day, HttpStatusCode.Forbidden),
        (managerB, day + "&branchId=" + branchA.Id, HttpStatusCode.BadRequest),
        (managerB, day + "&format=xlsx", HttpStatusCode.BadRequest),
        (managerB, "?from=2026-12-01&through=2027-01-01", HttpStatusCode.BadRequest) })
    {
        using var deniedExport = await actor.GetAsync(finance + suffix + "&format=xlsx");
        Need(deniedExport.StatusCode == status && deniedExport.Content.Headers.ContentDisposition is null,
            "Rejected financial scope or request cannot receive a file");
    }
    using (var exactFile = new MemoryStream(Kafe2.Application.Growth.GrowthReportExport.PlatformRevenueXlsx(
        new DateOnly(2026, 12, 19), new DateOnly(2026, 12, 20), "=private-fixture",
        [(new DateOnly(2026, 12, 19), -13m), (new DateOnly(2026, 12, 20), 1234567890123456789m)])))
    using (var exactArchive = new ZipArchive(exactFile, ZipArchiveMode.Read))
    using (var exactSheet = exactArchive.GetEntry("xl/worksheets/sheet1.xml")!.Open())
    {
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var exact = XDocument.Load(exactSheet);
        XElement Cell(string coordinate) => exact.Descendants(ns + "c").Single(c => c.Attribute("r")?.Value == coordinate);
        Need(Cell("B3").Attribute("t")?.Value == "inlineStr" && Cell("B3").Value == "=private-fixture" &&
             Cell("B7").Element(ns + "v")?.Value == "-1.3" && Cell("B8").Attribute("t")?.Value == "inlineStr" &&
             Cell("B8").Value == "123456789012345678.9" && Cell("B5").Value == "123456789012345677.6" &&
             !exact.Descendants(ns + "f").Any(), "Negative/fractional and oversized exact values without formula injection");
    }
    Console.WriteLine("PASS 04-C net revenue XLSX: role intersection, same dated branch scope/values, RTL, no formulas, exact negative/fractional/large");
    async Task<JsonElement> AssertFinance(string queryString, string expected)
    {
        using var response = await managerB.GetAsync(finance + queryString);
        Need(response.StatusCode == HttpStatusCode.OK && response.Headers.CacheControl is {NoStore:true,Private:true}, "Finance response/status/cache");
        var data = await response.Content.ReadFromJsonAsync<JsonElement>();
        Need(data.GetProperty("platformRevenueNetRial").GetString() == expected &&
            data.GetProperty("dateBasis").GetString() == "ledgerPosted" &&
            data.GetProperty("profitStatus").GetString() == "notCalculated", "Reconciled amount or financial reporting metadata");
        return data.GetProperty("daily");
    }
    Console.WriteLine("PASS 04-C posted finance: scoped visibility, exact branch and regional sums, reversals, wallet exclusion and local midnight");

    // Keep the same signed-in manager session while changing synthetic grants.
    db.Remove(regionalFinance);
    await db.SaveChangesAsync();
    using (var denied = await managerB.GetAsync(finance + day))
    {
        Need(denied.StatusCode == HttpStatusCode.Forbidden && denied.Headers.CacheControl is {NoStore:true,Private:true}
            && !((await denied.Content.ReadAsStringAsync()).Contains("platformRevenueNetRial")),
            "An active session must lose the revoked finance scope without returning an amount");
    }
    using (var revokedPrint = await managerB.GetAsync(finance + day + "&format=settlement-print"))
        Need(revokedPrint.StatusCode == HttpStatusCode.Forbidden &&
             revokedPrint.Headers.CacheControl is {NoStore:true,Private:true} &&
             revokedPrint.Content.Headers.ContentType?.MediaType != "text/html",
            "The same active manager session cannot print a settlement view after finance scope is revoked");
    using (var revokedWorkbook = await managerB.GetAsync(finance + day + "&format=settlement-xlsx"))
        Need(revokedWorkbook.StatusCode == HttpStatusCode.Forbidden &&
             revokedWorkbook.Headers.CacheControl is {NoStore:true,Private:true} &&
             revokedWorkbook.Content.Headers.ContentDisposition is null,
             "The same active manager session cannot download settlement workbook after scope revocation");
    foreach (var format in new[] { "invoice-xlsx", "invoice-print" })
    {
        using var revokedInvoiceExport = await managerB.GetAsync(finance + day + "&format=" + format);
        Need(revokedInvoiceExport.StatusCode == HttpStatusCode.Forbidden &&
            revokedInvoiceExport.Headers.CacheControl is {NoStore:true,Private:true} &&
            revokedInvoiceExport.Content.Headers.ContentType?.MediaType != "text/html" &&
            revokedInvoiceExport.Content.Headers.ContentDisposition is null,
            "Same active manager may not export invoice counts after finance revocation");
    }
    Console.WriteLine("PASS 04-C invoice export after same-session permission revocation");
    Need((await managerB.GetAsync(path + day)).StatusCode == HttpStatusCode.OK, "Finance revocation must not remove reservations access");
    var branchFinance = Grant(b, null, branchBSecond.Id, "Reports.Finance");
    await db.SaveChangesAsync();
    await AssertFinance(day, "40000");
    await AssertFinance(day + "&branchId=" + branchBSecond.Id, "40000");
    Need((await managerB.GetAsync(finance + day + "&branchId=" + branchB.Id)).StatusCode == HttpStatusCode.BadRequest,
        "An exact branch regrant must not reopen a sibling branch");
    db.Remove(branchFinance);
    db.Add(regionalFinance);
    await db.SaveChangesAsync();
    await AssertFinance(day, "100000");
    Console.WriteLine("PASS 04-C active session finance: revocation, narrower regrant, sibling isolation and unaffected reservations");

    AssertReport(await Read(managerA, day), branchA.Id, 3, 1, 1, 1);
    async Task<JsonElement[]> ReadActivity(HttpClient actor, string suffix, bool truncated = false)
    {
        var recent = (await Read(actor, suffix)).GetProperty("recentActivity");
        Need(recent.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(new[] { "items", "truncated" }) &&
             recent.GetProperty("truncated").GetBoolean() == truncated, "Recent activity envelope/cap");
        var items = recent.GetProperty("items").EnumerateArray().ToArray();
        Need(items.All(i => i.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(
                new[] { "action", "branchName", "recordedUtc" }) &&
                i.GetProperty("recordedUtc").GetDateTimeOffset().Offset == TimeSpan.Zero),
            "Only branch name, known action and UTC timestamp may be surfaced");
        return items;
    }
    var activityDay = await ReadActivity(managerB, day);
    Need(activityDay.Select(x => x.GetProperty("action").GetString()).SequenceEqual(
        new[] { "branchResumed", "branchSuspended", "branchRejected", "branchCorrectionsRequested", "branchRegistered", "branchApproved" }),
        "Allowlisted actions, exact DB matches, date scope, deterministic newest-first and ID tie break");
    Need(activityDay[0].GetProperty("recordedUtc").GetDateTimeOffset() == midnight.AddHours(3) &&
         activityDay[^1].GetProperty("recordedUtc").GetDateTimeOffset() == midnight &&
         activityDay[^1].GetProperty("branchName").GetString() == branchB.Name &&
         activityDay[^2].GetProperty("branchName").GetString() == branchB.Name &&
         activityDay[^2].GetProperty("recordedUtc").GetDateTimeOffset() == midnight.AddMinutes(1) &&
         activityDay[..^2].All(x => x.GetProperty("branchName").GetString() == branchBSecond.Name), "UTC, branch names and first genuine registration only");
    Need((await ReadActivity(managerA, day)).Single().GetProperty("branchName").GetString() == branchA.Name &&
         (await ReadActivity(managerB, day + "&branchId=" + branchB.Id)).Length == 2 &&
         (await ReadActivity(managerB, day + "&branchId=" + branchBSecond.Id)).Length == 4 &&
         (await ReadActivity(managerLimited, day)).Length == 0, "Scoped city, branch filter and grant");
    var earlierActivity = await ReadActivity(managerB, "?from=2026-12-18&through=2026-12-18");
    Need(earlierActivity.Select(row => row.GetProperty("action").GetString()).Order().SequenceEqual(
         new[] { "branchRegistered", "branchRejected" }) &&
         (await ReadActivity(managerB, "?from=2026-12-20&through=2026-12-20")).Single().GetProperty("action").GetString() == "branchSuspended",
        "Prior and next boundaries");
    var cappedActivity = await ReadActivity(managerB, "?from=2026-12-21&through=2026-12-21", true);
    Need(cappedActivity.Length == 20 && cappedActivity[0].GetProperty("recordedUtc").GetDateTimeOffset() == midnight.AddDays(2).AddMinutes(21) &&
         cappedActivity[^1].GetProperty("recordedUtc").GetDateTimeOffset() == midnight.AddDays(2).AddMinutes(2),
        "Cap to newest twenty then report truncation");
    Console.WriteLine("PASS 04-C recent safe operational activity: exact allowlist/target, scope, UTC boundaries, stable sort, cap and privacy");
    var offerDay = "?from=2026-12-22&through=2026-12-22";
    var offerStart = midnight.AddDays(3);
    var offerReviewGrant = Grant(b, null, branchB.Id, "Offers.Review");
    var outsideReview = Grant(b, null, branchA.Id, "Offers.Review"); // No report grant here.
    Audit(branchB, "OfferRejected", offerStart, kind: "BranchOffer", target: purchaseB.OfferId);
    Audit(branchB, "OfferStopped", offerStart.AddHours(1), kind: "BranchOffer", target: purchaseB.OfferId);
    Audit(branchB, "OfferRejected", offerStart.AddHours(2), kind: "BranchOffer", target: purchaseB2.OfferId);
    Audit(branchB, "OfferStopped ", offerStart.AddHours(2), kind: "BranchOffer", target: purchaseB.OfferId);
    Audit(branchB, "OfferStopped", offerStart.AddHours(2), kind: "BranchOffer ", target: purchaseB.OfferId);
    Audit(branchB, "offerStopped", offerStart.AddHours(2), kind: "BranchOffer", target: purchaseB.OfferId);
    Audit(branchB, "OfferStopped", offerStart.AddHours(2), kind: "BranchOffer", target: Guid.NewGuid());
    Audit(branchB, "OfferApproved", offerStart.AddHours(2), kind: "BranchOffer", target: purchaseB.OfferId);
    Audit(branchB, "OfferStopped", offerStart.AddDays(1), kind: "BranchOffer", target: purchaseB.OfferId);
    Audit(branchBSecond, "OfferStopped", offerStart.AddHours(2), kind: "BranchOffer", target: purchaseB2.OfferId);
    Audit(branchA, "OfferStopped", offerStart.AddHours(2), kind: "BranchOffer", target: outside.OfferId);
    await db.SaveChangesAsync();
    var offerActivity = await ReadActivity(managerB, offerDay);
    Need(offerActivity.Select(x => x.GetProperty("action").GetString()).SequenceEqual(new[] { "offerStopped", "offerRejected" }) &&
         offerActivity.All(x => x.GetProperty("branchName").GetString() == branchB.Name) &&
         offerActivity[1].GetProperty("recordedUtc").GetDateTimeOffset() == offerStart &&
         (await ReadActivity(managerA, offerDay)).Length == 0 &&
         (await ReadActivity(managerB, offerDay + "&branchId=" + branchBSecond.Id)).Length == 0, "Offer activity: exact kind and verb, target linkage, range and intersected branch grants");
    db.Remove(offerReviewGrant);
    db.Remove(outsideReview);
    await db.SaveChangesAsync();
    Need((await ReadActivity(managerB, offerDay)).Length == 0, "Offer review revocation removes feed entries in the same login");
    Console.WriteLine("PASS 04-C recent offer decisions: scoped reject/stop, target, private fields, time and revocation");
    var mapDay = "?from=2026-12-24&through=2026-12-24";
    var mapStart = midnight.AddDays(5);
    var mapGrant = Grant(b, null, branchB.Id, "Branch.MapApprove");
    var nonReportMapGrant = Grant(b, null, branchA.Id, "Branch.MapApprove");
    Audit(branchB, "ApproveMap", mapStart);
    Audit(branchB, "ApproveMap ", mapStart.AddHours(1));
    Audit(branchB, "approveMap", mapStart.AddHours(1));
    Audit(branchB, "ApproveMap", mapStart.AddHours(1), kind: "Branch ");
    Audit(branchB, "ApproveMap", mapStart.AddHours(1), target: branchBSecond.Id);
    Audit(branchB, "ApproveMap", mapStart.AddTicks(-1));
    Audit(branchB, "ApproveMap", mapStart.AddDays(1));
    Audit(branchA, "ApproveMap", mapStart.AddHours(2));
    Audit(branchBSecond, "ApproveMap", mapStart.AddHours(2));
    await db.SaveChangesAsync();
    var mapActivity = (await ReadActivity(managerB, mapDay)).Single();
    Need(mapActivity.GetProperty("action").GetString() == "branchMapApproved" &&
         mapActivity.GetProperty("branchName").GetString() == branchB.Name &&
         mapActivity.GetProperty("recordedUtc").GetDateTimeOffset() == mapStart &&
         (await ReadActivity(managerA, mapDay)).Length == 0 &&
         (await ReadActivity(managerB, mapDay + "&branchId=" + branchBSecond.Id)).Length == 0,
        "Map activity: exact action and target, date boundaries and intersection of reporting and map grants");
    db.Remove(mapGrant);
    db.Remove(nonReportMapGrant);
    await db.SaveChangesAsync();
    Need((await ReadActivity(managerB, mapDay)).Length == 0, "Revoked map permission no longer grants map activity in the same login");
    Console.WriteLine("PASS 04-C recent map approvals: exact scope, UTC boundaries, private fields and same-login revocation");
    var noShowDay = "?from=2026-12-25&through=2026-12-25";
    var noShowStart = midnight.AddDays(6);
    if (!await db.Set<Permission>().AnyAsync(p => p.Key == NoShowRefundWriter.Permission))
        db.Add(new Permission { Key = NoShowRefundWriter.Permission });
    var noShowGrant = Grant(b, null, branchB.Id, NoShowRefundWriter.Permission);
    var noShowOutsideGrant = Grant(b, null, branchA.Id, NoShowRefundWriter.Permission);
    PurchaseCase Resolved(Purchase purchase, ReviewState state, DateTimeOffset when)
    {
        var item = new PurchaseCase { Id = Guid.NewGuid(), PurchaseId = purchase.Id, RequestedById = customer.Id,
            Kind = CaseKind.NoShowRefund, State = state, OpenedUtc = when.AddHours(-1),
            DecidedById = b.Id, ResolvedUtc = when, PrivateReason = "fixture-secret-reason" };
        db.Add(item);
        return item;
    }
    void NoShowAudit(Branch branch, PurchaseCase item, string action, string kind = "PurchaseCase",
        DateTimeOffset? when = null, Guid? actor = null, Guid? correlation = null) =>
        db.Add(new AuditRecord { Id = Guid.NewGuid(), BranchId = branch.Id, TargetId = item.Id,
            CorrelationId = correlation ?? item.Id, ActorId = actor ?? b.Id, TargetKind = kind,
            Action = action, RecordedUtc = when ?? item.ResolvedUtc!.Value, ReasonCode = "fixture-secret-reason" });
    var approved = Resolved(purchaseB, ReviewState.Accepted, noShowStart);
    AddBooking(branchB, seatB, noShowStart.AddMinutes(20), BookingState.NoShow);
    var deniedBooking = db.Bookings.Local.Single(x => x.BranchId == branchB.Id && x.StartsUtc == noShowStart.AddMinutes(20));
    var deniedPurchase = new Purchase { Id = Guid.NewGuid(), BranchId = branchB.Id, BookingId = deniedBooking.Id,
        PayerId = customer.Id, OfferId = purchaseB.OfferId, CommissionScheduleId = purchaseB.CommissionScheduleId,
        Kind = PurchaseKind.PrepaidCredit, NominalRial = 1000, PayableRial = 900,
        DiscountBasisPoints = 1000, PurchasedUtc = noShowStart };
    db.Add(deniedPurchase);
    var rejectedNoShowCase = Resolved(deniedPurchase, ReviewState.Rejected, noShowStart.AddHours(1));
    var siblingCase = Resolved(purchaseB2, ReviewState.Rejected, noShowStart.AddHours(2));
    var outsideCase = Resolved(outside, ReviewState.Accepted, noShowStart.AddHours(3));
    NoShowAudit(branchB, approved, "NoShowRefundApproved");
    NoShowAudit(branchB, approved, "NoShowRefundApproved"); // Duplicate must not produce another item.
    NoShowAudit(branchB, rejectedNoShowCase, "NoShowRefundRejected");
    NoShowAudit(branchB, approved, "NoShowRefundRejected");
    NoShowAudit(branchB, rejectedNoShowCase, "NoShowRefundRejected ");
    NoShowAudit(branchB, approved, "noShowRefundApproved");
    NoShowAudit(branchB, rejectedNoShowCase, "NoShowRefundRejected", "PurchaseCase ");
    NoShowAudit(branchB, approved, "NoShowRefundApproved", when: noShowStart.AddTicks(-1));
    NoShowAudit(branchB, rejectedNoShowCase, "NoShowRefundRejected", actor: owner.Id);
    NoShowAudit(branchB, rejectedNoShowCase, "NoShowRefundRejected", correlation: Guid.NewGuid());
    NoShowAudit(branchA, outsideCase, "NoShowRefundApproved");
    NoShowAudit(branchBSecond, siblingCase, "NoShowRefundRejected");
    NoShowAudit(branchB, siblingCase, "NoShowRefundRejected");
    await db.SaveChangesAsync();
    var noShowActivity = await ReadActivity(managerB, noShowDay);
    Need(noShowActivity.Select(x => x.GetProperty("action").GetString()).SequenceEqual(
            new[] { "noShowRefundRejected", "noShowRefundApproved" }) &&
        noShowActivity.All(x => x.GetProperty("branchName").GetString() == branchB.Name) &&
        noShowActivity[1].GetProperty("recordedUtc").GetDateTimeOffset() == noShowStart &&
        (await ReadActivity(managerB, noShowDay + "&branchId=" + branchBSecond.Id)).Length == 0 &&
        (await ReadActivity(managerA, noShowDay)).Length == 0,
        "No-show activity: exact resolved case, scope intersection, distinct read-only events");
    db.Remove(noShowGrant);
    db.Remove(noShowOutsideGrant);
    await db.SaveChangesAsync();
    Need((await ReadActivity(managerB, noShowDay)).Length == 0, "Revoked no-show permission hides activity in the same login");
    Console.WriteLine("PASS 04-C no-show decisions: exact source, duplicate suppression, private fields, time and revocation");
    var correctionsDay = "?from=2026-12-26&through=2026-12-26";
    var correctionsStart = midnight.AddDays(7);
    if (!await db.Set<Permission>().AnyAsync(p => p.Key == InvoiceIssueWriter.ResolvePermission))
        db.Add(new Permission { Key = InvoiceIssueWriter.ResolvePermission });
    var invoicesGrant = Grant(b, null, branchB.Id, InvoiceIssueWriter.ResolvePermission);
    var invoicesOutside = Grant(b, null, branchA.Id, InvoiceIssueWriter.ResolvePermission);
    async Task<PurchaseInvoice> AddCorrection(Purchase purchase, DateTimeOffset when, bool validChain)
    {
        var max = await db.Set<PurchaseInvoice>().Where(i => i.PurchaseId == purchase.Id)
            .Select(i => (int?)i.Revision).MaxAsync() ?? 0;
        var previous = new PurchaseInvoice { Id = Guid.NewGuid(), PurchaseId = purchase.Id, IssuedById = owner.Id,
            Revision = max + 1, State = validChain ? InvoiceState.Superseded : InvoiceState.Disputed,
            NominalRial = 100000, IssuedUtc = when.AddMinutes(-1), AutoAcceptAtUtc = when.AddHours(1) };
        var current = new PurchaseInvoice { Id = Guid.NewGuid(), PurchaseId = purchase.Id, IssuedById = b.Id,
            Revision = max + 2, State = InvoiceState.Issued, NominalRial = 80000, IssuedUtc = when, AutoAcceptAtUtc = when.AddHours(1) };
        db.AddRange(previous, current);
        return current;
    }
    void CorrectionAudit(Branch branch, PurchaseInvoice invoice, string action = "InvoiceCorrected", string kind = "PurchaseInvoice",
        Guid? actor = null, DateTimeOffset? time = null, Guid? correlation = null) =>
        db.Add(new AuditRecord { Id = Guid.NewGuid(), BranchId = branch.Id, TargetId = invoice.Id, ActorId = actor ?? b.Id,
            CorrelationId = correlation ?? Guid.NewGuid(), RecordedUtc = time ?? invoice.IssuedUtc, Action = action, TargetKind = kind,
            ReasonCode = "fixture-secret-invoice" });
    var exactInvoice = await AddCorrection(purchaseB, correctionsStart, true);
    var outsideInvoice = await AddCorrection(outside, correctionsStart.AddHours(2), true);
    var brokenInvoice = await AddCorrection(deniedPurchase, correctionsStart.AddHours(3), false);
    CorrectionAudit(branchB, exactInvoice);
    CorrectionAudit(branchB, exactInvoice);
    CorrectionAudit(branchA, outsideInvoice);
    CorrectionAudit(branchB, brokenInvoice);
    CorrectionAudit(branchBSecond, exactInvoice);
    CorrectionAudit(branchB, exactInvoice, "InvoiceCorrected ");
    CorrectionAudit(branchB, exactInvoice, kind: "PurchaseInvoice ");
    CorrectionAudit(branchB, exactInvoice, actor: owner.Id);
    CorrectionAudit(branchB, exactInvoice, time: correctionsStart.AddTicks(-1));
    CorrectionAudit(branchB, exactInvoice, correlation: Guid.Empty);
    await db.SaveChangesAsync();
    var invoiceActivity = (await ReadActivity(managerB, correctionsDay)).Single();
    Need(invoiceActivity.GetProperty("action").GetString() == "invoiceCorrected" &&
        invoiceActivity.GetProperty("branchName").GetString() == branchB.Name &&
        invoiceActivity.GetProperty("recordedUtc").GetDateTimeOffset() == correctionsStart &&
        (await ReadActivity(managerA, correctionsDay)).Length == 0 &&
        (await ReadActivity(managerB, correctionsDay + "&branchId=" + branchBSecond.Id)).Length == 0,
        "Invoice correction activity: exact revision, redacted projection, date and permission intersection");
    db.RemoveRange(invoicesGrant, invoicesOutside);
    await db.SaveChangesAsync();
    Need((await ReadActivity(managerB, correctionsDay)).Length == 0, "Invoice permission revocation removes activity from live session");
    Console.WriteLine("PASS 04-C invoice corrections: exact revision chain, privacy, duplicates, branch scope and live permission");
    async Task<JsonElement[]> ReadMarketerComparison(HttpClient actor, string suffix, bool truncated = false)
    {
        var item = (await Read(actor, suffix)).GetProperty("marketerComparison");
        Need(item.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(
                new[] { "assignmentBasis", "introducedDateBasis", "items", "truncated" }) &&
             item.GetProperty("truncated").GetBoolean() == truncated &&
             item.GetProperty("assignmentBasis").GetString() == "currentBranchGrant" &&
             item.GetProperty("introducedDateBasis").GetString() == "branchRegistration",
            "Marketer comparison basis/limit");
        var items = item.GetProperty("items").EnumerateArray().ToArray();
        Need(items.Select((row, i) => row.GetProperty("ordinal").GetInt32() == i+1 &&
            row.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(new[] { "assigned", "introduced", "ordinal" })).All(x => x),
            "Marketer comparison reveals no identifiers or contact information");
        return items;
    }
    static (long, long) Counts(JsonElement row) => (row.GetProperty("introduced").GetInt64(), row.GetProperty("assigned").GetInt64());
    Need((await ReadMarketerComparison(managerB, day)).Select(Counts).SequenceEqual(new[] { (1L, 1L), (0L, 1L) }) &&
         Counts((await ReadMarketerComparison(managerB, day + "&branchId=" + branchB.Id)).Single()) == (1, 1) &&
         Counts((await ReadMarketerComparison(managerB, day + "&branchId=" + branchBSecond.Id)).Single()) == (0, 1),
         "Date-bound introductions, current assignments, duplicate and malformed records");
    Need((await ReadMarketerComparison(managerA, day)).Length == 0 &&
         (await ReadMarketerComparison(managerLimited, day)).Length == 0, "Never count out-of-scope branches or marketer grants");
    Need((await ReadMarketerComparison(managerB, "?from=2026-12-18&through=2026-12-18")).Select(Counts).SequenceEqual(new[] { (1L, 1L), (0L, 1L) }) &&
         (await ReadMarketerComparison(managerB, "?from=2026-12-21&through=2026-12-21")).Select(Counts).SequenceEqual(new[] { (0L, 1L), (0L, 1L) }),
         "Registration midnight and untimed assignment");
    db.Remove(currentAssignment);
    await db.SaveChangesAsync();
    Need((await ReadMarketerComparison(managerB, day)).Select(Counts).SequenceEqual(new[] { (1L, 1L) }),
        "Revoking current assignment takes effect without re-login without erasing historical introductions");
    db.Add(currentAssignment);
    for (var i = 0; i < 50; i++)
    {
        var extra = Fresh();
        db.Add(new KafeUser { Id = extra.Id });
        Grant(extra, null, branchBSecond.Id, "Branch.RegisterMarketer", "Offers.Draft");
    }
    await db.SaveChangesAsync();
    var topMarketers = await ReadMarketerComparison(managerB, day, true);
    Need(topMarketers.Length == 50 && Counts(topMarketers[0]) == (1, 1) &&
         topMarketers.Skip(1).All(row => Counts(row) == (0, 1)) &&
         (await ReadMarketerComparison(managerB, day, true)).Select(Counts).SequenceEqual(topMarketers.Select(Counts)),
         "Stable capped ranking, more than 50 candidates");
    Console.WriteLine("PASS 04-C marketer attribution: historical registration window and explicit current assignments independently scoped/de-duplicated with no identity data");
    var regional = await Read(managerB, day);
    Need(regional.GetProperty("previousFrom").GetString() == "2026-12-18" && regional.GetProperty("previousThrough").GetString() == "2026-12-18", "Prior interval is equal length and adjacent");
    var twoDays = await Read(managerB, "?from=2026-12-20&through=2026-12-21&branchId=" + branchBSecond.Id);
    Need(twoDays.GetProperty("previousFrom").GetString() == "2026-12-18" && twoDays.GetProperty("previousThrough").GetString() == "2026-12-19" &&
        twoDays.GetProperty("branches").EnumerateArray().Single().GetProperty("previousBookingRecords").GetInt32() == 2,
        "Previous counts must use the same branch and exclude the current midnight");
    var floor = await Read(managerA, "?from=1900-01-01&through=1900-01-01");
    Need(floor.GetProperty("previousFrom").ValueKind == JsonValueKind.Null && floor.GetProperty("branches").EnumerateArray().Single().GetProperty("previousBookingRecords").ValueKind == JsonValueKind.Null, "Do not report outside the historical floor");
    Console.WriteLine("PASS 04-C prior period: adjacent equal dates, scoped positive count, historical floor");
    var regionalRows = regional.GetProperty("branches").EnumerateArray().ToArray();
    Need(regionalRows.Length == 2, "Regional report must include exactly both eligible branches");
    AssertReport(await Read(managerB, day + "&branchId=" + branchB.Id), branchB.Id, 1, 0, 0, 0);
    AssertReport(await Read(managerB, day + "&branchId=" + branchBSecond.Id), branchBSecond.Id, 2, 1, 1, 0);
    AssertReport(await Read(managerB, "?from=2026-12-19&through=2026-12-20&branchId=" + branchBSecond.Id), branchBSecond.Id, 3, 1, 1, 1);
    Need(regionalRows.Sum(row => row.GetProperty("bookingRecords").GetInt32()) == 3 &&
        regionalRows.Sum(row => row.GetProperty("arrived").GetInt32()) == 1 &&
        regionalRows.Sum(row => row.GetProperty("cancelled").GetInt32()) == 1 &&
        regionalRows.Sum(row => row.GetProperty("noShow").GetInt32()) == 0,
        "Regional report must reconcile with the branch-filtered reports for the same day");
    var confirmed = regionalRows.Single(row => row.GetProperty("id").GetGuid() == branchB.Id);
    Need(confirmed.GetProperty("confirmed").GetInt32() == 1, "Confirmed booking missing");
    var lifecycle = (await Read(managerB, "?from=2026-12-22&through=2026-12-22&branchId=" + branchBSecond.Id))
        .GetProperty("branches").EnumerateArray().Single();
    Need(lifecycle.GetProperty("bookingRecords").GetInt32() == 3 &&
        new[] { "held", "expired", "transferred" }.All(state => lifecycle.GetProperty(state).GetInt32() == 1),
        "Held, expired and transferred records must be counted separately");
    Console.WriteLine("PASS 04-C full booking states: held, confirmed, arrived, cancelled, no-show, expired and transferred");
    Need(regionalRows.All(row => row.GetProperty("bookingRecords").GetInt32() ==
        new[] { "held", "confirmed", "arrived", "cancelled", "noShow", "expired", "transferred" }
            .Sum(state => row.GetProperty(state).GetInt32())), "Status breakdown must reconcile");
    Console.WriteLine("PASS 04-C regional reconciliation: two eligible branches, branch/date filters and independently seeded counters");
    AssertReport(await Read(managerA, "?from=2026-12-21&through=2026-12-21"), branchA.Id, 0, 0, 0, 0);
    Need((await Read(managerLimited, day)).GetProperty("branches").GetArrayLength() == 0, "Role alone must not grant a report");
    foreach (var invalid in new[] { "", day + "&branchId=" + branchB.Id, day + "&from=2026-12-19",
        "?from=2026-12-20&through=2026-12-19", "?from=2026-11-18&through=2026-12-19" })
        Need((await managerA.GetAsync(path + invalid)).StatusCode == HttpStatusCode.BadRequest, "Date/query validation");
    // More rows than one page: filter by permission before paging and order ties by ID.
    var additional = Enumerable.Range(0, 99).Select(i => new Branch
    {
        Id = Guid.NewGuid(), CityId = cityB.Id, BusinessId = business.Id,
        Name = $"Regional report row {i / 2:D3}"
    }).ToArray();
    db.AddRange(additional);
    db.Add(new Branch { Id = Guid.NewGuid(), CityId = cityA.Id, BusinessId = business.Id, Name = "Aardvark outside scope" });
    await db.SaveChangesAsync();
    var firstPage = await Read(managerB, day);
    var repeatedPage = await Read(managerB, day);
    var expectedPage = await db.Branches.Where(x => x.CityId == cityB.Id)
        .OrderBy(x => x.Name).ThenBy(x => x.Id).Take(100).Select(x => x.Id).ToArrayAsync();
    Need(firstPage.GetProperty("truncated").GetBoolean() && repeatedPage.GetProperty("truncated").GetBoolean(),
        "Regional report pagination must flag omitted eligible rows");
    foreach (var pageResult in new[] { firstPage, repeatedPage })
        Need(pageResult.GetProperty("branches").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).SequenceEqual(expectedPage),
            "Regional report pagination must be bounded, scoped, and stable");
    AssertReport(await Read(managerA, day), branchA.Id, 3, 1, 1, 1);
    using (var file = await managerB.GetAsync(path + export))
    {
        Need(file.IsSuccessStatusCode, "Regional workbook request");
        using var buffer = new MemoryStream(await file.Content.ReadAsByteArrayAsync());
        using var archive = new ZipArchive(buffer, ZipArchiveMode.Read);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var rows = XDocument.Load(sheet).Descendants(ns + "row").ToArray();
        Need(rows.Length == 105 && rows[3].Value == "فقط ۱۰۰ شعبهٔ اولِ محدودهٔ مجاز" &&
            rows.Skip(5).Select(r => r.Elements(ns + "c").First().Value)
                .SequenceEqual(firstPage.GetProperty("branches").EnumerateArray().Select(r => r.GetProperty("name").GetString())),
            "Workbook truncation, branch scope and order match JSON");
    }
    Console.WriteLine("PASS 04-C regional report pagination and workbook: 100/101 eligible branches, stable tied names, unrelated branches excluded");
    foreach (var branch in additional)
    {
        AddBooking(branch, AddSeat(branch), midnight.AddHours(7), BookingState.Confirmed);
        Post(AddFinancialOrder(branch), midnight.AddHours(8), wallet.Id, prepaid.Id, 10, "checkout:initial:");
    }
    await db.SaveChangesAsync();
    using(var response = await managerB.GetAsync(finance + day))
    {
        Need(response.IsSuccessStatusCode, "Large branch ranking request");
        var sales = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sales");
        var ranks = sales.GetProperty("branches").EnumerateArray().ToArray();
        var tied = await db.Branches.Where(x => x.CityId == cityB.Id && x.Id != branchB.Id && x.Id != branchBSecond.Id)
            .OrderBy(x => x.Name).ThenBy(x => x.Id).Take(98).Select(x => x.Id).ToArrayAsync();
        Need(sales.GetProperty("branchesTruncated").GetBoolean() && ranks.Select(x => x.GetProperty("id").GetGuid())
            .SequenceEqual(new[]{branchB.Id, branchBSecond.Id}.Concat(tied)), "Bounded and stable sales ranks");
        Need(sales.GetProperty("grossRial").GetString() == "2502805" &&
            sales.GetProperty("transactions").GetInt64() == 102 &&
            ranks.Sum(x => x.GetProperty("transactions").GetInt64()) == 101, "Full totals include the omitted branch");
    }
    Console.WriteLine("PASS 04-C sales ranking: stable 100-of-101, totals include omitted branches");
    Need((await managerA.PostAsJsonAsync(area+"/signout",new {})).StatusCode == HttpStatusCode.NoContent, "Sign out");
    Need((await managerA.GetAsync(path + day)).StatusCode == HttpStatusCode.Unauthorized, "Sign-out removes report access");
    Console.WriteLine("PASS 04-C normal test host: real manager sessions, branch/city grant and role isolation, bounded dates, empty totals, local midnight boundaries, no private or invented financial fields, sign-out");

    ScopedRoleAssignment Grant(Actor actor, Guid? city, Guid? branch, params string[] permissions)
    {
        var role = new IdentityRole<Guid> { Id = Guid.NewGuid() };
        var assignment = new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = actor.Id, RoleId = role.Id, CityId = city, BranchId = branch };
        db.AddRange(role, assignment);
        foreach (var p in permissions) db.Add(new RolePermission { RoleId = role.Id, PermissionKey = p });
        return assignment;
    }

    SeatResource AddSeat(Branch branch)
    {
        var seat = new SeatResource { Id = Guid.NewGuid(), BranchId = branch.Id, Label = "Report seat", Seats = 2,
            OnlineSeats = 2, DefaultVisitMinutes = 30 };
        db.Add(seat);
        return seat;
    }

    void AddBooking(Branch branch, SeatResource seat, DateTimeOffset starts, BookingState state) =>
        db.Add(new Booking { Id = Guid.NewGuid(), BranchId = branch.Id, SeatResourceId = seat.Id, CustomerId = customer.Id,
            PartySize = 2, StartsUtc = starts, VisitEndsUtc = starts.AddMinutes(30), BlocksUntilUtc = starts.AddMinutes(30),
            State = state, HoldExpiresUtc = state == BookingState.Held ? starts.AddMinutes(-5) : null });
}
finally
{
    // This context uses only the random fixture name which was verified absent before migration.
    await db.Database.EnsureDeletedAsync();
}

static Actor Fresh() => new(Guid.NewGuid(), Guid.NewGuid().ToString("N").ToUpperInvariant(),
    Convert.ToHexString(RandomNumberGenerator.GetBytes(24)), RandomNumberGenerator.GetBytes(20));
static HttpClient Client(ReportFactory factory)
{
    var client = factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = true
    });
    client.DefaultRequestHeaders.Add("Origin", "https://localhost");
    return client;
}
static async Task SignIn(HttpClient client, string path, Actor actor)
{
    Span<byte> data = stackalloc byte[8];
    BinaryPrimitives.WriteInt64BigEndian(data, DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30);
    var digest = HMACSHA1.HashData(actor.Key,data);
    var index = digest[^1]&15;
    var code = ((BinaryPrimitives.ReadUInt32BigEndian(digest.AsSpan(index,4)) & 0x7fffffffu)%1_000_000)
        .ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    CryptographicOperations.ZeroMemory(digest);
    Need((await client.PostAsJsonAsync(path+"/signin",new { actor.Login, actor.Password, code })).StatusCode == HttpStatusCode.NoContent, "Synthetic sign in");
}
static async Task<JsonElement> Read(HttpClient client, string query)
{
    using var response = await client.GetAsync("/ui13/organization/manager/reports"+query);
    Need(response.StatusCode == HttpStatusCode.OK, "Report returned "+response.StatusCode);
    Need(response.Headers.CacheControl is {NoStore:true,Private:true}, "Report unexpectedly cacheable");
    return await response.Content.ReadFromJsonAsync<JsonElement>();
}
static void AssertReport(JsonElement report, Guid id, int total, int arrived, int cancelled, int noShow)
{
    Need(report.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(
        new[] { "branches", "from", "marketerComparison", "previousFrom", "previousThrough", "profitStatus", "recentActivity", "through", "timeZone", "truncated" }), "Unexpected top-level fields");
    Need(report.GetProperty("profitStatus").GetString() == "notCalculated" &&
        report.GetProperty("timeZone").GetString() == "Asia/Tehran" && !report.GetProperty("truncated").GetBoolean(), "Report metadata");
    var branch = report.GetProperty("branches").EnumerateArray().Single();
    Need(branch.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(
        new[] { "arrived", "bookingRecords", "cancelled", "confirmed", "expired", "held", "id", "name", "noShow", "previousBookingRecords", "transferred" }), "Unexpected branch fields");
    Need(branch.GetProperty("id").GetGuid() == id && branch.GetProperty("bookingRecords").GetInt32() == total &&
        branch.GetProperty("arrived").GetInt32() == arrived && branch.GetProperty("cancelled").GetInt32() == cancelled &&
        branch.GetProperty("noShow").GetInt32() == noShow, "Wrong branch or counters");
}
static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed record Actor(Guid Id, string Login, string Password, byte[] Key);
sealed class ReportFactory(string connection, IDataProtectionProvider protector) : WebApplicationFactory<GoogleMapMarketGate>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production").UseContentRoot(Path.GetFullPath("src/Kafe2.Web"));
        builder.ConfigureLogging(l => l.ClearProviders());
        builder.ConfigureServices(s =>
        {
            s.AddDbContext<KafeDbContext>(o => o.UseSqlServer(connection));
            s.AddSingleton(protector);
            s.AddSingleton(TimeProvider.System);
            s.AddScoped<IPasswordHasher<KafeUser>, PasswordHasher<KafeUser>>();
            s.AddScoped<OrganizationSessions>();
        });
    }
}
