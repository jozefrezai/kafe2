using System.Data;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public enum CheckoutReconciliationOutcome
{
    Missing, InvalidSnapshot, AwaitBankFunds, AwaitWalletHold, FinanceSetupMissing, NeedsReview,
    Confirmed, RefundedAfterRelease, WalletReleaseRequired, Replayed
}
public readonly record struct CheckoutReconciliation(CheckoutReconciliationOutcome Outcome, Guid? JournalId = null);

/// <summary>Internal worker: confirmed initial payment and booking, or late bank credit and wallet refund, commit together.</summary>
public sealed class CheckoutReconciliationWriter(KafeDbContext db, TimeProvider clock)
{
    private sealed record Target(Guid PurchaseId, Guid BookingId, Guid SeatId);

    public async Task<CheckoutReconciliation> ReconcileInitialAsync(Guid paymentId, CancellationToken ct = default)
    {
        if (paymentId == Guid.Empty) return new(CheckoutReconciliationOutcome.Missing);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh context per payment reconciliation.");
        var target = await (from p in db.Set<PurchasePayment>().AsNoTracking()
                           join x in db.Set<Purchase>().AsNoTracking() on p.PurchaseId equals x.Id
                           join b in db.Bookings.AsNoTracking() on x.BookingId equals b.Id
                           where p.Id == paymentId
                           select new Target(x.Id, b.Id, b.SeatResourceId)).SingleOrDefaultAsync(ct);
        if (target is null) return new(CheckoutReconciliationOutcome.Missing);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockAsync("SELECT Id FROM dbo.SeatResources WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", target.SeatId, ct) ||
            !await LockAsync("SELECT Id FROM dbo.Bookings WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", target.BookingId, ct) ||
            !await LockAsync("SELECT Id FROM dbo.Purchases WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", target.PurchaseId, ct) ||
            !await LockAsync("SELECT Id FROM dbo.PurchasePayments WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", paymentId, ct))
            return new(CheckoutReconciliationOutcome.Missing);

        var payment = await db.Set<PurchasePayment>().SingleAsync(x => x.Id == paymentId, ct);
        var purchase = await db.Set<Purchase>().SingleAsync(x => x.Id == target.PurchaseId, ct);
        var booking = await db.Bookings.SingleAsync(x => x.Id == target.BookingId, ct);
        if (payment.PurchaseId != purchase.Id || purchase.BookingId != booking.Id ||
            booking.SeatResourceId != target.SeatId || purchase.BranchId != booking.BranchId ||
            payment.IsOnsiteIncrease || payment.RequestedById != purchase.PayerId ||
            payment.TotalRial <= 0 || payment.TotalRial != purchase.PayableRial ||
            payment.NominalRial != purchase.NominalRial || payment.DiscountBasisPoints != purchase.DiscountBasisPoints)
            return new(CheckoutReconciliationOutcome.InvalidSnapshot);

        var eventKey = $"checkout:initial:{payment.Id:N}";
        var existing = await db.Set<LedgerDocument>().AsNoTracking().SingleOrDefaultAsync(x => x.EventKey == eventKey, ct);
        if (existing is not null) return new(CheckoutReconciliationOutcome.Replayed, existing.Id);
        if (payment.State is PaymentState.Received or PaymentState.Reversed)
            return new(CheckoutReconciliationOutcome.NeedsReview); // Inconsistent historical state; do not post a second time.

        var receipts = await db.Set<GatewayAttempt>().AsNoTracking().Where(x => x.PaymentId == paymentId &&
            (x.State == PaymentState.Received || x.FundsReceivedUtc != null)).ToListAsync(ct);
        if (receipts.Count > 1 || (payment.GatewayRial == 0 && receipts.Count != 0))
            return new(CheckoutReconciliationOutcome.NeedsReview);
        if (payment.GatewayRial > 0 &&
            (receipts.Count == 0 || receipts[0].State != PaymentState.Received || receipts[0].FundsReceivedUtc is null ||
            string.IsNullOrWhiteSpace(receipts[0].ProviderReference)))
            return new(CheckoutReconciliationOutcome.AwaitBankFunds);

        var now = clock.GetUtcNow();
        var honor = booking.State == BookingState.Held && booking.CustomerId == purchase.PayerId &&
            booking.StartsUtc > now && !await IsExpiredRestaurantInvitationAsync(booking, now, ct) &&
            !await HasCapacityConflictAsync(booking, ct);
        var stockChanges = new List<(MenuVariant Variant, int Quantity)>();
        if (honor && purchase.Kind == PurchaseKind.Preorder)
        {
            var items = await db.Set<PurchaseLine>().AsNoTracking().Where(l => l.PurchaseId == purchase.Id)
                .Select(l => new { l.MenuVariantId, l.Quantity, l.OptionsSnapshotJson }).ToListAsync(ct);
            if (items.Count == 0 || items.Any(l => l.MenuVariantId == null || l.Quantity <= 0))
                return new(CheckoutReconciliationOutcome.InvalidSnapshot);
            var needed = new Dictionary<Guid, long>();
            try
            {
                foreach (var line in items)
                {
                    var mainId = line.MenuVariantId!.Value;
                    needed[mainId] = checked(needed.GetValueOrDefault(mainId) + line.Quantity);
                    using var options = JsonDocument.Parse(line.OptionsSnapshotJson);
                    if (options.RootElement.ValueKind != JsonValueKind.Object)
                        return new(CheckoutReconciliationOutcome.InvalidSnapshot);
                    if (!options.RootElement.TryGetProperty("StockParts", out var parts)) continue; // historical direct line
                    if (parts.ValueKind != JsonValueKind.Array || parts.GetArrayLength() > 20)
                        return new(CheckoutReconciliationOutcome.InvalidSnapshot);
                    foreach (var part in parts.EnumerateArray())
                    {
                        if (part.ValueKind != JsonValueKind.Object || !part.TryGetProperty("VariantId", out var id) ||
                            id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var component) ||
                            component == Guid.Empty || component == mainId || !part.TryGetProperty("PerUnit", out var count) ||
                            count.ValueKind != JsonValueKind.Number || !count.TryGetInt32(out var perUnit) || perUnit is <1 or >1000)
                            return new(CheckoutReconciliationOutcome.InvalidSnapshot);
                        needed[component] = checked(needed.GetValueOrDefault(component) + (long)line.Quantity * perUnit);
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or OverflowException)
            { return new(CheckoutReconciliationOutcome.InvalidSnapshot); }
            foreach (var (id, quantity) in needed.OrderBy(x => x.Key))
            {
                if (!await BookingAllocation.Lock(db, "MenuVariants", id, ct)) { honor = false; break; }
                var item = await db.Set<MenuVariant>().SingleOrDefaultAsync(v => v.Id == id && v.BranchId == booking.BranchId, ct);
                if (item is null || quantity > int.MaxValue || item.StockOnHand is { } stock && stock < quantity)
                { honor = false; break; }
                if (item.StockOnHand is not null) stockChanges.Add((item, (int)quantity));
            }
        }
        if (!honor && booking.State is not (BookingState.Held or BookingState.Expired or BookingState.Cancelled or BookingState.NoShow))
            return new(CheckoutReconciliationOutcome.NeedsReview);
        if (!honor && payment.GatewayRial == 0)
            return new(CheckoutReconciliationOutcome.WalletReleaseRequired);

        var walletNeeded = payment.WalletRial > 0 || !honor;
        var wallet = walletNeeded ? await db.Set<LedgerAccount>().AsNoTracking().Where(a =>
            a.Kind == LedgerAccountKind.CustomerWallet && a.CustomerId == purchase.PayerId).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct) : null;
        var gateway = payment.GatewayRial > 0 ? await AccountAsync(LedgerAccountKind.GatewayClearing, ct) : null;
        var prepayment = honor ? await AccountAsync(LedgerAccountKind.OrderPrepayment, ct) : null;
        if ((walletNeeded && !wallet.HasValue) || (payment.GatewayRial > 0 && !gateway.HasValue) || (honor && !prepayment.HasValue))
            return new(CheckoutReconciliationOutcome.FinanceSetupMissing);

        foreach (var account in new[] { wallet, gateway, prepayment }.OfType<Guid>().Distinct().OrderBy(x => x))
            if (!await LockAsync("SELECT Id FROM dbo.LedgerAccounts WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", account, ct))
                return new(CheckoutReconciliationOutcome.FinanceSetupMissing);

        var hold = await db.Set<WalletHold>().SingleOrDefaultAsync(x => x.PaymentId == paymentId, ct);
        if (hold is not null && (hold.WalletAccountId != wallet || hold.AmountRial != payment.WalletRial))
            return new(CheckoutReconciliationOutcome.NeedsReview);
        if (honor && payment.WalletRial > 0)
        {
            if (hold is null || hold.ResolutionDocumentId is not null || hold.ReleasedUtc is not null)
                return new(CheckoutReconciliationOutcome.AwaitWalletHold);
            var confirmed = await db.Set<LedgerEntry>().Where(x => x.AccountId == wallet!.Value)
                .GroupBy(_ => 1).Select(g => g.Sum(x => x.Side == EntrySide.Credit ? (decimal)x.AmountRial : -(decimal)x.AmountRial))
                .SingleOrDefaultAsync(ct);
            var reserved = await db.Set<WalletHold>().Where(x => x.WalletAccountId == wallet!.Value && x.ResolutionDocumentId == null && x.ReleasedUtc == null)
                .GroupBy(_ => 1).Select(g => g.Sum(x => (decimal)x.AmountRial)).SingleOrDefaultAsync(ct);
            if (confirmed < reserved) return new(CheckoutReconciliationOutcome.NeedsReview);
        }

        var documentId = Guid.NewGuid();
        db.Add(new LedgerDocument { Id = documentId, EventKey = eventKey, PurchaseId = purchase.Id, CreatedUtc = now });
        var next = 1;
        void Line(Guid account, EntrySide side, long rial) => db.Add(new LedgerEntry
        { DocumentId = documentId, LineNumber = next++, AccountId = account, Side = side, AmountRial = rial });

        if (payment.GatewayRial > 0) Line(gateway!.Value, EntrySide.Debit, payment.GatewayRial);
        if (honor)
        {
            if (payment.WalletRial > 0) Line(wallet!.Value, EntrySide.Debit, payment.WalletRial);
            Line(prepayment!.Value, EntrySide.Credit, payment.TotalRial);
            foreach (var (variant, quantity) in stockChanges) variant.StockOnHand -= quantity;
            booking.State = BookingState.Confirmed;
            payment.State = PaymentState.Received;
            var timing = ReservationTerminalPolicy.Default.Timing;
            using (var snapshot = JsonDocument.Parse(purchase.PolicySnapshotJson))
                if (snapshot.RootElement.ValueKind == JsonValueKind.Object &&
                    snapshot.RootElement.TryGetProperty("TerminalPolicy", out var terminal) &&
                    terminal.Deserialize<ReservationTerminalPolicy>() is { } frozen && frozen.Valid())
                    timing = frozen.Timing;
            db.AddRange(new ScheduledJob { Id = Guid.NewGuid(), JobKey = $"booking-no-show:{booking.Id:N}",
                Kind = NoShowJobWorker.Kind, TargetId = booking.Id, NextAttemptUtc = booking.StartsUtc.AddMinutes(timing.NoShowMinutes),
                State = JobState.Pending }, new ScheduledJob { Id = Guid.NewGuid(), JobKey = $"booking-table-release:{booking.Id:N}",
                Kind = LateTableReleaseWriter.Kind, TargetId = booking.Id, NextAttemptUtc = booking.StartsUtc.AddMinutes(timing.ReleaseMinutes),
                State = JobState.Pending });
        }
        else
        {
            Line(wallet!.Value, EntrySide.Credit, payment.GatewayRial);
            db.Add(new PaymentRefund { Id = Guid.NewGuid(), PaymentId = payment.Id, BeneficiaryWalletId = wallet.Value,
                AmountRial = payment.GatewayRial, Source = FundingSource.Gateway, DocumentId = documentId, EventKey = eventKey });
            if (booking.State == BookingState.Held) booking.State = BookingState.Expired;
            payment.State = PaymentState.Reversed;
        }
        if (hold is { ResolutionDocumentId: null, ReleasedUtc: null }) hold.ResolutionDocumentId = documentId;
        var kind = honor ? "booking-funded" : "late-bank-credit-to-wallet";
        db.Add(new OutboxEvent { Id = Guid.NewGuid(), EventKey = $"{kind}:{payment.Id:N}", ContractName = kind, ContractVersion = 1,
            PayloadJson = JsonSerializer.Serialize(new { PaymentId = payment.Id, BookingId = booking.Id, DocumentId = documentId }),
            OccurredUtc = now });
        await db.SaveChangesAsync(ct);
        await db.Set<ScheduledJob>().Where(j => j.Kind == "checkout-hold-expiry" && j.TargetId == booking.Id &&
            (j.State == JobState.Pending || j.State == JobState.Leased))
            .ExecuteUpdateAsync(set => set.SetProperty(j => j.State, JobState.Completed).SetProperty(j => j.LeaseToken, (Guid?)null)
                .SetProperty(j => j.LeaseExpiresUtc, (DateTimeOffset?)null), ct);
        await tx.CommitAsync(ct);
        return new(honor ? CheckoutReconciliationOutcome.Confirmed : CheckoutReconciliationOutcome.RefundedAfterRelease, documentId);
    }

    private async Task<bool> IsExpiredRestaurantInvitationAsync(Booking booking, DateTimeOffset now, CancellationToken ct)
    {
        if (booking.HoldExpiresUtc is null || booking.HoldExpiresUtc > now)
            return false;
        // V1/V2 have no waitlist schema; preserve their ordinary held checkout behavior.
        var exists = await db.Database.SqlQueryRaw<int>(
            "SELECT CASE WHEN OBJECT_ID(N'v3.RestaurantWaitInvitations',N'U') IS NULL THEN 0 ELSE 1 END AS [Value]")
            .ToListAsync(ct);
        if (exists.Single() == 0) return false;
        return (await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
                SELECT 1 FROM v3.RestaurantWaitInvitations
                WHERE SourceHoldBookingId={booking.Id} AND BranchId={booking.BranchId} AND SeatId={booking.SeatResourceId}
                  AND ExpiresUtc<={now}
            ) THEN 1 ELSE 0 END AS [Value]
            """).ToListAsync(ct)).Single() == 1;
    }

    private Task<Guid?> AccountAsync(LedgerAccountKind kind, CancellationToken ct) =>
        db.Set<LedgerAccount>().AsNoTracking().Where(a => a.Kind == kind && a.BranchId == null && a.CustomerId == null)
            .Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);

    private async Task<bool> HasCapacityConflictAsync(Booking b, CancellationToken ct)
    {
        var released = LateTableReleaseWriter.ReleasedSlots(db);
        return await db.Bookings.AsNoTracking().AnyAsync(x => x.Id != b.Id && x.BranchId == b.BranchId &&
            x.SeatResourceId == b.SeatResourceId && x.StartsUtc < b.BlocksUntilUtc && b.StartsUtc < x.BlocksUntilUtc &&
            (x.State == BookingState.Held || x.State == BookingState.Confirmed && !released.Contains(x.Id) || x.State == BookingState.Arrived), ct)
        || await db.Set<BranchClosure>().AnyAsync(x => x.BranchId == b.BranchId &&
            (x.SeatResourceId == null || x.SeatResourceId == b.SeatResourceId) && x.StartsUtc < b.BlocksUntilUtc && b.StartsUtc < x.EndsUtc, ct)
        || await db.Set<SeatOccupancy>().AnyAsync(x => x.BranchId == b.BranchId && x.SeatResourceId == b.SeatResourceId &&
            x.StartsUtc < b.BlocksUntilUtc && b.StartsUtc < x.EndsUtc, ct);

    }
    private async Task<bool> LockAsync(string sql, Guid id, CancellationToken ct)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = sql;
        var p = cmd.CreateParameter();
        p.ParameterName = "@id"; p.DbType = DbType.Guid; p.Value = id; cmd.Parameters.Add(p);
        return await cmd.ExecuteScalarAsync(ct) is Guid;
    }
}



