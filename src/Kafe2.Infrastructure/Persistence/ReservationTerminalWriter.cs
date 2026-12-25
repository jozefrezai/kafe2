using System.Data;
using System.Text.Json;
using Kafe2.Application.Finance;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum ReservationTerminalOutcome { Missing, Invalid, Forbidden, TooEarly, Closed, NeedsReview, Recorded, Replayed }
public enum ReservationTerminalKind { CustomerCancellation, BranchCancellation, NoShow }
public sealed record ReservationTerminalPolicy(CancellationRates Cancellation, VisitDeadlines Timing,
    int NoShowBranchBasisPoints = 2000, int NoShowManualRefundBasisPoints = 5000)
{
    internal static ReservationTerminalPolicy Default { get; } = new(new(10_000,9000,7000,5000),new());
    internal bool Valid() => Cancellation is not null && Timing is not null && Timing.ReservedMinutes >= 0 &&
        Timing.ReleaseMinutes > Timing.ReservedMinutes && Timing.NoShowMinutes > Timing.ReleaseMinutes && Timing.NoShowMinutes <= 360 &&
        NoShowBranchBasisPoints is >=0 and <=10_000 && NoShowManualRefundBasisPoints is >=0 and <=10_000 &&
        NoShowBranchBasisPoints + NoShowManualRefundBasisPoints <= 10_000 &&
        new[] { Cancellation.OverTwentyFourHours, Cancellation.SixToTwentyFourHours, Cancellation.TwoToSixHours, Cancellation.UnderTwoHours }
            .All(r => r is >=0 and <=10_000);
}
public sealed record ReservationTerminalResult(ReservationTerminalOutcome Outcome, long WalletRial = 0, Guid? DocumentId = null);

/// <summary>Writes a closing journal only for an unambiguous paid order that has not been used.</summary>
public sealed class ReservationTerminalWriter(KafeDbContext db, TimeProvider clock, ReservationTerminalPolicy policy)
{
    public Task<ReservationTerminalResult> CancelByCustomerAsync(Guid customer, Guid booking, CancellationToken ct = default) =>
        Close(ReservationTerminalKind.CustomerCancellation, booking, customer, null, ct);

    public Task<ReservationTerminalResult> CancelByBranchAsync(Guid branchOwner, Guid booking, string reason, CancellationToken ct = default) =>
        Close(ReservationTerminalKind.BranchCancellation, booking, branchOwner, reason, ct);

    // Time-driven internal action only; no customer or branch endpoint may mark a no-show directly.
    public Task<ReservationTerminalResult> ApplyNoShowAsync(Guid booking, CancellationToken ct = default) =>
        Close(ReservationTerminalKind.NoShow, booking, null, null, ct);

    private async Task<ReservationTerminalResult> Close(ReservationTerminalKind kind, Guid id, Guid? actor,
        string? reason, CancellationToken ct)
    {
        if (id == Guid.Empty || actor == Guid.Empty ||
            kind == ReservationTerminalKind.BranchCancellation && (string.IsNullOrWhiteSpace(reason) || reason.Length > 500))
            return new(ReservationTerminalOutcome.Invalid);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh reservation closure context.");
        var route = await (from bookingRoute in db.Bookings.AsNoTracking() join purchaseRoute in db.Set<Purchase>().AsNoTracking() on bookingRoute.Id equals purchaseRoute.BookingId
            where bookingRoute.Id == id select new { bookingRoute.SeatResourceId, purchaseRoute.Id }).SingleOrDefaultAsync(ct);
        if (route is null) return new(ReservationTerminalOutcome.Missing);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "SeatResources", route.SeatResourceId, ct) ||
            !await BookingAllocation.Lock(db, "Bookings", id, ct) ||
            !await BookingAllocation.Lock(db, "Purchases", route.Id, ct))
            return new(ReservationTerminalOutcome.Missing);
        var b = await db.Bookings.SingleAsync(b => b.Id == id, ct);
        var p = await db.Set<Purchase>().AsNoTracking().SingleAsync(p => p.Id == route.Id, ct);
        if (kind == ReservationTerminalKind.CustomerCancellation && (b.CustomerId != actor || p.PayerId != actor) ||
            kind == ReservationTerminalKind.BranchCancellation &&
            !await new BranchAccessReader(db).CanOwnerReadAsync(actor!.Value, b.BranchId, ct))
            return new(ReservationTerminalOutcome.Forbidden);
        var key = $"reservation-terminal:{(int)kind}:{id:N}";
        var prior = await db.Set<LedgerDocument>().AsNoTracking().SingleOrDefaultAsync(d => d.EventKey == key, ct);
        if (prior is not null) return new(ReservationTerminalOutcome.Replayed, DocumentId: prior.Id);
        var zeroKey = $"reservation-zero-due-terminal:{(int)kind}:{id:N}";
        if (p.PayableRial == 0 && await db.Set<OutboxEvent>().AnyAsync(e => e.EventKey == zeroKey &&
            e.ContractName == "reservation-terminal", ct))
            return new(ReservationTerminalOutcome.Replayed);
        if (b.SeatResourceId != route.SeatResourceId || p.BranchId != b.BranchId || p.PayerId != b.CustomerId ||
            b.State != BookingState.Confirmed || await db.Set<Visit>().AnyAsync(v => v.BookingId == id, ct) ||
            await db.Set<PurchaseInvoice>().AnyAsync(i => i.PurchaseId == p.Id, ct) ||
            await db.Set<PurchaseCase>().AnyAsync(c => c.PurchaseId == p.Id && c.State == ReviewState.Pending, ct))
            return new(ReservationTerminalOutcome.Closed);
        var terminal = policy; // Legacy local fixtures without a frozen revision use the injected test policy.
        try
        {
            using var snapshot = JsonDocument.Parse(p.PolicySnapshotJson);
            if (snapshot.RootElement.TryGetProperty("TerminalPolicy", out var saved))
                terminal = saved.Deserialize<ReservationTerminalPolicy>() ?? throw new JsonException();
        }
        catch (JsonException) { return new(ReservationTerminalOutcome.NeedsReview); }
        if (!terminal.Valid()) return new(ReservationTerminalOutcome.NeedsReview);
        var now = clock.GetUtcNow();
        if (kind == ReservationTerminalKind.NoShow)
        {
            var extension = await db.Set<BookingExtension>().Where(e => e.BookingId == id && e.State == ReviewState.Accepted)
                .Select(e => (DateTimeOffset?)e.RequestedUntilUtc).MaxAsync(ct);
            if (new VisitAndInvoiceTiming(clock).GetVisitDecision(b.StartsUtc, terminal.Timing, false, extension).Stage != VisitStage.NoShow)
                return new(ReservationTerminalOutcome.TooEarly);
        }
        else if (now >= b.StartsUtc) return new(ReservationTerminalOutcome.Closed);

        if (await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.RescheduleHolds h JOIN dbo.Bookings b ON b.Id=h.TargetBookingId
            WHERE h.OriginalBookingId={b.Id} AND b.State=1
            """).AnyAsync(x => x > 0, ct) || await SimulatedRescheduleReceipt.IsPending(db, p.Id, ct))
            return new(ReservationTerminalOutcome.NeedsReview);
        var payIds = await db.Set<PurchasePayment>().Where(x => x.PurchaseId == p.Id).Select(x => x.Id).Order().ToListAsync(ct);
        foreach (var payId in payIds)
            if (!await BookingAllocation.Lock(db, "PurchasePayments", payId, ct)) return new(ReservationTerminalOutcome.NeedsReview);
        var payments = await db.Set<PurchasePayment>().AsNoTracking().Where(x => x.PurchaseId == p.Id).ToListAsync(ct);
        if (payments.Any(x => x.State is PaymentState.Created or PaymentState.Verifying or PaymentState.Uncertain) ||
            payments.Count(x => x.State == PaymentState.Received && !x.IsOnsiteIncrease) != 1 ||
            payments.Any(x => x.State == PaymentState.Received && x.IsOnsiteIncrease)) return new(ReservationTerminalOutcome.NeedsReview);
        var original = payments.Single(x => x.State == PaymentState.Received);
        if (original.RequestedById != p.PayerId || original.TotalRial != p.PayableRial)
            return new(ReservationTerminalOutcome.NeedsReview);
        if (original.TotalRial == 0)
        {
            if (payments.Count != 1 || !await InitialCheckoutEvidence.IsConfirmedAsync(db, p, original, ct) ||
                await db.Database.SqlQuery<int>($"""
                    SELECT COUNT(*) AS [Value] FROM dbo.RescheduleApplied WHERE PurchaseId={p.Id}
                    """).AnyAsync(x => x > 0, ct))
                return new(ReservationTerminalOutcome.NeedsReview);
            b.State = kind == ReservationTerminalKind.NoShow ? BookingState.NoShow : BookingState.Cancelled;
            foreach (var credential in await db.Set<EntryCredential>().Where(e => e.BookingId == b.Id && e.InvalidatedUtc == null).ToListAsync(ct))
                credential.InvalidatedUtc = now;
            if (actor is { } zeroActor)
                db.Add(new PurchaseCase { Id = Guid.NewGuid(), PurchaseId = p.Id, RequestedById = zeroActor, DecidedById = zeroActor,
                    Kind = CaseKind.Cancellation, State = ReviewState.Accepted, OpenedUtc = now, ResolvedUtc = now, PrivateReason = reason?.Trim() ?? "" });
            // No funds were received: no refund, ledger entry, settlement or paid no-show terms.
            db.Add(new OutboxEvent { Id = Guid.NewGuid(), EventKey = zeroKey, ContractName = "reservation-terminal",
                ContractVersion = 1, OccurredUtc = now, PayloadJson = JsonSerializer.Serialize(new
                { BookingId = b.Id, PurchaseId = p.Id, Kind = kind, WalletRial = 0L, RetainedRial = 0L, ZeroDueClaim = true }) });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new(ReservationTerminalOutcome.Recorded);
        }
        if (!await db.Set<LedgerDocument>().AnyAsync(d => d.PurchaseId == p.Id && d.EventKey == $"checkout:initial:{original.Id:N}", ct))
            return new(ReservationTerminalOutcome.NeedsReview);
        var repriced = await db.Database.SqlQuery<long>($"""
            SELECT q.NewPayableRial AS [Value] FROM dbo.RescheduleApplied a
            JOIN dbo.RescheduleFinancialQuotes q ON a.OriginalBookingId=q.OriginalBookingId AND a.RequestId=q.RequestId
            WHERE a.PurchaseId={p.Id}
            """).SingleOrDefaultAsync(ct);
        var paid = repriced == 0 ? original.TotalRial : repriced;

        long credit = 0, branchRial = 0, site = 0;
        switch (kind)
        {
            case ReservationTerminalKind.BranchCancellation: credit = paid; break;
            case ReservationTerminalKind.CustomerCancellation:
                credit = PriceAndRefundPolicy.CustomerCancellation(b.StartsUtc, now, paid, terminal.Cancellation).WalletReturnRial;
                break; // No user-approved penalty split: leave the retained amount in escrow.
            case ReservationTerminalKind.NoShow:
                var split = PriceAndRefundPolicy.NoShow(paid, terminal.NoShowBranchBasisPoints, terminal.NoShowManualRefundBasisPoints, false);
                branchRial = split.BranchRial; site = split.PlatformRial; break;
            default: return new(ReservationTerminalOutcome.Invalid);
        }
        if (credit + branchRial + site == 0) return new(ReservationTerminalOutcome.NeedsReview);
        var escrow = await Account(LedgerAccountKind.OrderPrepayment, null, null, ct);
        var wallet = credit > 0 ? await Account(LedgerAccountKind.CustomerWallet, p.PayerId, null, ct) : null;
        var branch = branchRial > 0 ? await Account(LedgerAccountKind.BranchPayable, null, p.BranchId, ct) : null;
        var revenue = site > 0 ? await Account(LedgerAccountKind.PlatformRevenue, null, null, ct) : null;
        if (escrow is null || credit > 0 && wallet is null || branchRial > 0 && branch is null || site > 0 && revenue is null)
            return new(ReservationTerminalOutcome.NeedsReview);
        foreach (var account in new[] { escrow, wallet, branch, revenue }.OfType<Guid>().Distinct().Order())
            if (!await BookingAllocation.Lock(db, "LedgerAccounts", account, ct)) return new(ReservationTerminalOutcome.NeedsReview);
        var balance = await (from e in db.Set<LedgerEntry>() join d in db.Set<LedgerDocument>() on e.DocumentId equals d.Id
            where d.PurchaseId == p.Id && e.AccountId == escrow.Value select e).GroupBy(_ => 1)
            .Select(g => g.Sum(e => e.Side == EntrySide.Credit ? (decimal)e.AmountRial : -(decimal)e.AmountRial)).SingleOrDefaultAsync(ct);
        if (balance != paid) return new(ReservationTerminalOutcome.NeedsReview);

        var doc = new LedgerDocument { Id = Guid.NewGuid(), PurchaseId = p.Id, CreatedUtc = now, EventKey = key };
        db.Add(doc);
        var n = 1;
        void Line(Guid account, EntrySide side, long amount) => db.Add(new LedgerEntry
        { DocumentId = doc.Id, LineNumber = n++, AccountId = account, AmountRial = amount, Side = side });
        var released = credit + branchRial + site;
        if (released > 0) Line(escrow.Value, EntrySide.Debit, released);
        if (wallet is { } w) Line(w, EntrySide.Credit, credit);
        if (branch is { } a) Line(a, EntrySide.Credit, branchRial);
        if (revenue is { } rev) Line(rev, EntrySide.Credit, site);
        b.State = kind == ReservationTerminalKind.NoShow ? BookingState.NoShow : BookingState.Cancelled;
        foreach (var credential in await db.Set<EntryCredential>().Where(e => e.BookingId == b.Id && e.InvalidatedUtc == null).ToListAsync(ct))
            credential.InvalidatedUtc = now;
        if (actor is { } by)
            db.Add(new PurchaseCase { Id = Guid.NewGuid(), PurchaseId = p.Id, RequestedById = by, DecidedById = by,
                Kind = CaseKind.Cancellation, State = ReviewState.Accepted, OpenedUtc = now, ResolvedUtc = now, PrivateReason = reason?.Trim() ?? "" });
        db.Add(new OutboxEvent { Id = Guid.NewGuid(), EventKey = key, ContractName = "reservation-terminal",
            ContractVersion = 1, OccurredUtc = now, PayloadJson = JsonSerializer.Serialize(new
            { BookingId = b.Id, PurchaseId = p.Id, Kind = kind, WalletRial = credit, RetainedRial = paid - released }) });
        await db.SaveChangesAsync(ct);
        if (kind == ReservationTerminalKind.NoShow)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.NoShowTerms(BookingId,PurchaseId,DocumentId,PaidRial,BranchRate,RefundRate)
                VALUES ({b.Id},{p.Id},{doc.Id},{paid},{terminal.NoShowBranchBasisPoints},{terminal.NoShowManualRefundBasisPoints})
                """, ct);
        await tx.CommitAsync(ct);
        return new(ReservationTerminalOutcome.Recorded, credit, doc.Id);
    }

    private Task<Guid?> Account(LedgerAccountKind kind, Guid? customer, Guid? branch, CancellationToken ct) =>
        db.Set<LedgerAccount>().Where(a => a.Kind == kind && a.CustomerId == customer && a.BranchId == branch)
            .Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
}