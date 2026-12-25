using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public sealed record CheckoutItem(Guid VariantId, int Quantity, IReadOnlyList<Guid>? AddOnIds = null);
public sealed record CheckoutStartRequest(Guid RequestKey, Guid BranchId, Guid OfferId, Guid? SelectedSeatId,
    DateTimeOffset StartsUtc, int Guests, PurchaseKind Kind, long PrepaidCreditRial,
    IReadOnlyList<CheckoutItem>? Items, long WalletRequestedRial);
public enum CheckoutStartOutcome { Started, Replayed, ChangedRequest, Invalid, OfferUnavailable, CapacityUnavailable, WalletInsufficient, FinanceSetupMissing, ReviewedPriceChanged, ReviewExpired }
public sealed record CheckoutStarted(CheckoutStartOutcome Outcome, Guid? BookingId = null, Guid? PaymentId = null,
    Guid? SeatId = null, long TotalRial = 0, long GatewayRial = 0);

/// <summary>Creates the booking hold, order snapshot and initial payment in one transaction. No gateway call is made here.</summary>
public sealed record CheckoutPolicy(int MinimumDiscountBasisPoints = 1000, int HoldMinutes = 10, int AdvanceBookingDays = 90,
    ReservationTerminalPolicy? Terminal = null);

public sealed class CheckoutStarter(KafeDbContext db, TimeProvider clock, CheckoutPolicy? platformSettings = null)
{
    private sealed record BundleRequirement(Guid VariantId, int PerUnit);
    private sealed record QuoteLine(Guid VariantId, int Quantity, long UnitRial, int PrepMinutes, string Name, string Options);
    private static readonly CheckoutStarted Invalid = new(CheckoutStartOutcome.Invalid);

    public Task<CheckoutStarted> StartAsync(Guid authenticatedCustomer, CheckoutStartRequest input, CancellationToken ct = default)
        => StartCoreAsync(authenticatedCustomer, input, null, ct);

    // Separate no-money workflow for a genuine 100% prepaid-credit promotion.
    // No HTTP route or normal manager approval enables this until downstream lifecycle proof passes.
    public Task<CheckoutStarted> ClaimZeroDuePrepaidCreditAsync(Guid authenticatedCustomer, CheckoutStartRequest input,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Kind != PurchaseKind.PrepaidCredit || input.WalletRequestedRial != 0
            ? Task.FromResult(Invalid)
            : StartCoreAsync(authenticatedCustomer, input, null, ct, zeroDueClaim: true);
    }

    // A genuine free preorder still consumes the same frozen stock components
    // as a paid confirmed preorder. This internal path does not authorize public
    // manager approval or bypass the ordinary quote/capacity checks.
    public Task<CheckoutStarted> ClaimZeroDuePreorderAsync(Guid authenticatedCustomer,CheckoutStartRequest input,
        CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Kind!=PurchaseKind.Preorder||input.WalletRequestedRial!=0
            ?Task.FromResult(Invalid):StartCoreAsync(authenticatedCustomer,input,null,ct,zeroDueClaim:true);
    }

    // The amount is an optimistic precondition, not an authenticated quote or a price override.
    public Task<CheckoutStarted> StartWithExpectedTotalAsync(Guid authenticatedCustomer, CheckoutStartRequest input,
        long expectedTotalRial, CancellationToken ct = default)
        => expectedTotalRial <= 0 ? Task.FromResult(Invalid) :
            StartCoreAsync(authenticatedCustomer, input, null, ct, expectedTotalRial: expectedTotalRial);

    // Callers verify the protected review before invoking this overload. No gateway call is made.
    public Task<CheckoutStarted> StartReviewedCreditAsync(Guid authenticatedCustomer, CheckoutStartRequest input,
        long reviewedTotalRial, DateTimeOffset expiresUtc, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Kind != PurchaseKind.PrepaidCredit || input.WalletRequestedRial != 0 ||
            reviewedTotalRial <= 0 || reviewedTotalRial > input.PrepaidCreditRial || expiresUtc.Offset != TimeSpan.Zero)
            return Task.FromResult(Invalid);
        return StartCoreAsync(authenticatedCustomer,input,null,ct,review:new(reviewedTotalRial,expiresUtc));
    }

    private sealed record QuoteReview(long TotalRial, DateTimeOffset ExpiresUtc);

    // Invite acceptance is an explicit action, not an optional field on the original checkout endpoint.
    public Task<CheckoutStarted> StartWaitInvitationAsync(Guid authenticatedCustomer, Guid invitationId, CheckoutStartRequest input,
        CancellationToken ct = default) => invitationId == Guid.Empty
            ? Task.FromResult(Invalid) : StartCoreAsync(authenticatedCustomer, input, invitationId, ct);

    public Task<CheckoutStarted> StartDirectHoldAsync(Guid authenticatedCustomer, Guid directHoldId, CheckoutStartRequest input,
        CancellationToken ct=default) => directHoldId==Guid.Empty
            ? Task.FromResult(Invalid) : StartCoreAsync(authenticatedCustomer,input,null,ct,directHoldId);

    private async Task<CheckoutStarted> StartCoreAsync(Guid authenticatedCustomer, CheckoutStartRequest input, Guid? invitationId, CancellationToken ct,
        Guid? directHoldId = null, QuoteReview? review = null, long? expectedTotalRial = null, bool zeroDueClaim = false)
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh context for checkout.");
        ArgumentNullException.ThrowIfNull(input);
        var policy = platformSettings ?? new CheckoutPolicy();
        var terminalPolicy = policy.Terminal ?? ReservationTerminalPolicy.Default;
        if (!terminalPolicy.Valid()) throw new InvalidOperationException("Invalid terminal checkout policy.");
        if (policy.MinimumDiscountBasisPoints is < 1 or >= 10_000 || policy.HoldMinutes is < 1 or > 120 || policy.AdvanceBookingDays is < 1 or > 365)
            throw new InvalidOperationException("Invalid server checkout policy.");
        if (authenticatedCustomer == Guid.Empty || input.RequestKey == Guid.Empty || input.BranchId == Guid.Empty ||
            input.OfferId == Guid.Empty || input.SelectedSeatId == Guid.Empty || input.Guests is < 1 or > 100 ||
            input.StartsUtc.Offset != TimeSpan.Zero || input.StartsUtc <= DateTimeOffset.UnixEpoch || input.WalletRequestedRial < 0)
            return Invalid;
        var lines = input.Items?.ToArray() ?? [];
        if (lines.Any(x => x is null || x.VariantId == Guid.Empty || x.Quantity is < 1 or > 100 ||
            (x.AddOnIds?.Count ?? 0) > 8 || (x.AddOnIds?.Any(a => a == Guid.Empty) ?? false) ||
            (x.AddOnIds?.Distinct().Count() ?? 0) != (x.AddOnIds?.Count ?? 0)) ||
            lines.Length > 25 || lines.Select(x => x.VariantId).Distinct().Count() != lines.Length ||
            (input.Kind == PurchaseKind.PrepaidCredit && (input.PrepaidCreditRial <= 0 || lines.Length != 0)) ||
            (input.Kind == PurchaseKind.Preorder && (input.PrepaidCreditRial != 0 || lines.Length == 0)) ||
            input.Kind is not (PurchaseKind.PrepaidCredit or PurchaseKind.Preorder))
            return Invalid;
        var canonicalItems = lines.OrderBy(x => x.VariantId)
            .Select(x => new { x.VariantId, x.Quantity, AddOns = (x.AddOnIds ?? []).OrderBy(a => a).ToArray() }).ToArray();
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            input.BranchId, input.OfferId, input.SelectedSeatId, Ticks = input.StartsUtc.UtcTicks, input.Guests,
            input.Kind, input.PrepaidCreditRial, input.WalletRequestedRial, Items = canonicalItems
        })));
        if (zeroDueClaim)
            fingerprint = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes("zero-due:" + fingerprint)));
        if (invitationId is Guid fingerprintInvite)
            fingerprint = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(
                $"wait-invite:{fingerprintInvite:N}:{fingerprint}")));
        if(directHoldId is Guid fingerprintHold)
            fingerprint=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(
                $"direct-hold:{fingerprintHold:N}:{fingerprint}")));
        if (review is not null)
            fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { Fingerprint = fingerprint, ReviewTotalRial = review.TotalRial, ReviewExpiresTicks = review.ExpiresUtc.UtcTicks })));
        if (expectedTotalRial is long expected)
            fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { Fingerprint = fingerprint, ExpectedTotalRial = expected })));
        var now = clock.GetUtcNow();
        if (review is not null && review.ExpiresUtc<=now) return new(CheckoutStartOutcome.ReviewExpired);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockAsync("SELECT Id FROM dbo.AspNetUsers WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", authenticatedCustomer, ct))
            return Invalid;
        if (review is not null && review.ExpiresUtc<=clock.GetUtcNow()) return new(CheckoutStartOutcome.ReviewExpired);
        var prior = await (from p in db.Set<PurchasePayment>().AsNoTracking()
                          join o in db.Set<Purchase>().AsNoTracking() on p.PurchaseId equals o.Id
                          join b in db.Bookings.AsNoTracking() on o.BookingId equals b.Id
                          where p.RequestedById == authenticatedCustomer && p.RequestKey == input.RequestKey && !p.IsOnsiteIncrease
                          select new { p.Id, p.TotalRial, p.GatewayRial, o.PolicySnapshotJson, Booking = b.Id, b.SeatResourceId }).SingleOrDefaultAsync(ct);
        if (prior is not null)
        {
            using var snapshot = JsonDocument.Parse(prior.PolicySnapshotJson);
            return snapshot.RootElement.TryGetProperty("RequestFingerprint", out var old) &&
                old.ValueKind == JsonValueKind.String && StringComparer.Ordinal.Equals(fingerprint, old.GetString())
                ? new(CheckoutStartOutcome.Replayed, prior.Booking, prior.Id, prior.SeatResourceId, prior.TotalRial, prior.GatewayRial)
                : new(CheckoutStartOutcome.ChangedRequest);
        }

        // Replays above return the historical snapshot before the new global policy is read.
        // A shared lock keeps the floor stable until a new purchase commits.
        var globalFloor = await new GlobalOfferFloorStore(db, clock).ReadForMutationAsync(ct);
        var effectiveFloor = platformSettings is null ? globalFloor.MinimumBasisPoints :
            Math.Max(policy.MinimumDiscountBasisPoints, globalFloor.MinimumBasisPoints);

        if (input.StartsUtc <= now || input.StartsUtc > now.AddDays(policy.AdvanceBookingDays)) return Invalid;
        if (invitationId is null && directHoldId is null && await db.Bookings.AnyAsync(x => x.CustomerId == authenticatedCustomer && x.State == BookingState.Held, ct))
            return new(CheckoutStartOutcome.CapacityUnavailable);
        if (!await LockAsync("SELECT Id FROM dbo.Branches WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", input.BranchId, ct) ||
            await new PublicBranchReader(db).FindAsync(input.BranchId, ct) is null ||
            !await LockAsync("SELECT Id FROM dbo.BranchOffers WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", input.OfferId, ct))
            return new(CheckoutStartOutcome.OfferUnavailable);

        Guid? invitedBookingId = null;
        if (invitationId is Guid invite)
        {
            if (input.SelectedSeatId is not Guid requestedSeat) return Invalid;
            var rows = await db.Database.SqlQuery<Guid>($"""
                SELECT i.SourceHoldBookingId AS [Value]
                FROM v3.RestaurantWaitInvitations i
                JOIN v3.RestaurantWaitEntries e ON e.Id=i.WaitEntryId AND e.BranchId=i.BranchId
                JOIN dbo.Branches b ON b.Id=i.BranchId
                JOIN dbo.Businesses z ON z.Id=b.BusinessId
                WHERE i.Id={invite} AND i.BranchId={input.BranchId} AND i.SeatId={requestedSeat}
                    AND e.CustomerId={authenticatedCustomer} AND e.State=2 AND e.IsOpen=1
                    AND e.PartySize={input.Guests} AND i.State=1 AND i.IsActive=1 AND i.ExpiresUtc>{now} AND z.Type=2
                """).ToListAsync(ct);
            if (rows.Count != 1) return new(CheckoutStartOutcome.CapacityUnavailable);
            invitedBookingId=rows[0];
            if (await db.Bookings.AnyAsync(x => x.CustomerId == authenticatedCustomer && x.State == BookingState.Held && x.Id != invitedBookingId, ct))
                return new(CheckoutStartOutcome.CapacityUnavailable);
        }

        if(directHoldId is Guid direct)
        {
            var linked=await db.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM v3.CentralDirectReservationHolds
                WHERE BookingId={direct} AND CustomerId={authenticatedCustomer} AND OfferId={input.OfferId}
                """).SingleAsync(ct);
            if(linked!=1||input.SelectedSeatId is null||
                await db.Bookings.AnyAsync(x=>x.CustomerId==authenticatedCustomer && x.State==BookingState.Held && x.Id!=direct,ct))
                return new(CheckoutStartOutcome.CapacityUnavailable);
            invitedBookingId=direct;
        }

        var offer = await db.Set<BranchOffer>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == input.OfferId &&
            x.BranchId == input.BranchId && x.OwnerApproval == ReviewState.Accepted && x.ManagerApproval == ReviewState.Accepted &&
            x.StoppedUtc == null, ct);
        if (offer is null || offer.DiscountBasisPoints < effectiveFloor ||
            (zeroDueClaim ? offer.DiscountBasisPoints != 10_000 : offer.DiscountBasisPoints >= 10_000))
            return new(CheckoutStartOutcome.OfferUnavailable);
        var zoneName = await (from b in db.Branches.AsNoTracking() join c in db.Cities.AsNoTracking() on b.CityId equals c.Id
            where b.Id == input.BranchId select c.TimeZoneId).SingleAsync(ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneName);
        var normalizedStart = TimeZoneInfo.ConvertTime(input.StartsUtc, zone).DateTime;
        var window = FindOfferWindow(zone, normalizedStart, offer);
        if (window is not { } slot) return new(CheckoutStartOutcome.OfferUnavailable);
        var taken = await BookingRescheduleWriter.CountOfferAllocations(db, offer.Id, slot.From, slot.Until, Guid.Empty, ct);
        if (taken >= offer.QuotaPerWindow) return new(CheckoutStartOutcome.CapacityUnavailable);

        var schedules = await db.Set<CommissionSchedule>().AsNoTracking().Where(x => x.BranchId == input.BranchId &&
            x.EffectiveFromUtc <= now && (x.EffectiveUntilUtc == null || x.EffectiveUntilUtc > now)).Take(2).ToListAsync(ct);
        if (schedules.Count != 1) return new(CheckoutStartOutcome.FinanceSetupMissing);
        var frozenBands = await db.Set<CommissionTier>().AsNoTracking().Where(t=>t.ScheduleId==schedules[0].Id)
            .OrderBy(t=>t.MinimumRialInclusive).Select(t=>new MoneyBand(t.MinimumRialInclusive,t.MaximumRialInclusive,t.RateBasisPoints)).ToArrayAsync(ct);
        try { _=CommissionBook.SelectFullOrderBand(frozenBands,0); }
        catch (ArgumentException) { return new(CheckoutStartOutcome.FinanceSetupMissing); }

        var quote = new List<QuoteLine>(lines.Length);
        long nominal = input.PrepaidCreditRial;
        foreach (var entry in canonicalItems)
        {
            // Price history is read at checkout time. A newer price does not alter this snapshot.
            var detail = await (from v in db.Set<MenuVariant>().AsNoTracking()
                join m in db.Set<MenuItem>().AsNoTracking() on v.ItemId equals m.Id
                join p in db.Set<MenuVariantPrice>().AsNoTracking() on v.Id equals p.VariantId
                where v.Id == entry.VariantId && m.BranchId == input.BranchId && m.IsActive &&
                      (v.StockOnHand == null || v.StockOnHand >= entry.Quantity) && p.EffectiveFromUtc <= now &&
                      (p.EffectiveUntilUtc == null || p.EffectiveUntilUtc > now)
                select new { m.Id, m.Name, m.Kind, m.PreparationMinutes, p.PriceRial, PriceRevision = p.Id }).Take(2).ToListAsync(ct);
            if (detail.Count != 1) return Invalid;
            var selected = detail[0];
            var serving = await db.Set<MenuServingWindow>().AsNoTracking().Where(w => w.BranchId == input.BranchId &&
                w.ItemId == selected.Id).ToListAsync(ct);
            if (serving.Count > 0 && !ServedAt(serving, normalizedStart)) return Invalid;
            var preparation = selected.PreparationMinutes;
            BundleRequirement[] composition = [];
            if (selected.Kind == MenuItemKind.Bundle)
            {
                var parts = await (from part in db.Set<MenuBundlePart>().AsNoTracking()
                    join partVariant in db.Set<MenuVariant>().AsNoTracking() on part.VariantId equals partVariant.Id
                    join partItem in db.Set<MenuItem>().AsNoTracking() on partVariant.ItemId equals partItem.Id
                    where part.BranchId == input.BranchId && part.BundleItemId == selected.Id &&
                        partVariant.BranchId == input.BranchId && partItem.BranchId == input.BranchId
                    orderby part.VariantId select new { part.VariantId, part.Quantity, partItem.Kind, partItem.IsActive,
                        partItem.PreparationMinutes, partItem.Id, partVariant.StockOnHand }).Take(21).ToListAsync(ct);
                if (parts.Count is <1 or >20 || parts.Any(x => !x.IsActive || x.Kind == MenuItemKind.Bundle ||
                    x.Quantity is <1 or >1000 || x.StockOnHand is { } stock && stock < (long)x.Quantity * entry.Quantity))
                    return Invalid;
                foreach (var component in parts)
                {
                    var componentTimes = await db.Set<MenuServingWindow>().AsNoTracking().Where(w =>
                        w.BranchId == input.BranchId && w.ItemId == component.Id).ToListAsync(ct);
                    if (componentTimes.Count > 0 && !ServedAt(componentTimes, normalizedStart)) return Invalid;
                }
                composition = parts.Select(p => new BundleRequirement(p.VariantId, p.Quantity)).ToArray();
                preparation = Math.Max(preparation, parts.Max(p => p.PreparationMinutes));
            }
            var addOns = await db.Set<MenuAddOn>().AsNoTracking().Where(a => a.ItemId == selected.Id &&
                a.BranchId == input.BranchId && a.Active && entry.AddOns.Contains(a.Id))
                .OrderBy(a => a.Id).Select(a => new { a.Id, a.Name, a.PriceRial }).ToListAsync(ct);
            if (addOns.Count != entry.AddOns.Length) return Invalid;
            try
            {
                var unit = checked(selected.PriceRial + addOns.Sum(a => a.PriceRial));
                nominal = checked(nominal + unit * entry.Quantity);
                quote.Add(new(entry.VariantId, entry.Quantity, unit, preparation, selected.Name,
                    JsonSerializer.Serialize(new { selected.PriceRevision, AddOns = addOns, StockParts = composition, PreparationMinutes = preparation })));
            }
            catch (OverflowException) { return Invalid; }
        }
        if (quote.Any(x => x.PrepMinutes > (input.StartsUtc - now).TotalMinutes)) return Invalid;
        var total = PriceAndRefundPolicy.ApplyDiscount(nominal, offer.DiscountBasisPoints);
        if ((zeroDueClaim ? total != 0 || nominal <= 0 : total <= 0) || input.WalletRequestedRial > total) return Invalid;
        // Compare against the same server-calculated total written to the hold and payment below.
        if (review is not null && review.TotalRial!=total || expectedTotalRial is long expectedTotal && expectedTotal!=total)
            return new(CheckoutStartOutcome.ReviewedPriceChanged);
        var hours = await db.Set<OperatingHours>().AsNoTracking().Where(h => h.BranchId == input.BranchId).ToListAsync(ct);

        var seats = await db.SeatResources.AsNoTracking().Where(s => s.BranchId == input.BranchId &&
            s.OnlineSeats >= input.Guests && (input.SelectedSeatId == null || s.Id == input.SelectedSeatId))
            .OrderBy(s => s.Seats).ThenBy(s => s.Id).Take(201).ToListAsync(ct);
        if (seats.Count > 200) throw new InvalidOperationException("Narrow the seat selection before ranking.");
        SeatResource? seat = null;
        DateTimeOffset visitEnd = default, blockedUntil = default;
        foreach (var candidate in seats)
        {
            if (!await LockAsync("SELECT Id FROM dbo.SeatResources WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", candidate.Id, ct)) continue;
            var locked = await db.SeatResources.AsNoTracking().SingleAsync(s => s.Id == candidate.Id, ct);
            if (locked.BranchId != input.BranchId || locked.OnlineSeats < input.Guests) continue;
            var minimum = locked.MinimumKind switch
            {
                MinimumKind.None => 0m, MinimumKind.PerTable => locked.MinimumRial,
                MinimumKind.PerGuest => (decimal)locked.MinimumRial * input.Guests, _ => decimal.MaxValue
            };
            if (nominal < minimum) continue;
            visitEnd = input.StartsUtc.AddMinutes(locked.DefaultVisitMinutes);
            blockedUntil = visitEnd.AddMinutes(locked.CleanupMinutes);
            var localEnd = TimeZoneInfo.ConvertTime(visitEnd, zone).DateTime;
            if (!HoursCover(hours, normalizedStart, localEnd) ||
                await Conflicts(input.BranchId, locked.Id, input.StartsUtc, blockedUntil, invitedBookingId, ct)) continue;
            seat = locked;
            break;
        }
        if (seat is null) return new(CheckoutStartOutcome.CapacityUnavailable);

        Booking? acceptedHold = null;
        if (invitedBookingId is Guid existingHold)
        {
            if (!await LockAsync("SELECT Id FROM dbo.Bookings WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", existingHold, ct))
                return new(CheckoutStartOutcome.CapacityUnavailable);
            acceptedHold = await db.Bookings.AsNoTracking().SingleAsync(b=>b.Id==existingHold,ct);
            if (acceptedHold.State!=BookingState.Held || acceptedHold.CustomerId!=authenticatedCustomer ||
                acceptedHold.BranchId!=input.BranchId || acceptedHold.SeatResourceId!=seat.Id ||
                acceptedHold.PartySize!=input.Guests || acceptedHold.StartsUtc!=input.StartsUtc ||
                acceptedHold.VisitEndsUtc!=visitEnd || acceptedHold.BlocksUntilUtc!=blockedUntil ||
                acceptedHold.HoldExpiresUtc is not DateTimeOffset expires || expires<=clock.GetUtcNow() ||
                await db.Set<Purchase>().AnyAsync(p=>p.BookingId==existingHold,ct))
                return new(CheckoutStartOutcome.CapacityUnavailable);
        }

        Guid? walletId = null;
        if (input.WalletRequestedRial > 0)
        {
            walletId = await db.Set<LedgerAccount>().Where(a => a.Kind == LedgerAccountKind.CustomerWallet &&
                a.CustomerId == authenticatedCustomer).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
            if (walletId is null || !await LockAsync("SELECT Id FROM dbo.LedgerAccounts WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", walletId.Value, ct))
                return new(CheckoutStartOutcome.WalletInsufficient);
            var current = await db.Set<LedgerEntry>().Where(e => e.AccountId == walletId).GroupBy(_ => 1)
                .Select(g => g.Sum(e => e.Side == EntrySide.Credit ? (decimal)e.AmountRial : -(decimal)e.AmountRial)).SingleOrDefaultAsync(ct);
            var reserved = await db.Set<WalletHold>().Where(h => h.WalletAccountId == walletId && h.ResolutionDocumentId == null && h.ReleasedUtc == null).GroupBy(_ => 1)
                .Select(g => g.Sum(h => (decimal)h.AmountRial)).SingleOrDefaultAsync(ct);
            if (current - reserved < input.WalletRequestedRial) return new(CheckoutStartOutcome.WalletInsufficient);
        }

        var holdUntil = now.AddMinutes(policy.HoldMinutes) < input.StartsUtc ? now.AddMinutes(policy.HoldMinutes) : input.StartsUtc;
        if (acceptedHold is not null)
        {
            holdUntil = acceptedHold.HoldExpiresUtc!.Value;
            if(holdUntil<=clock.GetUtcNow()) return new(CheckoutStartOutcome.CapacityUnavailable);
        }
        if (review is not null && review.ExpiresUtc<=clock.GetUtcNow()) return new(CheckoutStartOutcome.ReviewExpired);
        List<(MenuVariant Variant,int Quantity)>? zeroDueStock=null;
        if(zeroDueClaim&&input.Kind==PurchaseKind.Preorder){
            if(!CheckoutStockAllocation.TryCollect(quote.Select(x=>new CheckoutStockLine(x.VariantId,x.Quantity,x.Options)),
                true,out var needed))return Invalid;
            zeroDueStock=await CheckoutStockAllocation.LockAvailableAsync(db,input.BranchId,needed,ct);
            if(zeroDueStock is null)return new(CheckoutStartOutcome.CapacityUnavailable);
        }
        var booking = acceptedHold ?? new Booking { Id = Guid.NewGuid(), BranchId = input.BranchId, SeatResourceId = seat.Id, CustomerId = authenticatedCustomer,
            PartySize = input.Guests, StartsUtc = input.StartsUtc, VisitEndsUtc = visitEnd, BlocksUntilUtc = blockedUntil,
            HoldExpiresUtc = zeroDueClaim ? null : holdUntil, State = zeroDueClaim ? BookingState.Confirmed : BookingState.Held };
        var order = new Purchase { Id = Guid.NewGuid(), BookingId = booking.Id, PayerId = authenticatedCustomer,
            BranchId = input.BranchId, OfferId = offer.Id, CommissionScheduleId = schedules[0].Id, Kind = input.Kind,
            NominalRial = nominal, PayableRial = total, DiscountBasisPoints = offer.DiscountBasisPoints, PurchasedUtc = now,
            PolicySnapshotJson = JsonSerializer.Serialize(new { RequestFingerprint = fingerprint, CommissionRevision = schedules[0].Revision, CommissionBands = frozenBands,
                offer.DiscountBasisPoints, GlobalOfferFloorRevision = globalFloor.Revision,
                GlobalOfferFloorBasisPoints = globalFloor.MinimumBasisPoints, EffectiveMinimumDiscountBasisPoints = effectiveFloor,
                ZeroDueClaim = zeroDueClaim, TerminalPolicy = terminalPolicy, SeatMinimumKind = seat.MinimumKind, SeatMinimumRial = seat.MinimumRial }) };
        var payment = new PurchasePayment { Id = Guid.NewGuid(), PurchaseId = order.Id, RequestedById = authenticatedCustomer,
            RequestKey = input.RequestKey, NominalRial = nominal, DiscountBasisPoints = offer.DiscountBasisPoints,
            TotalRial = total, WalletRial = input.WalletRequestedRial, GatewayRial = total - input.WalletRequestedRial,
            State = zeroDueClaim ? PaymentState.Received : PaymentState.Created };
        if (acceptedHold is null) db.Add(booking);
        if (zeroDueClaim)
        {
            if (!InitialCheckoutEvidence.IsExactZeroDue(order, payment)) return Invalid;
            if(zeroDueStock is not null)CheckoutStockAllocation.Apply(zeroDueStock);
            db.AddRange(order, payment,
                new ScheduledJob { Id = Guid.NewGuid(), JobKey = $"booking-no-show:{booking.Id:N}",
                    Kind = NoShowJobWorker.Kind, TargetId = booking.Id, NextAttemptUtc = booking.StartsUtc.AddMinutes(terminalPolicy.Timing.NoShowMinutes), State = JobState.Pending },
                new ScheduledJob { Id = Guid.NewGuid(), JobKey = $"booking-table-release:{booking.Id:N}",
                    Kind = LateTableReleaseWriter.Kind, TargetId = booking.Id, NextAttemptUtc = booking.StartsUtc.AddMinutes(terminalPolicy.Timing.ReleaseMinutes), State = JobState.Pending });
        }
        else if(directHoldId is null) db.AddRange(order, payment, new ScheduledJob { Id = Guid.NewGuid(),
            JobKey = $"checkout-hold-expiry:{booking.Id:N}", Kind = "checkout-hold-expiry", TargetId = booking.Id,
            NextAttemptUtc = holdUntil, State = JobState.Pending });
        else db.AddRange(order,payment);
        foreach (var row in quote)
            db.Add(new PurchaseLine { Id = Guid.NewGuid(), PurchaseId = order.Id, MenuVariantId = row.VariantId,
                DescriptionSnapshot = row.Name, Quantity = row.Quantity, UnitRial = row.UnitRial, OptionsSnapshotJson = row.Options });
        if (walletId.HasValue)
            db.Add(new WalletHold { Id = Guid.NewGuid(), PaymentId = payment.Id, WalletAccountId = walletId.Value,
                AmountRial = input.WalletRequestedRial, ExpiresUtc = holdUntil });
        var eventName = zeroDueClaim ? "checkout-zero-due-confirmed" : "checkout-started";
        db.Add(new OutboxEvent { Id = Guid.NewGuid(), EventKey = $"{eventName}:{booking.Id:N}", ContractName = eventName,
            ContractVersion = 1, PayloadJson = JsonSerializer.Serialize(new { BookingId = booking.Id, PaymentId = payment.Id }), OccurredUtc = now });
        await db.SaveChangesAsync(ct);
        if (zeroDueClaim)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.ZeroDueCheckoutProofs (PaymentId,PurchaseId,BookingId,RecordedUtc)
                VALUES ({payment.Id},{order.Id},{booking.Id},{now})
                """, ct);
        await tx.CommitAsync(ct);
        return new(CheckoutStartOutcome.Started, booking.Id, payment.Id, seat.Id, total, payment.GatewayRial);
    }

    internal static bool ServedAt(List<MenuServingWindow> windows, DateTime localStart)
    {
        var date = DateOnly.FromDateTime(localStart);
        return new[] { date, date.AddDays(-1) }.Any(d => windows.Any(w => w.Weekday == d.DayOfWeek &&
            d.ToDateTime(w.FromLocal) <= localStart &&
            (w.UntilLocal <= w.FromLocal ? d.AddDays(1) : d).ToDateTime(w.UntilLocal) > localStart));
    }

    private static (DateTimeOffset From, DateTimeOffset Until)? FindOfferWindow(TimeZoneInfo zone, DateTime localStart, BranchOffer o)
    {
        var today = DateOnly.FromDateTime(localStart);
        foreach (var day in new[] { today, today.AddDays(-1) })
        {
            if (day < o.FirstLocalDate || day > o.LastLocalDate) continue;
            var from = day.ToDateTime(o.StartsAtLocal);
            var end = (o.EndsAtLocal <= o.StartsAtLocal ? day.AddDays(1) : day).ToDateTime(o.EndsAtLocal);
            if (localStart < from || localStart >= end || zone.IsAmbiguousTime(from) || zone.IsAmbiguousTime(end) ||
                zone.IsInvalidTime(from) || zone.IsInvalidTime(end)) continue;
            return (new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(from, zone)), new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(end, zone)));
        }
        return null;
    }

    private static bool HoursCover(List<OperatingHours> windows, DateTime start, DateTime finish)
    {
        var date = DateOnly.FromDateTime(start);
        return windows.Any(h => new[] { date, date.AddDays(-1) }.Any(d => d.DayOfWeek == h.Weekday &&
            d.ToDateTime(h.OpensAt) <= start &&
            (h.ClosesAt <= h.OpensAt ? d.AddDays(1) : d).ToDateTime(h.ClosesAt) >= finish));
    }

    private async Task<bool> Conflicts(Guid branch, Guid seat, DateTimeOffset from, DateTimeOffset until, Guid? invitedBookingId, CancellationToken ct)
    {
        var released = LateTableReleaseWriter.ReleasedSlots(db);
        return await db.Bookings.AnyAsync(b => b.BranchId == branch && b.SeatResourceId == seat && (!invitedBookingId.HasValue || b.Id!=invitedBookingId.Value) && b.StartsUtc < until && from < b.BlocksUntilUtc &&
            (b.State == BookingState.Held || b.State == BookingState.Confirmed && !released.Contains(b.Id) || b.State == BookingState.Arrived), ct)
        || await db.Set<BranchClosure>().AnyAsync(b => b.BranchId == branch && (b.SeatResourceId == null || b.SeatResourceId == seat)
            && b.StartsUtc < until && from < b.EndsUtc, ct)
        || await db.Set<SeatOccupancy>().AnyAsync(b => b.BranchId == branch && b.SeatResourceId == seat
            && b.StartsUtc < until && from < b.EndsUtc, ct);

    }

    private async Task<bool> LockAsync(string constantSql, Guid id, CancellationToken ct)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = constantSql;
        var p = cmd.CreateParameter(); p.ParameterName = "@id"; p.DbType = DbType.Guid; p.Value = id;
        cmd.Parameters.Add(p);
        return await cmd.ExecuteScalarAsync(ct) is Guid;
    }
}


