using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Kafe2.Application.Auth;
using Kafe2.Application.Finance;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using QRCoder;

internal static class DiscoverySandboxFlow
{
    private const string DemoMobile = "+989000000001";
    private const string OtherDemoMobile = "+989000000004";
    private static string? FixtureMobile(int? alias) => (alias ?? 1) switch { 1 => DemoMobile, 2 => OtherDemoMobile, _ => null };
    private const string SessionCookie = "kafe2-preview-session";

    internal static void Map(WebApplication app,bool integratedPrivate=false)
    {
        var visitHasher = new VisitCredentialHasher(RandomNumberGenerator.GetBytes(32));
        OrganizationSandboxPortal.Map(app, visitHasher);
        GrowthSandboxUi.MapPreviewAssets(app);
        // A dedicated staff process cannot create customer sessions through the preview routes.
        if (Kafe2.Web.LocalMarketerGate.AnyRestriction(Environment.GetEnvironmentVariable)) return;
        var cookie = SessionCookie + "-" + RandomNumberGenerator.GetHexString(12);
        var sender = new CodeInbox();
        var authClock = TimeProvider.System;
        var purchaseClock = SandboxElapsedClock.Instance;
        var otpKey = RandomNumberGenerator.GetBytes(32);
        var identityKey = RandomNumberGenerator.GetBytes(32);
        var transferKey = RandomNumberGenerator.GetBytes(32);
        CustomerSessions Sessions(KafeDbContext db) => new(db, authClock, new CustomerOtpCodes(db, authClock, sender, otpKey), identityKey);
        Task<CustomerSessionPrincipal?> Principal(KafeDbContext db, HttpContext http, CancellationToken ct) => Sessions(db).AuthenticateAsync(http.Request.Cookies[cookie], ct);
        if(integratedPrivate)
            Kafe2.Web.Api.RestaurantPrivateV1.MapPreview(app,enableOwnerModelSettings:true, useExistingCatalog:true,
                webSession:(http,db)=>http.Request.Cookies[cookie],
                webSessions:Sessions);
        var group = app.MapGroup("/api/discovery/preview");
        group.AddEndpointFilter(async (execution, next) =>
        {
            var http = execution.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (!HttpMethods.IsGet(http.Request.Method) &&
                !StringComparer.Ordinal.Equals(http.Request.Headers.Origin.ToString(), $"http://{http.Request.Host.Value}"))
                return Results.StatusCode(403);
            return await next(execution);
        });

        if (GrowthSandboxUi.Enabled)
            group.MapGet("/growth-v2", async (KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var principal = await Principal(db, http, ct);
                return principal is null ? Results.Unauthorized() : await GrowthSandboxUi.Customer(db, principal.CustomerId, ct);
            });
        if (GrowthSandboxUi.Enabled)
            group.MapGet("/growth-v2/venue/{branchId:guid}", (Guid branchId, KafeDbContext db, CancellationToken ct) =>
                GrowthSandboxUi.Venue(db, branchId, ct));
        if (GrowthSandboxUi.Enabled)
            group.MapPost("/growth-v2/notice", async (GrowthSandboxUi.NoticeChoice input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Principal(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Notice(db, actor.CustomerId, input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            group.MapPost("/growth-v2/invite", async (GrowthSandboxUi.InviteAction input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Principal(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Invite(db, actor.CustomerId, input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            group.MapPost("/growth-v2/chat", async (GrowthSandboxUi.SupportInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Principal(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Chat(db, actor.CustomerId, null, input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            group.MapPost("/growth-v2/quote", async (GrowthSandboxUi.QuoteInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Principal(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Quote(db, actor.CustomerId, input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            group.MapPost("/growth-v2/coupon-hold", async (GrowthSandboxUi.CouponHoldInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                if(!GrowthSandboxUi.SponsoredFixtureEnabled)return Results.NotFound();
                var actor = await Principal(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.HoldCoupon(db, actor.CustomerId, input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            group.MapGet("/growth-v2/coupon-hold/{purchase:guid}", async (Guid purchase, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                if(!GrowthSandboxUi.SponsoredFixtureEnabled)return Results.NotFound();
                var actor = await Principal(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.CouponHoldStatus(db, actor.CustomerId, purchase, ct);
            });
        if (GrowthSandboxUi.Enabled)
            group.MapPost("/growth-v2/coupon-hold/{purchase:guid}/simulate/{action}", async
                (Guid purchase, string action, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                if(!GrowthSandboxUi.SponsoredFixtureEnabled)return Results.NotFound();
                var actor = await Principal(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.SimulateCouponAction(db, actor.CustomerId, purchase, action, ct);
            });
        if (GrowthSandboxUi.Enabled)
            group.MapPost("/growth-v2/preferences", async (GrowthSandboxUi.PreferencesInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Principal(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Preferences(db, actor.CustomerId, input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            group.MapPost("/growth-v2/birthday", async (GrowthSandboxUi.BirthdayInput input, KafeDbContext db, HttpContext http, CancellationToken ct) =>
            {
                var actor = await Principal(db, http, ct);
                return actor is null ? Results.Unauthorized() : await GrowthSandboxUi.Birthday(db, actor.CustomerId, input, ct);
            });
        if (GrowthSandboxUi.Enabled)
            group.MapGet("/growth-v2/venue/{branchId:guid}/media/{asset:guid}", (Guid branchId, Guid asset, KafeDbContext db, CancellationToken ct) =>
                GrowthSandboxUi.VenueImage(db, branchId, asset, ct));
        group.MapPost("/challenge", async (AccountChoice form, KafeDbContext db, CancellationToken ct) =>
        {
            var mobile = FixtureMobile(form.Account);
            if (mobile is null) return Results.BadRequest();
            var issue = await new CustomerOtpCodes(db, authClock, sender, otpKey).IssueAsync(mobile, ct);
            if (issue.ChallengeId is not { } challenge || !sender.ReadOnce(challenge, out var sampleCode))
                return Results.Json(new { message = "دریافت کد فعلاً ممکن نیست؛ کمی بعد دوباره امتحان کنید." }, statusCode: 429);
            return Results.Ok(new { challenge, sampleCode, account = form.Account ?? 1 });
        });
        group.MapPost("/signin", async (SignIn form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var service = Sessions(db);
            var mobile = FixtureMobile(form.Account);
            if (mobile is null) return Results.BadRequest();
            var outcome = await service.SignInAsync(form.Challenge, mobile, form.Code, ct);
            if (outcome.Outcome != CustomerSessionOutcome.Issued || outcome.BearerToken is null)
                return Results.BadRequest(new { message = "کد معتبر نیست یا زمانش گذشته است." });
            // Loopback HTTP only. Real deployment requires HTTPS and an approved protected identity namespace.
            var signed = await service.AuthenticateAsync(outcome.BearerToken, ct);
            if (signed is null) return Results.Unauthorized();
            if ((form.Account ?? 1) == 1) GrowthSandboxUi.RememberNotificationFixture(db, signed.CustomerId);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                IF NOT EXISTS (SELECT 1 FROM dbo.LedgerAccounts WITH (UPDLOCK,HOLDLOCK)
                    WHERE Kind={(int)LedgerAccountKind.CustomerWallet} AND CustomerId={signed.CustomerId})
                INSERT dbo.LedgerAccounts (Id, Kind, CustomerId) VALUES ({Guid.NewGuid()},{(int)LedgerAccountKind.CustomerWallet},{signed.CustomerId});
                """, ct);
            var label = string.IsNullOrWhiteSpace(form.DeviceLabel) ? "مرورگر نمونه" : form.DeviceLabel.Trim();
            if (label.Length > 80 || label.Any(char.IsControl)) label = "مرورگر نمونه";
            var tokenHash = TokenDigest(outcome.BearerToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.CustomerSessionLabels(SessionId,Label)
                SELECT Id,{label} FROM dbo.CustomerSessions WHERE TokenHash={tokenHash} AND UserId={signed.CustomerId}
                """, ct);
            await service.RevokeAsync(http.Request.Cookies[cookie], ct);
            http.Response.Cookies.Append(cookie, outcome.BearerToken, new CookieOptions
            {
                HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = false,
                Path = integratedPrivate ? "/api" : "/api/discovery/preview", MaxAge = TimeSpan.FromMinutes(90)
            });
            return Results.Ok(new { signedIn = true });
        });
        group.MapGet("/session", async (KafeDbContext db, HttpContext http, CancellationToken ct) =>
            Results.Ok(new { signedIn = await Sessions(db).AuthenticateAsync(http.Request.Cookies[cookie], ct) is not null }));
        group.MapPost("/logout", async (KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            await Sessions(db).RevokeAsync(http.Request.Cookies[cookie], ct);
            http.Response.Cookies.Delete(cookie, new CookieOptions { Path = integratedPrivate ? "/api" : "/api/discovery/preview" });
            return Results.Ok(new { signedIn = false });
        });
        group.MapGet("/profile", async (KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var uid = principal.CustomerId;
            var digest = TokenDigest(http.Request.Cookies[cookie]!);
            var name = await db.Database.SqlQuery<string>($"SELECT DisplayName AS [Value] FROM dbo.CustomerProfileNames WHERE UserId={uid}")
                .SingleOrDefaultAsync(ct);
            var devices = await db.Database.SqlQuery<DeviceSummary>($"""
                SELECT s.Id, COALESCE(l.Label,N'مرورگر نمونه') AS Label, s.IssuedUtc, s.ExpiresUtc,
                    CAST(CASE WHEN s.TokenHash={digest} THEN 1 ELSE 0 END AS bit) AS [Current]
                FROM dbo.CustomerSessions AS s LEFT JOIN dbo.CustomerSessionLabels AS l ON l.SessionId=s.Id
                WHERE s.UserId={uid} AND s.RevokedUtc IS NULL AND s.ExpiresUtc>{authClock.GetUtcNow()}
                """).OrderByDescending(s => s.IssuedUtc).Take(20).ToListAsync(ct);
            return Results.Ok(new { preview = true, displayName = name, devices });
        });
        group.MapPost("/profile", async (ProfileRequest form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var display = form.DisplayName?.Trim();
            if (display is not { Length: >=2 and <=80 } || display.Any(char.IsControl))
                return Results.BadRequest(new { message = "یک نام نمونهٔ کوتاه وارد کنید." });
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var uid = principal.CustomerId;var now = authClock.GetUtcNow();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                IF EXISTS(SELECT 1 FROM dbo.CustomerProfileNames WITH(UPDLOCK,HOLDLOCK) WHERE UserId={uid})
                    UPDATE dbo.CustomerProfileNames SET DisplayName={display},UpdatedUtc={now} WHERE UserId={uid};
                ELSE INSERT dbo.CustomerProfileNames (UserId,DisplayName,UpdatedUtc) VALUES ({uid},{display},{now});
                """,ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { saved = true });
        });
        group.MapPost("/session-revoke", async (SessionRequest form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            if (form.SessionId == Guid.Empty) return Results.BadRequest();
            var digest = TokenDigest(http.Request.Cookies[cookie]!);
            var current = await db.Database.SqlQuery<Guid>($"SELECT Id AS [Value] FROM dbo.CustomerSessions WHERE TokenHash={digest}")
                .SingleOrDefaultAsync(ct);
            var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.CustomerSessions SET RevokedUtc={authClock.GetUtcNow()} WHERE Id={form.SessionId}
                     AND UserId={principal.CustomerId} AND RevokedUtc IS NULL
                """,ct);
            if (changed != 1) return Results.NotFound();
            if (current == form.SessionId) http.Response.Cookies.Delete(cookie, new CookieOptions { Path = integratedPrivate ? "/api" : "/api/discovery/preview" });
            return Results.Ok(new { signedIn = current != form.SessionId });
        });
        group.MapGet("/customer", async (KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var own = await (from b in db.Bookings.AsNoTracking() join o in db.Set<Purchase>().AsNoTracking() on b.Id equals o.BookingId
                join branch in db.Branches.AsNoTracking() on b.BranchId equals branch.Id
                where b.CustomerId == principal.CustomerId
                orderby b.StartsUtc descending, b.Id
                select new { bookingId = b.Id, purchaseId = o.Id, branch.Name, b.StartsUtc, b.PartySize, b.HoldExpiresUtc, b.BlocksUntilUtc, state = b.State.ToString(),
                    invoice = db.Set<PurchaseInvoice>().Where(i => i.PurchaseId == o.Id)
                        .OrderByDescending(i => i.Revision).Select(i => new { i.Id, i.NominalRial, state = i.State.ToString() }).FirstOrDefault(),
                    paidRial = o.PayerId == principal.CustomerId ? (long?)o.PayableRial : null }).Take(25).ToListAsync(ct);
            var engagement = new CustomerEngagementWriter(db, authClock);
            var ids = await engagement.ListFavoritesAsync(principal.CustomerId, ct);
            var favorites = new List<object>();
            foreach (var id in ids.Take(40))
                if (await new PublicBranchReader(db).FindAsync(id, ct) is { } branch)
                    favorites.Add(new { branch.Id, branch.Name });
            var wallet = await new CustomerWalletReader(db).ReadAsync(principal.CustomerId, ct: ct);
            var tickets = (await engagement.ListOwnTicketsAsync(principal.CustomerId, ct))
                .Select(t => new { t.Id, t.Subject, state = t.State.ToString(), t.OpenedUtc }).ToArray();
            return Results.Ok(new { preview = true, asOfUtc = purchaseClock.GetUtcNow(), orders = own, favorites, wallet, tickets });
        });
        group.MapGet("/stars/{branchId:guid}", async (Guid branchId, KafeDbContext db, CancellationToken ct) =>
        {
            var r = await new CustomerEngagementWriter(db, authClock).PublicStarsAsync(branchId, ct);
            return r is null ? Results.NotFound() : Results.Ok(r);
        });
        group.MapPost("/rating", async (RateRequest form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var visit = await (from v in db.Set<Visit>().AsNoTracking() join b in db.Bookings on v.BookingId equals b.Id
                where b.Id == form.BookingId && b.CustomerId == principal.CustomerId select (Guid?)v.Id).SingleOrDefaultAsync(ct);
            if (visit is null) return Results.NotFound();
            var r = await new CustomerEngagementWriter(db, authClock)
                .RateAsync(principal.CustomerId, visit.Value, form.Stars, form.PrivateComment, ct);
            return r is EngagementOutcome.Saved or EngagementOutcome.Replayed ?
                Results.Ok(new { preview = true, saved = true }) :
                Results.Conflict(new { message = "امتیاز معتبر نیست یا رزرو هنوز مصرف نشده.", status = r.ToString() });
        });
        group.MapPost("/on-my-way", async (PinRequest form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var allowed = await db.Bookings.AsNoTracking().AnyAsync(b => b.Id == form.BookingId &&
                b.CustomerId == principal.CustomerId && b.State == BookingState.Confirmed, ct);
            if (!allowed) return Results.NotFound();
            var key = $"booking-on-my-way:{form.BookingId:N}";
            if (!await db.Set<OutboxEvent>().AnyAsync(e => e.EventKey == key, ct))
            {
                db.Add(new OutboxEvent { Id = Guid.NewGuid(), EventKey = key, ContractName = "booking-on-my-way", ContractVersion = 1,
                    OccurredUtc = purchaseClock.GetUtcNow(), PayloadJson = JsonSerializer.Serialize(new { form.BookingId }) });
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException e) when (e.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 }) { }
            }
            return Results.Ok(new { preview = true, reported = true });
        });
        group.MapPost("/cancel", async (PinRequest form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var result = await new ReservationTerminalWriter(db, purchaseClock, new(new(10_000,9000,7000,5000),new()))
                .CancelByCustomerAsync(principal.CustomerId, form.BookingId, ct);
            return result.Outcome is ReservationTerminalOutcome.Recorded or ReservationTerminalOutcome.Replayed ?
                Results.Ok(new { preview = true, status = result.Outcome.ToString(), walletRial = result.WalletRial }) :
                Results.Conflict(new { message = "لغو این رزرو ممکن نیست.", status = result.Outcome.ToString() });
        });
        group.MapPost("/change-time", async (MoveRequest form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            if (!TimeOnly.TryParseExact(form.Time, "HH:mm", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var time) || form.RequestId == Guid.Empty) return Results.BadRequest();
            var b = await (from row in db.Bookings.AsNoTracking() join branch in db.Branches on row.BranchId equals branch.Id
                join order in db.Set<Purchase>() on row.Id equals order.BookingId
                where row.Id == form.BookingId && row.CustomerId == principal.CustomerId
                select new { row.StartsUtc, row.SeatResourceId, row.BranchId, branch.CityId, branch.Name, order.OfferId })
                .SingleOrDefaultAsync(ct);
            if (b is null) return Results.NotFound();
            var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(b.StartsUtc, zone).DateTime);
            var proposed = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(time), zone));
            var revised = form.UseCurrentOffer ? (await new PublicOfferSearch(db, purchaseClock)
                .BrowseAsync(new OfferSearch(b.CityId, b.Name, OfferSort.Discount, null, null), ct))
                .FirstOrDefault(o => o.BranchId == b.BranchId)?.OfferId : null;
            var input = new RescheduleRequest(form.RequestId, form.BookingId, b.StartsUtc, proposed, b.SeatResourceId, revised);
            var status = await new BookingRescheduleWriter(db, purchaseClock).MoveAsync(principal.CustomerId, input, ct);
            if (status.Outcome is RescheduleOutcome.Moved or RescheduleOutcome.Replayed)
                return Results.Ok(new { status = status.Outcome.ToString(), startsUtc = proposed, quote = false });
            if (status.Outcome == RescheduleOutcome.RequiresRepricing ||
                form.UseCurrentOffer && revised.HasValue && revised.Value != b.OfferId && status.Outcome == RescheduleOutcome.Invalid)
            {
                await using var q = new IsolatedFactory(db).CreateDbContext();
                var held = await new BookingRescheduleWriter(q, purchaseClock).StageAsync(principal.CustomerId, input, ct);
                if (held.Outcome == RescheduleOutcome.DestinationHeld) return Results.Ok(new
                { status = held.Outcome.ToString(), quote = true, form.RequestId, form.BookingId, held.DifferenceRial, held.ExpiresUtc, startsUtc = proposed });
                status = held;
            }
            return Results.Conflict(new { message = "زمان یا شرایط تخفیف در دسترس نیست؛ رزرو قبلی دست‌نخورده است.", status = status.Outcome.ToString() });
        });
        group.MapPost("/confirm-change-time", async (ConfirmMove form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var quoted = await new RescheduleQuoteWriter(db, purchaseClock).AcceptAsync(principal.CustomerId, form.BookingId,
                form.RequestId, form.DifferenceRial, ct);
            if (quoted.Outcome is not (RescheduleQuoteOutcome.Accepted or RescheduleQuoteOutcome.Replayed))
                return Results.Conflict(new { message = "اختلاف قیمت تأیید نشد؛ رزرو قبلی حفظ شده.", status = quoted.Outcome.ToString() });
            await using var apply = new IsolatedFactory(db).CreateDbContext();
            var logic = new RescheduleQuoteWriter(apply, purchaseClock);
            if (form.Bank && form.DifferenceRial > 0)
            {
                var ready = await logic.BeginSimulatedGatewayAsync(principal.CustomerId, form.BookingId, form.RequestId, form.DifferenceRial, ct);
                if (ready.GatewayPaymentId is { } id && ready.Outcome is RescheduleQuoteOutcome.GatewayStarted or RescheduleQuoteOutcome.Replayed)
                    return Results.Ok(new { sample = true, pending = true, attemptId = id, ready.DifferenceRial });
                return Results.Conflict(new { message = "آغاز پرداخت اختلاف ممکن نشد؛ رزرو قبلی حفظ شده.", status = ready.Outcome.ToString() });
            }
            var changed = await logic.ApplyWalletAsync(principal.CustomerId, form.BookingId, form.RequestId, form.DifferenceRial, ct);
            return changed.Outcome is RescheduleQuoteOutcome.Moved or RescheduleQuoteOutcome.Replayed ?
                Results.Ok(new { sample = true, moved = true, changed.DifferenceRial }) :
                Results.Conflict(new { message = "اختلاف تسویه نشد؛ رزرو قبلی حفظ شده.", status = changed.Outcome.ToString() });
        });
        group.MapPost("/change-time-receipt", async (MoveReceipt form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var expected = await db.Database.SqlQuery<long>($"""
                SELECT ExpectedRial AS [Value] FROM dbo.RescheduleGatewayReceipts
                WHERE Id={form.AttemptId} AND PayerId={principal.CustomerId}
                """).SingleOrDefaultAsync(ct);
            if (expected <= 0) return Results.NotFound();
            var bank = new SimulatedRescheduleGatewayWriter(new IsolatedFactory(db), purchaseClock);
            var recorded = await bank.ObserveInquiryAsync(form.AttemptId, new VerifiedBankReply("synthetic-reschedule",
                form.AttemptId.ToString("N"), "synthetic-cafe", BankReplyKind.Received, new GatewayAmount(expected, GatewayMoneyUnit.Rial),
                $"demo-change-{form.AttemptId:N}"), ct);
            if (recorded is not (RescheduleGatewayOutcome.Recorded or RescheduleGatewayOutcome.Replayed))
                return Results.Conflict(new { message = "رسید آزمایشی اختلاف تأیید نشد." });
            var r = await bank.ReconcileAsync(form.AttemptId, ct);
            return r is RescheduleGatewayOutcome.Moved or RescheduleGatewayOutcome.Replayed ?
                Results.Ok(new { sample = true, moved = r == RescheduleGatewayOutcome.Moved, status = r.ToString() }) :
                Results.Conflict(new { message = "تغییر نهایی نشد؛ وضعیت کیف پول و رزرو را بررسی کنید.", status = r.ToString() });
        });
        group.MapPost("/transfer-request", async (TransferRequest form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var target = FixtureMobile(form.Account);
            if (target is null) return Results.BadRequest();
            var r = await new BookingTransferWriter(db, purchaseClock, visitHasher, transferKey)
                .RequestAsync(principal.CustomerId, form.BookingId, target, ct);
            return r.Outcome is TransferOutcome.Requested or TransferOutcome.Replayed ?
                Results.Ok(new { transferId = r.TransferId, sample = true }) :
                Results.Conflict(new { message = "دعوت انتقال ثبت نشد؛ حساب مقصد یا وضعیت رزرو را بررسی کنید.", status = r.Outcome.ToString() });
        });
        group.MapPost("/transfer-accept", async (TransferAcceptance form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var r = await new BookingTransferWriter(db, purchaseClock, visitHasher, transferKey)
                .AcceptAsync(principal.CustomerId, form.TransferId, ct);
            return r.Outcome is TransferOutcome.Accepted or TransferOutcome.Replayed ?
                Results.Ok(new { status = r.Outcome.ToString(), pin = r.ShortCode, sample = true }) :
                r.Outcome == TransferOutcome.Forbidden ? Results.StatusCode(403) :
                Results.Conflict(new { message = "انتقال قابل پذیرش نیست.", status = r.Outcome.ToString() });
        });
        group.MapPost("/no-show-refund", async (RefundRequest form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var markedAt = await (from b in db.Bookings.AsNoTracking() join p in db.Set<Purchase>() on b.Id equals p.BookingId
                join d in db.Set<LedgerDocument>() on p.Id equals d.PurchaseId
                where b.Id == form.BookingId && b.CustomerId == principal.CustomerId &&
                    d.EventKey.StartsWith($"reservation-terminal:{(int)ReservationTerminalKind.NoShow}:")
                select (DateTimeOffset?)d.CreatedUtc).MaxAsync(ct);
            var clock = markedAt is { } mark ? (TimeProvider)new SandboxActionClock(mark.AddMinutes(1)) : purchaseClock;
            var r = await new NoShowRefundWriter(db, clock).RequestAsync(principal.CustomerId, form.BookingId, form.Reason, ct);
            return r.Outcome is NoShowRefundOutcome.Requested or NoShowRefundOutcome.Replayed ?
                Results.Ok(new { status = r.Outcome.ToString() }) :
                Results.Conflict(new { message = "درخواست برگشت برای این رزرو پذیرفته نشد.", status = r.Outcome.ToString() });
        });
        group.MapPost("/pin", async (PinRequest form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var issued = await new VisitCredentialIssueWriter(db, purchaseClock, visitHasher)
                .IssueAsync(principal.CustomerId, form.BookingId, new VisitDeadlines(), true, ct);
            if (issued.Outcome != VisitCredentialIssueOutcome.Issued || issued.Pin is null || issued.Qr is null)
                return Results.Conflict(new { message = "برای این رزرو نمی‌توان کد ورود نمایش داد.", status = issued.Outcome.ToString() });
            using var qrData = QRCodeGenerator.GenerateQrCode(issued.Qr, QRCodeGenerator.ECCLevel.M);
            using var renderer = new PngByteQRCode(qrData);
            return Results.Ok(new { pin = issued.Pin, qr = issued.Qr, qrPng = Convert.ToBase64String(renderer.GetGraphic(6)), sample = true });
        });
        group.MapPost("/increase", async (IncreaseRequest form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var present = await (from o in db.Set<Purchase>().AsNoTracking() join b in db.Bookings on o.BookingId equals b.Id
                join v in db.Set<Visit>() on b.Id equals v.BookingId where o.Id == form.PurchaseId && b.CustomerId == principal.CustomerId
                    && b.State == BookingState.Arrived select (DateTimeOffset?)v.ArrivedUtc).SingleOrDefaultAsync(ct);
            if (present is null) return Results.Conflict(new { message = "افزایش خرید فقط بعد از ثبت حضور ممکن است." });
            var r = await new OnsiteIncreaseWriter(db, new SandboxActionClock(present.Value.AddMinutes(2)),
                new(Enabled: true, MaximumCount: 2, MaximumNominalRial: 1_000_000))
                .StartAsync(principal.CustomerId, form.PurchaseId, form.RequestId, form.NominalRial, ct);
            return r.Outcome is OnsiteIncreaseOutcome.Started or OnsiteIncreaseOutcome.Replayed && r.AttemptId is not null ?
                Results.Ok(new { preview = true, r.PaymentId, r.AttemptId, amountRial = r.GatewayRial }) :
                Results.Conflict(new { message = "افزایش خرید در این بازه یا مبلغ ممکن نیست.", status = r.Outcome.ToString() });
        });
        group.MapPost("/increase-receipt", async (IncreaseReceipt form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var target = await (from a in db.Set<GatewayAttempt>().AsNoTracking() join p in db.Set<PurchasePayment>().AsNoTracking()
                on a.PaymentId equals p.Id where p.IsOnsiteIncrease && p.RequestedById == principal.CustomerId &&
                    p.Id == form.PaymentId && a.Id == form.AttemptId && a.ProviderCode == "synthetic-onsite"
                select new { a.StartedUtc, a.RequestReference, p.GatewayRial }).SingleOrDefaultAsync(ct);
            if (target is null) return Results.NotFound();
            var time = new SandboxActionClock(target.StartedUtc.AddSeconds(1));
            var factory = new IsolatedFactory(db);
            await using var verify = factory.CreateDbContext();
            var reply = await new GatewayReceiptWriter(verify, time).ApplyInquiryAsync(form.AttemptId,
                new("synthetic-onsite","synthetic-cafe",GatewayMoneyUnit.Rial),
                new VerifiedBankReply("synthetic-onsite",target.RequestReference,"synthetic-cafe",BankReplyKind.Received,
                    new(target.GatewayRial,GatewayMoneyUnit.Rial), $"demo-onsite-{form.AttemptId:N}"), ct);
            if (reply is not (ReceiptWriteOutcome.ReceiptedOnce or ReceiptWriteOutcome.Replayed))
                return Results.Conflict(new { message = "رسید آزمایشی افزایش تأیید نشد." });
            await using var write = factory.CreateDbContext();
            var paid = await new OnsiteIncreaseWriter(write, time, new()).ReconcileAsync(form.PaymentId, ct);
            if (paid.Outcome is not (OnsiteIncreaseOutcome.Posted or OnsiteIncreaseOutcome.Replayed))
                return Results.Conflict(new { message = "افزایش ثبت نشد؛ وضعیت کیف پول را بررسی کنید.", status = paid.Outcome.ToString() });
            var evt = await db.Set<OutboxEvent>().AsNoTracking().Where(e => e.EventKey == $"onsite-increase-funded:{form.PaymentId:N}")
                .Select(e => (Guid?)e.Id).SingleOrDefaultAsync(ct);
            if (evt is null) return Results.Conflict(new { message = "افزایش به سفارش اضافه نشد." });
            await new OperationalNoticePump(factory, time).RunOneAsync(evt, ct);
            return Results.Ok(new { preview = true, posted = true, amountRial = target.GatewayRial });
        });
        group.MapPost("/invoice", async (InvoiceAction form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var issued = await (from i in db.Set<PurchaseInvoice>().AsNoTracking() join o in db.Set<Purchase>() on i.PurchaseId equals o.Id
                join b in db.Bookings on o.BookingId equals b.Id where i.Id == form.InvoiceId && o.Id == form.PurchaseId &&
                    b.CustomerId == principal.CustomerId select (DateTimeOffset?)i.IssuedUtc).SingleOrDefaultAsync(ct);
            if (issued is null) return Results.NotFound();
            var time = new SandboxActionClock(issued.Value.AddMinutes(1));
            var writer = new InvoiceLifecycleWriter(db, time);
            var outcome = form.Accept
                ? await writer.AcceptAsync(form.PurchaseId, form.InvoiceId, principal.CustomerId, ct)
                : await writer.DisputeAsync(form.PurchaseId, form.InvoiceId, principal.CustomerId, form.Reason ?? "", ct);
            return outcome is InvoiceTransition.Recorded or InvoiceTransition.Replayed ?
                Results.Ok(new { status = outcome.ToString() }) :
                Results.Conflict(new { message = "تأیید یا اعتراض فاکتور ثبت نشد.", status = outcome.ToString() });
        });
        group.MapPost("/favorite", async (Favorite form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var result = await new CustomerEngagementWriter(db, authClock).SetFavoriteAsync(principal.CustomerId, form.BranchId, form.Add, ct);
            if (result is not (EngagementOutcome.Saved or EngagementOutcome.Removed or EngagementOutcome.Replayed))
                return Results.Conflict(new { message = "ذخیرهٔ علاقه‌مندی ممکن نشد." });
            return Results.Ok(new { saved = form.Add });
        });
        group.MapPost("/ticket", async (Support form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var result = await new CustomerEngagementWriter(db, authClock).OpenTicketAsync(principal.CustomerId,
                form.RequestId, null, form.Subject, form.Message, ct);
            if (result is not (EngagementOutcome.Saved or EngagementOutcome.Removed or EngagementOutcome.Replayed))
                return Results.Conflict(new { message = "ثبت تیکت آزمایشی ممکن نشد." });
            return Results.Ok(new { accepted = true, preview = true });
        });
        group.MapPost("/purchase", async (Start form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            if (form.Coupon is not null)
                return Results.Conflict(new { code = "coupon_unsupported", message = "این مسیر خرید از کوپن پشتیبانی نمی‌کند؛ هیچ رزروی نگه داشته نشد." });
            if (form.ExpectedRial is <= 0)
                return Results.BadRequest(new { code = "invalid_expected_price", message = "مبلغ مورد انتظار خرید معتبر نیست." });
            if (form.Party is < 1 or > 4 || form.RequestId == Guid.Empty || form.BranchId == Guid.Empty ||
                form.OfferId == Guid.Empty || form.VariantId == Guid.Empty || form.WalletRial is < 0 or > 100_000_000)
                return Results.BadRequest(new { message = "انتخاب رزرو معتبر نیست." });
            var factory = new IsolatedFactory(db);
            await using var checkout = factory.CreateDbContext();
            var kind = form.VariantId.HasValue ? PurchaseKind.Preorder : PurchaseKind.PrepaidCredit;
            var input = new CheckoutStartRequest(form.RequestId, form.BranchId, form.OfferId, null, form.StartsUtc.ToUniversalTime(),
                form.Party, kind, kind == PurchaseKind.PrepaidCredit ? 3_000_000 : 0,
                form.VariantId is { } variant ? [new CheckoutItem(variant, 1)] : null, form.WalletRial ?? 0);
            var starter = new CheckoutStarter(checkout, purchaseClock);
            var start = form.ExpectedRial is long expected
                ? await starter.StartWithExpectedTotalAsync(principal.CustomerId, input, expected, ct)
                : await starter.StartAsync(principal.CustomerId, input, ct);
            if (start.Outcome == CheckoutStartOutcome.ReviewedPriceChanged)
                return Results.Conflict(new { code = "price_changed", message = "مبلغ خرید تغییر کرده است؛ پیش از ادامه دوباره قیمت را بررسی کنید." });
            if (start.PaymentId is null || start.BookingId is null)
                return Results.Conflict(new { message = "ظرفیت یا شرایط عوض شد؛ ساعت دیگری را انتخاب کنید.", status = start.Outcome.ToString() });
            Guid? attemptId = null;
            if (start.GatewayRial > 0)
            {
                var bank = await new CheckoutSandboxFlow(factory, purchaseClock).BeginAsync(principal.CustomerId, start.PaymentId.Value, ct);
                if (bank.AttemptId is null) return Results.Conflict(new { message = "آغاز پرداخت آزمایشی ممکن نشد." });
                attemptId = bank.AttemptId;
            }
            var snapshot = await (from p in db.Set<PurchasePayment>().AsNoTracking() join o in db.Set<Purchase>() on p.PurchaseId equals o.Id
                join b in db.Bookings on o.BookingId equals b.Id where p.Id == start.PaymentId
                select new { o.NominalRial, o.DiscountBasisPoints, o.PolicySnapshotJson, b.HoldExpiresUtc, b.StartsUtc, b.PartySize, p.WalletRial, p.GatewayRial }).SingleAsync(ct);
            using var saved = JsonDocument.Parse(snapshot.PolicySnapshotJson);
            var terms = saved.RootElement;
            var minimumKind = (MinimumKind)terms.GetProperty("SeatMinimumKind").GetInt32();
            var minimum = terms.GetProperty("SeatMinimumRial").GetInt64();
            var terminal = terms.GetProperty("TerminalPolicy").Deserialize<ReservationTerminalPolicy>()!;
            var startLocal = TimeZoneInfo.ConvertTime(snapshot.StartsUtc, TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran"));
            return Results.Ok(new { bookingId = start.BookingId, paymentId = start.PaymentId, attemptId, amountRial = start.TotalRial,
                snapshot.WalletRial, snapshot.GatewayRial,
                originalRial = snapshot.NominalRial, discountBasisPoints = snapshot.DiscountBasisPoints,
                localTime = startLocal.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                minimumRial = minimumKind switch { MinimumKind.PerGuest => minimum * snapshot.PartySize, MinimumKind.PerTable => minimum, _ => 0 },
                cancellation = terminal.Cancellation, noShowManualRefundBasisPoints = terminal.NoShowManualRefundBasisPoints,
                remainingSeconds = snapshot.HoldExpiresUtc is { } end ?
                    Math.Max(0, (int)Math.Ceiling((end - purchaseClock.GetUtcNow()).TotalSeconds)) : 0, sample = true });
        });
        group.MapPost("/wallet-receipt", async (WalletReceipt form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var target = await (from p in db.Set<PurchasePayment>().AsNoTracking()
                join o in db.Set<Purchase>() on p.PurchaseId equals o.Id join b in db.Bookings on o.BookingId equals b.Id
                where p.Id == form.PaymentId && p.RequestedById == principal.CustomerId && b.CustomerId == principal.CustomerId &&
                    !p.IsOnsiteIncrease && p.GatewayRial == 0 && p.WalletRial == p.TotalRial
                select new { b.Id, b.State, b.HoldExpiresUtc, p.TotalRial }).SingleOrDefaultAsync(ct);
            if (target is null) return Results.NotFound();
            if (target.State != BookingState.Confirmed && (target.State != BookingState.Held || target.HoldExpiresUtc is not { } end ||
                end <= purchaseClock.GetUtcNow())) return Results.Conflict(new { message = "نگه‌داشت به پایان رسیده و از کیف پول کسر نشد." });
            var r = await new CheckoutReconciliationWriter(db, purchaseClock).ReconcileInitialAsync(form.PaymentId, ct);
            return r.Outcome is CheckoutReconciliationOutcome.Confirmed or CheckoutReconciliationOutcome.Replayed ?
                Results.Ok(new { sample = true, confirmed = true, bookingId = target.Id, amountRial = target.TotalRial }) :
                Results.Conflict(new { message = "پرداخت کیف پول قطعی نشد.", status = r.Outcome.ToString() });
        });
        group.MapPost("/receipt", async (Receipt form, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var principal = await Principal(db, http, ct);
            if (principal is null) return Results.Unauthorized();
            var hold = await (from a in db.Set<GatewayAttempt>().AsNoTracking() join p in db.Set<PurchasePayment>() on a.PaymentId equals p.Id
                join o in db.Set<Purchase>() on p.PurchaseId equals o.Id join b in db.Bookings on o.BookingId equals b.Id
                where a.Id == form.AttemptId && p.RequestedById == principal.CustomerId
                select new { b.State, b.HoldExpiresUtc, PaymentState = p.State }).SingleOrDefaultAsync(ct);
            if (hold is null) return Results.NotFound();
            if (hold.State != BookingState.Confirmed && (hold.State != BookingState.Held || hold.HoldExpiresUtc <= purchaseClock.GetUtcNow()))
                return Results.Conflict(new { message = "زمان نگه‌داشت به پایان رسیده؛ پرداخت ساختگی انجام نشد." });
            // This preview-only scenario models a provider which never responded.
            // Do not invoke reconciliation or change the reservation/payment while there is no provider response.
            if (form.Simulation == "unavailable")
                return Results.Json(new { sample = true, confirmed = false, pending = true,
                    message = "درگاه آزمایشی در دسترس نیست؛ رزرو هنوز قطعی نشده. بعد از وصل‌شدن دوباره بررسی کنید." }, statusCode: 503);
            var result = form.Simulation switch { null or "ok" => BankReplyKind.Received, "decline" => BankReplyKind.Declined,
                "pending" => BankReplyKind.Unknown, _ => (BankReplyKind?)null };
            if (result is null) return Results.BadRequest();
            // The payment service owns the only transition to confirmed; a timeout/decline cannot invent a receipt.
            var bank = await new CheckoutSandboxFlow(new IsolatedFactory(db), purchaseClock)
                .RespondAsync(principal.CustomerId, form.AttemptId, result.Value, ct);
            if (bank.Outcome == SandboxCheckoutOutcome.Awaiting)
                return Results.Json(new { sample = true, confirmed = false, pending = true,
                    message = "نتیجه پرداخت آزمایشی هنوز نامعلوم است؛ رزرو قطعی نیست." }, statusCode: 202);
            if (bank.Outcome == SandboxCheckoutOutcome.Declined)
                return Results.Conflict(new { message = "پرداخت آزمایشی رد شد؛ هیچ پولی کسر نشد." });
            if (bank.Reconciliation is not (CheckoutReconciliationOutcome.Confirmed or CheckoutReconciliationOutcome.Replayed))
                return Results.Conflict(new { message = "پرداخت یا ظرفیت آزمایشی قطعی نشد.", status = bank.Outcome.ToString() });
            var attempt = await (from a in db.Set<GatewayAttempt>() join p in db.Set<PurchasePayment>() on a.PaymentId equals p.Id
                join o in db.Set<Purchase>() on p.PurchaseId equals o.Id join b in db.Bookings on o.BookingId equals b.Id
                where a.Id == form.AttemptId && p.RequestedById == principal.CustomerId && b.State == BookingState.Confirmed
                select new { b.Id, b.StartsUtc, b.PartySize, p.TotalRial }).AsNoTracking().SingleOrDefaultAsync(ct);
            return attempt is null ? Results.Conflict(new { message = "رزرو قطعی قابل نمایش نیست." }) : Results.Ok(new
            { sample = true, confirmed = true, bookingId = attempt.Id, attempt.StartsUtc, attempt.PartySize, amountRial = attempt.TotalRial });
        });
    }

    private sealed record AccountChoice(int? Account);
    private sealed record SignIn(Guid Challenge, string Code, int? Account, string? DeviceLabel);
    private sealed record ProfileRequest(string DisplayName);
    private sealed record SessionRequest(Guid SessionId);
    private sealed record DeviceSummary(Guid Id, string Label, DateTimeOffset IssuedUtc, DateTimeOffset ExpiresUtc, bool Current);
    private static string TokenDigest(string token) => Convert.ToHexString(SHA256.HashData(Convert.FromHexString(token)));
    private sealed record TransferRequest(Guid BookingId, int Account);
    private sealed record TransferAcceptance(Guid TransferId);
    private sealed record Start(Guid RequestId, Guid BranchId, Guid OfferId, DateTimeOffset StartsUtc, int Party, Guid? VariantId,
        long? WalletRial, string? Coupon = null, long? ExpectedRial = null);
    private sealed record WalletReceipt(Guid PaymentId);
    private sealed record IncreaseRequest(Guid PurchaseId, Guid RequestId, long NominalRial);
    private sealed record IncreaseReceipt(Guid PaymentId, Guid AttemptId);
    private sealed record Receipt(Guid AttemptId, string? Simulation);
    private sealed record Favorite(Guid BranchId, bool Add);
    private sealed record PinRequest(Guid BookingId);
    private sealed record RateRequest(Guid BookingId, int Stars, string? PrivateComment);
    private sealed record MoveRequest(Guid RequestId, Guid BookingId, string Time, bool UseCurrentOffer = false);
    private sealed record ConfirmMove(Guid RequestId, Guid BookingId, long DifferenceRial, bool Bank);
    private sealed record MoveReceipt(Guid AttemptId);
    private sealed record RefundRequest(Guid BookingId, string Reason);
    private sealed record InvoiceAction(Guid PurchaseId, Guid InvoiceId, bool Accept, string? Reason);
    private sealed record Support(Guid RequestId, string Subject, string Message);

    private sealed class IsolatedFactory(KafeDbContext source) : IDbContextFactory<KafeDbContext>
    {
        private readonly DbContextOptions<KafeDbContext> options = new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer(source.Database.GetConnectionString()!).Options;
        public KafeDbContext CreateDbContext() => new(options);
    }
    private sealed class CodeInbox : ICustomerCodeSender
    {
        private readonly ConcurrentDictionary<Guid, string> codes = new();
        public Task SendAsync(Guid deliveryId, string destination, string code, CancellationToken ct)
        {
            if (destination != DemoMobile && destination != OtherDemoMobile) throw new HttpRequestException("Sandbox only.");
            codes[deliveryId] = code;
            return Task.CompletedTask;
        }
        public bool ReadOnce(Guid id, out string? code) => codes.TryRemove(id, out code);
    }
}