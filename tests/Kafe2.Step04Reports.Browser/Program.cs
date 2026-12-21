using System.Buffers.Binary;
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
if (args.Length != 2 || args[0] != "--output")
    throw new ArgumentException("Usage: from repository root, specify --output artifacts/<new-name>.");
var root = Path.GetFullPath(".");
var project = Path.Combine(root, "tests", "Kafe2.Step04Reports.Browser");
var script = Path.Combine(project, "report-browser.cjs");
if (!File.Exists(Path.Combine(root, "Kafe2.sln")) || !File.Exists(script))
    throw new ArgumentException("Run the suite from the repository root.");
if (!File.Exists(Path.Combine(project, "node_modules", "playwright-core", "package.json")))
    throw new InvalidOperationException("Run npm ci in tests/Kafe2.Step04Reports.Browser first.");
var artifacts = Path.GetFullPath("artifacts");
var output = Path.GetFullPath(args[1]);
if (!output.StartsWith(artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
    !string.Equals(Path.GetDirectoryName(output), artifacts, StringComparison.OrdinalIgnoreCase) ||
    Directory.Exists(output) || File.Exists(output))
    throw new ArgumentException("Choose a new immediate child directory under repository artifacts.");
Directory.CreateDirectory(output);
var files = new[] {
    "src/Kafe2.Web/Ui13ManagerReports.cs", "src/Kafe2.Web/Ui13ManagerFinance.cs", "src/Kafe2.Web/Ui13CustomerGrowthReport.cs",
    "src/Kafe2.Web/wwwroot/ui13-organization.html", "src/Kafe2.Web/wwwroot/ui13-organization.js",
    "src/Kafe2.Infrastructure/Persistence/CustomerSessions.cs",
    "tests/Kafe2.Step04Reports.Browser/Program.cs", "tests/Kafe2.Step04Reports.Browser/CustomerRouteHost.cs",
    "tests/Kafe2.Step04Reports.Browser/report-browser.cjs", "tests/Kafe2.Step04Reports.Browser/package-lock.json",
    "tests/Kafe2.Step04Reports.Browser/Kafe2.Step04Reports.Browser.csproj"
};
var hashesOnDisk = files.Select(file =>
{
    using var input = File.OpenRead(Path.Combine(root, file));
    return Convert.ToHexString(SHA256.HashData(input)) + "  " + file;
}).ToArray();
File.WriteAllLines(Path.Combine(output, "source-sha256.txt"), hashesOnDisk);
var name = "Kafe2_Demo_" + Guid.NewGuid().ToString("N")[..12];
var connection = $@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;Encrypt=true";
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
    foreach (var permission in new[] { "Branch.Admission", "Branch.RegisterMarketer", "Reports.Branch", "Reports.Finance", "Offers.Draft", "Offers.Review", "Commission.Configure", "Branch.MapApprove", NoShowRefundWriter.Permission, InvoiceIssueWriter.ResolvePermission, "Roles.AssignMarketer" })
        if (!await db.Set<Permission>().AnyAsync(p => p.Key == permission)) db.Add(new Permission { Key = permission });
    Grant(a, cityA.Id, null, "Branch.Admission");
    Grant(a, null, branchA.Id, "Reports.Branch");
    Grant(b, cityB.Id, null, "Branch.Admission", "Reports.Branch", "Reports.Finance");
    Grant(b, null, branchB.Id, "Offers.Review", "Branch.MapApprove", NoShowRefundWriter.Permission, InvoiceIssueWriter.ResolvePermission);
    Grant(limited, cityA.Id, null, "Branch.Admission");
    Grant(marketer, cityA.Id, null, "Branch.RegisterMarketer", "Reports.Branch");
    var seatA = AddSeat(branchA); var seatB = AddSeat(branchB);
    var midnight = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.FromMinutes(210)).ToUniversalTime();
    AddBooking(branchA, seatA, midnight.AddMinutes(-1), BookingState.Confirmed);
    AddBooking(branchA, seatA, midnight, BookingState.Arrived);
    AddBooking(branchA, seatA, midnight.AddHours(1), BookingState.Cancelled);
    AddBooking(branchA, seatA, midnight.AddHours(23), BookingState.NoShow);
    AddBooking(branchA, seatA, midnight.AddDays(1), BookingState.Confirmed);
    AddBooking(branchB, seatB, midnight.AddHours(3), BookingState.Confirmed);
    var seatB2 = AddSeat(branchBSecond);
    AddBooking(branchBSecond, seatB2, midnight.AddHours(2), BookingState.Arrived);
    AddBooking(branchBSecond, seatB2, midnight.AddHours(4), BookingState.Cancelled);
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
    var correctedInvoice = Guid.NewGuid();
    Grant(b, null, branchB.Id, "Roles.AssignMarketer");
    var grantCorrelation = Guid.NewGuid();
    void Delegation(Branch target, string action, string reason, Guid correlation, DateTimeOffset when) =>
        db.Add(new AuditRecord { Id = Guid.NewGuid(), BranchId = target.Id, ActorId = b.Id, TargetId = marketer.Id,
            TargetKind = "Ui13MarketerDelegation", CorrelationId = correlation, RecordedUtc = when,
            Action = action, ReasonCode = reason });
    var delegationDay = midnight.AddDays(2);
    Delegation(branchB, "Ui13MarketerDelegationGranted", "Offers.Draft", grantCorrelation, delegationDay);
    Delegation(branchB, "Ui13MarketerDelegationGranted", "Offers.Draft", grantCorrelation, delegationDay);
    Delegation(branchB, "Ui13MarketerDelegationRevoked", "Offers.Draft", Guid.NewGuid(), delegationDay.AddMinutes(1));
    Delegation(branchB, "Ui13MarketerDelegationGranted", "Offers.Draft ", Guid.NewGuid(), delegationDay);
    Delegation(branchB, "Ui13MarketerDelegationRevoked ", "Offers.Draft", Guid.NewGuid(), delegationDay);
    Delegation(branchBSecond, "Ui13MarketerDelegationGranted", "Offers.Draft", Guid.NewGuid(), delegationDay);
    Delegation(branchA, "Ui13MarketerDelegationGranted", "Offers.Draft", Guid.NewGuid(), delegationDay);
    db.Add(new AuditRecord { Id = Guid.NewGuid(), BranchId = branchB.Id, ActorId = b.Id, TargetId = correctedInvoice,
        TargetKind = "PurchaseInvoice", CorrelationId = Guid.NewGuid(), RecordedUtc = midnight.AddDays(2),
        Action = "InvoiceCorrected", ReasonCode = "fixture-secret-invoice" });
    db.AddRange(new PurchaseInvoice { Id = Guid.NewGuid(), PurchaseId = purchaseB.Id, IssuedById = owner.Id,
        NominalRial = 777000, Revision = 1, State = InvoiceState.Superseded, IssuedUtc = midnight.AddHours(4),
        AutoAcceptAtUtc = midnight.AddHours(5) },
        new PurchaseInvoice { Id = correctedInvoice, PurchaseId = purchaseB.Id, IssuedById = b.Id,
        NominalRial = 777000, Revision = 2, State = InvoiceState.Accepted, IssuedUtc = midnight.AddDays(2),
        AutoAcceptAtUtc = midnight.AddDays(2).AddHours(1), FinalizedAtUtc = midnight.AddDays(2) });
    Post(purchaseB, midnight.AddMinutes(-1), prepaid.Id, revenue.Id, 35_000);
    Post(purchaseB, midnight, prepaid.Id, revenue.Id, 80_000);
    Post(purchaseB, midnight.AddDays(1), revenue.Id, prepaid.Id, 20_000);
    // Separate period: five rials must render as negative half a toman, not zero.
    Post(purchaseB, midnight.AddDays(-9), revenue.Id, prepaid.Id, 5);
    Post(purchaseB, midnight.AddTicks(-1), wallet.Id, prepaid.Id, 2501, "checkout:increase:");
    Post(purchaseB, midnight.AddTicks(-1), wallet.Id, prepaid.Id, 9999, "checkout:increase-late:");
    Post(purchaseB, midnight, wallet.Id, prepaid.Id, 12_345, "checkout:initial:");
    Post(purchaseB, midnight.AddMinutes(40), wallet.Id, prepaid.Id, 56, "checkout:increase:");
    Post(purchaseB, midnight.AddMinutes(44), prepaid.Id, wallet.Id, 99_999, "checkout:initial:");
    Post(AddFinancialOrder(branchBSecond), midnight.AddHours(13), wallet.Id, prepaid.Id, 1000, "checkout:initial:");
    var purchaseA = AddFinancialOrder(branchA);
    Post(purchaseA, midnight.AddTicks(-1), wallet.Id, prepaid.Id, 55555, "checkout:initial:");
    Post(purchaseA, midnight, wallet.Id, prepaid.Id, 1234567, "checkout:initial:");
    var gatewayPayment = new PurchasePayment { Id = Guid.NewGuid(), PurchaseId = purchaseB.Id,
        RequestedById = customer.Id, RequestKey = Guid.NewGuid(), NominalRial = 1000, GatewayRial = 1000, TotalRial = 1000,
        State = PaymentState.Received };
    db.Add(gatewayPayment);
    foreach(var state in new[] { PaymentState.Received,PaymentState.Uncertain })
        db.Add(new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = gatewayPayment.Id, ProviderCode = "synthetic",
            RequestReference = Guid.NewGuid().ToString("N"), StartedUtc = midnight, State = state });
    foreach(var (branch,action,when) in new[] { (branchA,"RejectBusiness",midnight), (branchB,"ApproveBusiness",midnight),
        (branchBSecond,"SuspendBranch",midnight.AddHours(19)), (branchB,"ApproveBusiness",midnight.AddTicks(-1)),
        (branchBSecond,"Unrecognized",midnight.AddHours(20)), (branchBSecond,"ResumeBranch",midnight.AddDays(1)),
        (branchB,"ApproveMap",midnight.AddHours(6)), (branchBSecond,"ApproveMap",midnight.AddHours(8)),
        (branchA,"ApproveMap",midnight.AddHours(8)) })
        db.Add(new AuditRecord { Id=Guid.NewGuid(), ActorId=owner.Id, BranchId=branch.Id, TargetId=branch.Id,
            TargetKind="Branch", Action=action, CorrelationId=Guid.NewGuid(), ReasonCode="fixture-private", RecordedUtc=when });
    foreach (var (branch, offer, action, when) in new[] {
        (branchB, purchaseB.OfferId, "OfferRejected", midnight.AddHours(5)),
        (branchB, purchaseB.OfferId, "OfferStopped", midnight.AddHours(7)),
        (branchA, purchaseA.OfferId, "OfferStopped", midnight.AddHours(8)),
        (branchBSecond, purchaseB.OfferId, "OfferStopped", midnight.AddHours(9)) })
        db.Add(new AuditRecord { Id=Guid.NewGuid(), ActorId=owner.Id, BranchId=branch.Id, TargetId=offer,
            TargetKind="BranchOffer", Action=action, CorrelationId=Guid.NewGuid(), ReasonCode="fixture-private", RecordedUtc=when });
    foreach (var (purchase, result) in new[] { (purchaseB, ReviewState.Accepted), (purchaseA, ReviewState.Rejected) })
    {
        var reviewId = Guid.NewGuid();
        var closed = midnight.AddHours(11);
        db.Add(new PurchaseCase { Id = reviewId, PurchaseId = purchase.Id, RequestedById = customer.Id,
            Kind = CaseKind.NoShowRefund, State = result, OpenedUtc = closed.AddMinutes(-20),
            DecidedById = b.Id, ResolvedUtc = closed, PrivateReason = "fixture-secret-reason" });
        db.Add(new AuditRecord { Id = Guid.NewGuid(), BranchId = purchase.BranchId, ActorId = b.Id,
            TargetKind = "PurchaseCase", TargetId = reviewId, CorrelationId = reviewId,
            RecordedUtc = closed, Action = result == ReviewState.Accepted ? "NoShowRefundApproved" : "NoShowRefundRejected",
            ReasonCode = "fixture-secret-reason" });
    }
    business.RecruitedById = marketer.Id;
    var recipient = Fresh();
    db.Add(new KafeUser { Id = recipient.Id, UserName = "fixture-hidden-marketer", Email = "hidden@sample.invalid" });
    Grant(marketer, cityB.Id, null, "Branch.RegisterMarketer");
    Grant(marketer, null, branchB.Id, "Offers.Draft", "Commission.Configure");
    Grant(recipient, null, branchBSecond.Id, "Branch.RegisterMarketer", "Offers.Draft");
    foreach (var (branch, actor, date) in new[] { (branchB, marketer.Id, midnight.AddMinutes(1)), (branchB, marketer.Id, midnight.AddMinutes(2)),
        (branchBSecond, marketer.Id, midnight.AddTicks(-1)), (cityASibling, marketer.Id, midnight),
        (branchBSecond, recipient.Id, midnight.AddHours(1)) })
        db.Add(new AuditRecord { Id=Guid.NewGuid(), ActorId=actor, BranchId=branch.Id, TargetId=branch.Id,
            TargetKind="Branch", Action="BranchRegistered", CorrelationId=Guid.NewGuid(), ReasonCode="fixture-hidden-reason", RecordedUtc=date });
    if (!await db.Set<Permission>().AnyAsync(p => p.Key == "Reports.CustomerGrowth"))
        db.Add(new Permission { Key = "Reports.CustomerGrowth" });
    Grant(b, null, null, "Reports.CustomerGrowth");
    Grant(a, cityA.Id, null, "Reports.CustomerGrowth");
    var previousAccount = Guid.NewGuid();
    var accountToday = Guid.NewGuid();
    foreach (var (target, date) in new[] { (previousAccount, midnight.AddTicks(-1)), (previousAccount, midnight.AddMinutes(2)),
        (accountToday, midnight), (accountToday, midnight.AddHours(1)), (Guid.NewGuid(), midnight.AddHours(23)) })
        db.Add(new AuditRecord { Id=Guid.NewGuid(), TargetId=target, CorrelationId=Guid.NewGuid(),
            TargetKind=CustomerSessions.RegistrationAuditKind, Action=CustomerSessions.RegistrationAuditAction, RecordedUtc=date });
    var obligation = new LedgerDocument { Id = Guid.NewGuid(), PurchaseId = purchaseB.Id,
        EventKey = "fixture:settlement-browser:" + Guid.NewGuid().ToString("N"), CreatedUtc = midnight };
    db.AddRange(obligation, new SettlementRequest { Id = Guid.NewGuid(), PurchaseId = purchaseB.Id,
        ObligationDocumentId = obligation.Id, EligibleUtc = midnight, AmountRial = 1000, State = SettlementState.Queued,
        IdempotencyKey = Guid.NewGuid().ToString("N") });
    await db.SaveChangesAsync();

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
            NominalRial = 2_000_000, PayableRial = 1_800_000, DiscountBasisPoints = 1000, PurchasedUtc = midnight.AddHours(3) };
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


    await using var app = new CustomerRouteHost(connection, provider, Path.Combine(root, "src", "Kafe2.Web"));
    foreach(var (actor, scope) in new[]{(a,"A"),(b,"B")})
    {
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = true });
        client.DefaultRequestHeaders.Add("Origin","https://localhost");
        await BrowserRun(client,actor,scope,script,output);
    }
    void Grant(Actor actor, Guid? city, Guid? branch, params string[] permissions)
    {
        var role = new IdentityRole<Guid> { Id = Guid.NewGuid() };
        db.AddRange(role, new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = actor.Id, RoleId = role.Id, CityId = city, BranchId = branch });
        foreach (var p in permissions) db.Add(new RolePermission { RoleId = role.Id, PermissionKey = p });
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
            State = state });
}
finally
{
    // This context uses only the random fixture name which was verified absent before migration.
    await db.Database.EnsureDeletedAsync();
    Need(!await db.Database.CanConnectAsync(),"Cleanup failed");
    Console.WriteLine("Disposable LocalDB removed.");
}

static async Task BrowserRun(HttpClient client,Actor actor,string scope,string script,string output)
{
    using var process=new System.Diagnostics.Process{StartInfo=new("node")
    {RedirectStandardInput=true,RedirectStandardOutput=true,UseShellExecute=false,CreateNoWindow=true}};
    var counter = new byte[8];
    BinaryPrimitives.WriteInt64BigEndian(counter,DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30);
    var digest=HMACSHA1.HashData(actor.Key,counter);
    var i=digest[^1]&15;
    var code=((BinaryPrimitives.ReadUInt32BigEndian(digest.AsSpan(i,4))&0x7fffffffu)%1_000_000)
        .ToString("D6",System.Globalization.CultureInfo.InvariantCulture);
    CryptographicOperations.ZeroMemory(digest);
    process.StartInfo.ArgumentList.Add(script);
    process.StartInfo.ArgumentList.Add(output);
    process.Start();
    using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(90));
    try
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{login=actor.Login,password=actor.Password,code,scope}));
        while(await process.StandardOutput.ReadLineAsync(limit.Token) is {} line)
        {
            using var request=JsonDocument.Parse(line);
            var q=request.RootElement;
            var url=q.GetProperty("path").GetString()!;
            if(!url.StartsWith('/')||url.Contains("//")||url.Contains('\\'))throw new InvalidDataException();
            var method=q.GetProperty("method").GetString();
            if (method is not ("GET" or "POST" or "PUT" or "DELETE")) throw new InvalidDataException();
            if ((method is "PUT" or "DELETE") && url != "/ui13/organization/manager/reports/layout") throw new InvalidDataException();
            using var message = new HttpRequestMessage(new HttpMethod(method), url);
            if (q.GetProperty("body").ValueKind == JsonValueKind.String)
                message.Content = new StringContent(q.GetProperty("body").GetString()!, System.Text.Encoding.UTF8,"application/json");
            if (q.TryGetProperty("ifMatch", out var revision) && revision.ValueKind == JsonValueKind.String)
                message.Headers.TryAddWithoutValidation("If-Match", revision.GetString());
            using var response = await client.SendAsync(message,limit.Token);
            var result=new { status=(int)response.StatusCode,type=response.Content.Headers.ContentType?.ToString(),
                csp=response.Headers.TryGetValues("Content-Security-Policy",out var c)?c.First():null,
                attachment=response.Content.Headers.ContentDisposition?.ToString(),
                etag=response.Headers.ETag?.ToString(),
                body=Convert.ToBase64String(await response.Content.ReadAsByteArrayAsync(limit.Token)) };
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(result));
        }
        await process.WaitForExitAsync(limit.Token);
        if(process.ExitCode!=0) throw new InvalidOperationException("Chrome test failed: "+scope);
    }
    finally{if(!process.HasExited)process.Kill(entireProcessTree:true);}
}
static Actor Fresh() => new(Guid.NewGuid(), Guid.NewGuid().ToString("N").ToUpperInvariant(),
    Convert.ToHexString(RandomNumberGenerator.GetBytes(24)), RandomNumberGenerator.GetBytes(20));
static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed record Actor(Guid Id, string Login, string Password, byte[] Key);

