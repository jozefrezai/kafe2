using System.Data;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum RescheduleQuoteOutcome { Missing, Invalid, Forbidden, Expired, Changed, Accepted, Replayed, RequiresAcceptance, FinanceSetupMissing, WalletInsufficient, Moved, GatewayStarted, GatewayPending }
public enum RescheduleDifferenceAction { None, Collect, CreditWallet }
public sealed record RescheduleFinancialQuote(RescheduleQuoteOutcome Outcome,
    long? OldPayableRial = null, long? NewPayableRial = null, long? DifferenceRial = null,
    RescheduleDifferenceAction Action = RescheduleDifferenceAction.None, Guid? DestinationId = null, Guid? GatewayPaymentId = null);

/// <summary>Records the original payer's consent to a frozen amount. It cannot change a seat or a balance.</summary>
public sealed class RescheduleQuoteWriter(KafeDbContext db, TimeProvider clock)
{
    private sealed class QuoteRow
    {
        public Guid RequestId { get; set; }
        public Guid TargetBookingId { get; set; }
        public Guid TargetOfferId { get; set; }
        public Guid PurchaseId { get; set; }
        public Guid SourcePaymentId { get; set; }
        public byte[] SourceVersion { get; set; } = [];
        public byte[] TargetVersion { get; set; } = [];
        public byte[] OfferVersion { get; set; } = [];
        public long NominalRial { get; set; }
        public long OldPayableRial { get; set; }
        public long NewPayableRial { get; set; }
        public long DifferenceRial { get; set; }
        public int NewDiscountBasisPoints { get; set; }
        public DateTimeOffset? AcceptedUtc { get; set; }
    }

    public Task<RescheduleFinancialQuote> AcceptAsync(Guid customer, Guid originalId, Guid requestId,
        long acknowledgedDifferenceRial, CancellationToken ct = default) =>
        EvaluateAsync(customer, originalId, requestId, acknowledgedDifferenceRial, false, false, null, ct);

    // Transport is deliberately wallet-only and is not exposed as a network endpoint.
    public Task<RescheduleFinancialQuote> ApplyWalletAsync(Guid customer, Guid originalId, Guid requestId,
        long acknowledgedDifferenceRial, CancellationToken ct = default) =>
        EvaluateAsync(customer, originalId, requestId, acknowledgedDifferenceRial, true, false, null, ct);

    public Task<RescheduleFinancialQuote> BeginSimulatedGatewayAsync(Guid customer, Guid originalId, Guid requestId,
        long acknowledgedDifferenceRial, CancellationToken ct = default) =>
        EvaluateAsync(customer, originalId, requestId, acknowledgedDifferenceRial, false, true, null, ct);

    internal Task<RescheduleFinancialQuote> ApplyGatewayAsync(Guid customer, Guid originalId, Guid requestId,
        long acknowledgedDifferenceRial, Guid gatewayId, CancellationToken ct) =>
        EvaluateAsync(customer, originalId, requestId, acknowledgedDifferenceRial, false, false, gatewayId, ct);

    private async Task<RescheduleFinancialQuote> EvaluateAsync(Guid customer, Guid originalId, Guid requestId,
        long acknowledgedDifferenceRial, bool postWallet, bool startGateway, Guid? gatewayId, CancellationToken ct)
    {
        if (customer == Guid.Empty || originalId == Guid.Empty || requestId == Guid.Empty)
            return new(RescheduleQuoteOutcome.Invalid);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh quote context.");
        var ids = await Read(originalId, requestId, ct);
        if (ids is null) return new(RescheduleQuoteOutcome.Missing);
        var original = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == originalId, ct);
        var target = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == ids.TargetBookingId, ct);
        if (original.CustomerId != customer) return new(RescheduleQuoteOutcome.Forbidden);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", customer, ct) ||
            !await BookingAllocation.Lock(db, "Branches", original.BranchId, ct) ||
            !await BookingAllocation.Lock(db, "BranchOffers", ids.TargetOfferId, ct))
            return new(RescheduleQuoteOutcome.Changed);
        foreach (var seat in new[] { original.SeatResourceId, target.SeatResourceId }.Distinct().Order())
            if (!await BookingAllocation.Lock(db, "SeatResources", seat, ct))
                return new(RescheduleQuoteOutcome.Changed);
        foreach (var booking in new[] { originalId, target.Id }.Order())
            if (!await BookingAllocation.Lock(db, "Bookings", booking, ct))
                return new(RescheduleQuoteOutcome.Changed);
        if (!await BookingAllocation.Lock(db, "Purchases", ids.PurchaseId, ct) ||
            !await BookingAllocation.Lock(db, "PurchasePayments", ids.SourcePaymentId, ct))
            return new(RescheduleQuoteOutcome.Changed);

        var q = (await Read(originalId, requestId, ct))!;
        var source = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == originalId, ct);
        var dest = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == q.TargetBookingId, ct);
        var owner = await db.Set<Purchase>().AsNoTracking().SingleAsync(p => p.Id == q.PurchaseId, ct);
        if (source.CustomerId != customer || dest.CustomerId != customer || owner.PayerId != customer)
            return new(RescheduleQuoteOutcome.Forbidden);
        var relatedGateway = await SimulatedRescheduleReceipt.FindForQuote(db, originalId, requestId, ct);
        if (gatewayId is { } given)
        {
            if (relatedGateway is null || relatedGateway.Id != given || relatedGateway.PayerId != customer ||
                relatedGateway.ExpectedRial != q.DifferenceRial || q.DifferenceRial <= 0 ||
                !await BookingAllocation.Lock(db, "RescheduleGatewayReceipts", given, ct))
                return new(RescheduleQuoteOutcome.Invalid);
            relatedGateway = (await SimulatedRescheduleReceipt.Find(db, given, ct))!;
            if (relatedGateway.Disposition is not null) return new(RescheduleQuoteOutcome.Replayed);
            if (relatedGateway.State != (int)PaymentState.Received || relatedGateway.ObservedUtc is null)
                return new(RescheduleQuoteOutcome.GatewayPending);
        }
        else if (postWallet && (relatedGateway is not null || await SimulatedRescheduleReceipt.IsPending(db, owner.Id, ct)))
            return new(RescheduleQuoteOutcome.GatewayPending);
        var applied = await db.Database.SqlQuery<Guid>($"""
            SELECT RequestId AS [Value] FROM dbo.RescheduleApplied WHERE PurchaseId={owner.Id}
            """).SingleOrDefaultAsync(ct);
        if (applied != Guid.Empty)
        {
            if (applied == requestId && acknowledgedDifferenceRial == q.DifferenceRial && postWallet)
                return new(RescheduleQuoteOutcome.Replayed, q.OldPayableRial, q.NewPayableRial, q.DifferenceRial,
                    q.DifferenceRial > 0 ? RescheduleDifferenceAction.Collect : RescheduleDifferenceAction.CreditWallet, dest.Id);
            return new(RescheduleQuoteOutcome.Changed);
        }
        var now = clock.GetUtcNow();
        if (source.State != BookingState.Confirmed || dest.State != BookingState.Held ||
            dest.HoldExpiresUtc is not { } expires || expires <= now || source.StartsUtc <= now || dest.StartsUtc <= now)
            return new(RescheduleQuoteOutcome.Expired);
        if (!await PreorderRescheduleCheck.IsAvailableAsync(db, owner, dest.StartsUtc, now, ct))
            return new(RescheduleQuoteOutcome.Changed);
        if (!source.Version.SequenceEqual(q.SourceVersion) || !dest.Version.SequenceEqual(q.TargetVersion) ||
            source.BranchId != original.BranchId || dest.BranchId != original.BranchId ||
            source.SeatResourceId != original.SeatResourceId || dest.SeatResourceId != target.SeatResourceId ||
            owner.BookingId != originalId || owner.NominalRial != q.NominalRial || owner.PayableRial != q.OldPayableRial ||
            q.NewPayableRial - q.OldPayableRial != q.DifferenceRial || acknowledgedDifferenceRial != q.DifferenceRial ||
            await db.Set<BookingTransfer>().AnyAsync(t => t.BookingId == source.Id && t.State == ReviewState.Pending, ct) ||
            await db.Set<BookingExtension>().AnyAsync(e => e.BookingId == source.Id &&
                (e.State == ReviewState.Pending || e.State == ReviewState.Accepted), ct) ||
            await db.Set<PurchaseInvoice>().AnyAsync(i => i.PurchaseId == owner.Id, ct) ||
            await db.Set<PurchaseCase>().AnyAsync(i => i.PurchaseId == owner.Id && i.State == ReviewState.Pending, ct))
            return new(RescheduleQuoteOutcome.Changed);

        var offer = await db.Set<BranchOffer>().AsNoTracking().SingleAsync(o => o.Id == q.TargetOfferId, ct);
        var payment = await db.Set<PurchasePayment>().AsNoTracking().SingleAsync(p => p.Id == q.SourcePaymentId, ct);
        if (offer.BranchId != dest.BranchId || !offer.Version.SequenceEqual(q.OfferVersion) || offer.StoppedUtc is not null ||
            offer.DiscountBasisPoints != q.NewDiscountBasisPoints ||
            PriceAndRefundPolicy.ApplyDiscount(q.NominalRial, q.NewDiscountBasisPoints) != q.NewPayableRial ||
            payment.PurchaseId != owner.Id || payment.RequestedById != customer || payment.State != PaymentState.Received ||
            payment.TotalRial != q.OldPayableRial ||
            !await db.Set<LedgerDocument>().AnyAsync(d => d.PurchaseId == owner.Id &&
                 d.EventKey == $"checkout:initial:{payment.Id:N}", ct))
            return new(RescheduleQuoteOutcome.Changed);
        if (await ConflictsAsideFromOriginal(source.Id, dest, ct) ||
            !await BookingAllocation.IsOpen(db, dest.BranchId, dest.StartsUtc, dest.VisitEndsUtc, ct))
            return new(RescheduleQuoteOutcome.Changed);
        if (startGateway)
        {
            if (q.AcceptedUtc is null) return new(RescheduleQuoteOutcome.RequiresAcceptance);
            if (q.DifferenceRial <= 0) return new(RescheduleQuoteOutcome.Invalid);
            if (relatedGateway is not null) return new(RescheduleQuoteOutcome.Replayed, GatewayPaymentId: relatedGateway.Id);
            if (await SimulatedRescheduleReceipt.IsPending(db, owner.Id, ct)) return new(RescheduleQuoteOutcome.GatewayPending);
            var id = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.RescheduleGatewayReceipts (Id,OriginalBookingId,RequestId,PurchaseId,PayerId,ExpectedRial,StartedUtc,State)
                VALUES ({id},{source.Id},{q.RequestId},{owner.Id},{customer},{q.DifferenceRial},{now},2)
                """, ct);
            await tx.CommitAsync(ct);
            return new(RescheduleQuoteOutcome.GatewayStarted, q.OldPayableRial, q.NewPayableRial, q.DifferenceRial,
                RescheduleDifferenceAction.Collect, dest.Id, id);
        }
        if (postWallet || gatewayId is not null) return await MoveAndPostAsync(tx, q, source, dest, owner, payment, now, gatewayId, ct);
        var result = new RescheduleFinancialQuote(q.AcceptedUtc.HasValue ? RescheduleQuoteOutcome.Replayed : RescheduleQuoteOutcome.Accepted,
            q.OldPayableRial, q.NewPayableRial, q.DifferenceRial,
            q.DifferenceRial switch { > 0 => RescheduleDifferenceAction.Collect, < 0 => RescheduleDifferenceAction.CreditWallet,
                _ => RescheduleDifferenceAction.None }, dest.Id);
        if (q.AcceptedUtc is not null) return result;
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.RescheduleFinancialQuotes SET AcceptedUtc={now}
            WHERE OriginalBookingId={originalId} AND RequestId={requestId} AND AcceptedUtc IS NULL
            """, ct) != 1) return new(RescheduleQuoteOutcome.Changed);
        await tx.CommitAsync(ct);
        return result;
    }

    private async Task<RescheduleFinancialQuote> MoveAndPostAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
        QuoteRow q, Booking source, Booking dest, Purchase purchase, PurchasePayment payment, DateTimeOffset now, Guid? gatewayId, CancellationToken ct)
    {
        if (q.AcceptedUtc is null) return new(RescheduleQuoteOutcome.RequiresAcceptance);
        if (q.DifferenceRial == 0) return new(RescheduleQuoteOutcome.Invalid);
        if (await db.Set<PurchasePayment>().CountAsync(p => p.PurchaseId == purchase.Id, ct) != 1 ||
            await db.Set<PaymentRefund>().AnyAsync(r => r.PaymentId == payment.Id, ct))
            return new(RescheduleQuoteOutcome.Changed);
        var wallet = await db.Set<LedgerAccount>().Where(a => gatewayId == null
            ? a.Kind == LedgerAccountKind.CustomerWallet && a.CustomerId == source.CustomerId
            : a.Kind == LedgerAccountKind.GatewayClearing && a.CustomerId == null && a.BranchId == null)
            .Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
        var clearing = await db.Set<LedgerAccount>().Where(a => a.Kind == LedgerAccountKind.OrderPrepayment &&
            a.CustomerId == null && a.BranchId == null).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
        if (wallet is null || clearing is null) return new(RescheduleQuoteOutcome.FinanceSetupMissing);
        foreach (var id in new[] { wallet.Value, clearing.Value }.Order())
            if (!await BookingAllocation.Lock(db, "LedgerAccounts", id, ct)) return new(RescheduleQuoteOutcome.FinanceSetupMissing);
        var escrow = await (from e in db.Set<LedgerEntry>() join d in db.Set<LedgerDocument>() on e.DocumentId equals d.Id
            where d.PurchaseId == purchase.Id && e.AccountId == clearing.Value
            select e).GroupBy(_ => 1).Select(g => g.Sum(e => e.Side == EntrySide.Credit ?
                (decimal)e.AmountRial : -(decimal)e.AmountRial)).SingleOrDefaultAsync(ct);
        if (escrow != q.OldPayableRial) return new(RescheduleQuoteOutcome.Changed);
        if (q.DifferenceRial > 0 && gatewayId is null)
        {
            var balance = await db.Set<LedgerEntry>().Where(e => e.AccountId == wallet.Value).GroupBy(_ => 1)
                .Select(g => g.Sum(e => e.Side == EntrySide.Credit ? (decimal)e.AmountRial : -(decimal)e.AmountRial)).SingleOrDefaultAsync(ct);
            var held = await db.Set<WalletHold>().Where(h => h.WalletAccountId == wallet.Value && h.ResolutionDocumentId == null &&
                h.ReleasedUtc == null).GroupBy(_ => 1).Select(g => g.Sum(h => (decimal)h.AmountRial)).SingleOrDefaultAsync(ct);
            if (balance - held < q.DifferenceRial) return new(RescheduleQuoteOutcome.WalletInsufficient);
        }
        // Keep the original funding records. A refund proportionally lowers the effective source amounts;
        // a top-up contributes new effective wallet funds, with the adjustment document as evidence.
        var effectiveWallet = q.DifferenceRial > 0 ? checked(payment.WalletRial + (gatewayId is null ? q.DifferenceRial : 0))
            : (long)(((System.Numerics.BigInteger)payment.WalletRial * q.NewPayableRial * 2 + q.OldPayableRial) /
                (2 * (System.Numerics.BigInteger)q.OldPayableRial));
        var effectiveGateway = q.NewPayableRial - effectiveWallet;
        var eventKey = $"reschedule-{(gatewayId is null ? "wallet" : "gateway")}:{source.Id:N}:{q.RequestId:N}";
        var ledger = new LedgerDocument { Id = Guid.NewGuid(), PurchaseId = purchase.Id, EventKey = eventKey, CreatedUtc = now };
        var amount = Math.Abs(q.DifferenceRial);
        var collect = q.DifferenceRial > 0;
        db.AddRange(ledger,
            new LedgerEntry { DocumentId = ledger.Id, LineNumber = 1, AccountId = collect ? wallet.Value : clearing.Value,
                Side = EntrySide.Debit, AmountRial = amount },
            new LedgerEntry { DocumentId = ledger.Id, LineNumber = 2, AccountId = collect ? clearing.Value : wallet.Value,
                Side = EntrySide.Credit, AmountRial = amount });
        db.Attach(source);
        db.Attach(dest);
        source.SeatResourceId = dest.SeatResourceId;
        source.StartsUtc = dest.StartsUtc;
        source.VisitEndsUtc = dest.VisitEndsUtc;
        source.BlocksUntilUtc = dest.BlocksUntilUtc;
        dest.State = BookingState.Transferred;
        await LateTableReleaseWriter.ReclaimAsync(db, source.Id, now, ct);
        await NoShowJobWorker.ShiftAsync(db, source.Id, source.StartsUtc, purchase.PolicySnapshotJson, null, ct);
        var codes = await db.Set<EntryCredential>().Where(code => code.BookingId == source.Id && code.InvalidatedUtc == null &&
            code.ExpiresUtc > now).ToListAsync(ct);
        foreach (var code in codes) code.ExpiresUtc = source.StartsUtc.AddMinutes(60);
        db.Add(new OutboxEvent { Id = Guid.NewGuid(), EventKey = eventKey, ContractName = gatewayId is null ? "reschedule-wallet-applied" : "reschedule-gateway-applied",
            ContractVersion = 1, OccurredUtc = now, PayloadJson = System.Text.Json.JsonSerializer.Serialize(new
            { BookingId = source.Id, DestinationId = dest.Id, DocumentId = ledger.Id }) });
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.RescheduleApplied (PurchaseId,OriginalBookingId,RequestId,TargetOfferId,DocumentId,EffectiveWalletRial,EffectiveGatewayRial)
            VALUES ({purchase.Id},{source.Id},{q.RequestId},{q.TargetOfferId},{ledger.Id},{effectiveWallet},{effectiveGateway})
            """, ct);
        if (gatewayId is { } settled)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.RescheduleGatewayReceipts SET DocumentId={ledger.Id},Disposition=1 WHERE Id={settled}
                """, ct);
        await db.Set<ScheduledJob>().Where(j => j.Kind == "reschedule-hold-expiry" && j.TargetId == dest.Id &&
            (j.State == JobState.Pending || j.State == JobState.Leased))
            .ExecuteUpdateAsync(b => b.SetProperty(j => j.State, JobState.Completed).SetProperty(j => j.LeaseToken, (Guid?)null)
                .SetProperty(j => j.LeaseExpiresUtc, (DateTimeOffset?)null), ct);
        await tx.CommitAsync(ct);
        return new(RescheduleQuoteOutcome.Moved, q.OldPayableRial, q.NewPayableRial, q.DifferenceRial,
            collect ? RescheduleDifferenceAction.Collect : RescheduleDifferenceAction.CreditWallet, dest.Id);
    }

    private Task<QuoteRow?> Read(Guid id, Guid request, CancellationToken ct) => db.Database.SqlQuery<QuoteRow>($"""
        SELECT q.RequestId,h.TargetBookingId,h.TargetOfferId,q.PurchaseId,q.SourcePaymentId,q.SourceVersion,q.TargetVersion,q.OfferVersion,
          q.NominalRial,q.OldPayableRial,q.NewPayableRial,h.DifferenceRial,q.NewDiscountBasisPoints,q.AcceptedUtc
        FROM dbo.RescheduleFinancialQuotes q JOIN dbo.RescheduleHolds h ON q.OriginalBookingId=h.OriginalBookingId AND q.RequestId=h.RequestId
        WHERE q.OriginalBookingId={id} AND q.RequestId={request}
        """).SingleOrDefaultAsync(ct);

    private async Task<bool> ConflictsAsideFromOriginal(Guid originalId, Booking dest, CancellationToken ct)
    {
        var seat = dest.SeatResourceId; var branch = dest.BranchId; var start = dest.StartsUtc; var end = dest.BlocksUntilUtc;
        var released = LateTableReleaseWriter.ReleasedSlots(db);
        return await db.Bookings.AnyAsync(b => b.Id != dest.Id && b.Id != originalId && b.BranchId == branch &&
            b.SeatResourceId == seat && b.StartsUtc < end && start < b.BlocksUntilUtc &&
            (b.State == BookingState.Held || b.State == BookingState.Confirmed && !released.Contains(b.Id) || b.State == BookingState.Arrived), ct) ||
            await db.Set<BranchClosure>().AnyAsync(b => b.BranchId == branch && (b.SeatResourceId == null || b.SeatResourceId == seat) &&
                b.StartsUtc < end && start < b.EndsUtc, ct) ||
            await db.Set<SeatOccupancy>().AnyAsync(b => b.BranchId == branch && b.SeatResourceId == seat &&
                b.StartsUtc < end && start < b.EndsUtc, ct);
    }
}
