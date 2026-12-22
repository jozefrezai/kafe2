using System.Data;
using System.Numerics;
using System.Text.Json;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public enum OrderClosingOutcome { Missing, NotFinal, HeldByDispute, PaymentPending, InvalidSnapshot, FinanceSetupMissing, Posted, Replayed }
public sealed record OrderClosingResult(OrderClosingOutcome Outcome, Guid? DocumentId = null, CompletedOrderSplit? Split = null);

/// <summary>Posts wallet return, branch payable, and site revenue together. It never sends a bank payout.</summary>
public sealed class OrderFinalizationWriter(KafeDbContext db, TimeProvider clock)
{
    private sealed class EffectiveReschedule
    {
        public Guid DocumentId { get; set; }
        public Guid SourcePaymentId { get; set; }
        public long EffectiveWalletRial { get; set; }
        public long EffectiveGatewayRial { get; set; }
        public long NewPayableRial { get; set; }
    }
    private sealed record Source(Guid Payment, FundingSource Kind, long Paid);
    private sealed record Allocation(Source Source, long Floor, BigInteger Remainder);

    public async Task<OrderClosingResult> PostFinalInvoiceAsync(Guid invoiceId, CancellationToken ct = default)
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh context for order closure.");
        var id = await db.Set<PurchaseInvoice>().AsNoTracking().Where(x => x.Id == invoiceId).Select(x => (Guid?)x.PurchaseId).SingleOrDefaultAsync(ct);
        if (id is null) return new(OrderClosingOutcome.Missing);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockAsync("SELECT Id FROM dbo.Purchases WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", id.Value, ct))
            return new(OrderClosingOutcome.Missing);
        var invoice = await db.Set<PurchaseInvoice>().AsNoTracking().SingleAsync(x => x.Id == invoiceId, ct);
        var purchase = await db.Set<Purchase>().AsNoTracking().SingleAsync(x => x.Id == id, ct);
        var booking = await db.Bookings.AsNoTracking().SingleAsync(x => x.Id == purchase.BookingId, ct);
        if (invoice.State == InvoiceState.Disputed || await db.Set<PurchaseCase>().AnyAsync(x => x.PurchaseId == id &&
            x.Kind == CaseKind.Dispute && x.State == ReviewState.Pending, ct))
            return new(OrderClosingOutcome.HeldByDispute);
        if (invoice.State != InvoiceState.Accepted || invoice.FinalizedAtUtc is null || booking.State != BookingState.Arrived ||
            !await db.Set<Visit>().AnyAsync(v => v.BookingId == booking.Id, ct))
            return new(OrderClosingOutcome.NotFinal);
        var eventKey = $"invoice:close:{invoiceId:N}";
        var existing = await db.Set<LedgerDocument>().AsNoTracking().SingleOrDefaultAsync(x => x.EventKey == eventKey, ct);
        if (existing is not null) return new(OrderClosingOutcome.Replayed, existing.Id);
        var zeroKey = $"invoice:zero-close:{invoiceId:N}";
        if (purchase.PayableRial == 0 && await db.Set<OutboxEvent>().AnyAsync(e => e.EventKey == zeroKey &&
            e.ContractName == "order-zero-due-closed", ct))
            return new(OrderClosingOutcome.Replayed);

        var paymentIds = await db.Set<PurchasePayment>().Where(p => p.PurchaseId == purchase.Id).Select(p => p.Id).OrderBy(p => p).ToListAsync(ct);
        foreach (var paymentId in paymentIds)
            await LockAsync("SELECT Id FROM dbo.PurchasePayments WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", paymentId, ct);
        var payments = await db.Set<PurchasePayment>().AsNoTracking().Where(p => p.PurchaseId == purchase.Id).ToListAsync(ct);
        if (payments.Any(p => p.State is PaymentState.Created or PaymentState.Verifying or PaymentState.Uncertain))
            return new(OrderClosingOutcome.PaymentPending);
        var counted = payments.Where(p => p.State == PaymentState.Received).ToArray();
        if (counted.Count(p => !p.IsOnsiteIncrease) != 1 ||
            counted.Any(p => !p.IsOnsiteIncrease && (p.DiscountBasisPoints != purchase.DiscountBasisPoints ||
                p.TotalRial != purchase.PayableRial || p.NominalRial != purchase.NominalRial)))
            return new(OrderClosingOutcome.InvalidSnapshot);

        if (purchase.PayableRial == 0)
        {
            // A fully free visit can include additional free claims authorized by
            // the trusted onsite policy. Each has its own nonfinancial proof.
            // Mixed paid/free funding is not enabled by this draft.
            var baseline=counted.Single(p=>!p.IsOnsiteIncrease);
            if (payments.Count != counted.Length || counted.Any(p=>p.TotalRial!=0) ||
                await db.Set<LedgerDocument>().AnyAsync(d=>d.PurchaseId==purchase.Id,ct) ||
                !await InitialCheckoutEvidence.IsConfirmedAsync(db,purchase,baseline,ct) ||
                await db.Database.SqlQuery<int>($"""
                    SELECT COUNT(*) AS [Value] FROM dbo.RescheduleApplied WHERE PurchaseId={purchase.Id}
                    """).AnyAsync(x => x > 0, ct))
                return new(OrderClosingOutcome.InvalidSnapshot);
            foreach(var extra in counted.Where(p=>p.IsOnsiteIncrease))
                if(!await ZeroDueOnsiteEvidence.IsConfirmedAsync(db,purchase,extra,ct))
                    return new(OrderClosingOutcome.InvalidSnapshot);
            CompletedOrderSplit zeroAmounts;
            try
            {
                using var snapshot = JsonDocument.Parse(purchase.PolicySnapshotJson);
                if (!snapshot.RootElement.TryGetProperty("CommissionBands", out var frozen) || frozen.ValueKind != JsonValueKind.Array)
                    return new(OrderClosingOutcome.InvalidSnapshot);
                var bands = frozen.Deserialize<MoneyBand[]>() ?? [];
                zeroAmounts = PriceAndRefundPolicy.CompleteUniformRateOrder(counted.Sum(p=>p.NominalRial), 0, invoice.NominalRial, bands);
            }
            catch (Exception ex) when (ex is ArgumentException or OverflowException or JsonException)
            { return new(OrderClosingOutcome.InvalidSnapshot); }
            // Closing a fully discounted visit is not a financial sale. Never manufacture a
            // zero ledger entry, wallet refund, payable, reward, or settlement obligation.
            db.Add(new OutboxEvent { Id = Guid.NewGuid(), EventKey = zeroKey, ContractName = "order-zero-due-closed",
                ContractVersion = 1, OccurredUtc = clock.GetUtcNow(),
                PayloadJson = JsonSerializer.Serialize(new { PurchaseId = purchase.Id, InvoiceId = invoiceId }) });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new(OrderClosingOutcome.Posted, Split: zeroAmounts);
        }

        if(counted.Any(p=>p.IsOnsiteIncrease && (p.DiscountBasisPoints is <0 or >=10_000 ||
            PriceAndRefundPolicy.ApplyDiscount(p.NominalRial,p.DiscountBasisPoints)!=p.TotalRial)))
            return new(OrderClosingOutcome.InvalidSnapshot);
        var fundKeys = counted.Select(p => $"checkout:{(p.IsOnsiteIncrease ? "increase" : "initial")}:{p.Id:N}").ToArray();
        if (await db.Set<LedgerDocument>().CountAsync(d => d.PurchaseId == purchase.Id && fundKeys.Contains(d.EventKey), ct) != counted.Length ||
            await db.Set<PaymentRefund>().AnyAsync(r => paymentIds.Contains(r.PaymentId), ct))
            return new(OrderClosingOutcome.PaymentPending);
        var adjusted = await db.Database.SqlQuery<EffectiveReschedule>($"""
            SELECT a.DocumentId,a.EffectiveWalletRial,a.EffectiveGatewayRial,q.NewPayableRial,q.SourcePaymentId
            FROM dbo.RescheduleApplied a JOIN dbo.RescheduleFinancialQuotes q
               ON a.OriginalBookingId=q.OriginalBookingId AND a.RequestId=q.RequestId
            WHERE a.PurchaseId={purchase.Id}
            """).SingleOrDefaultAsync(ct);
        if (adjusted is not null && (counted.Single(p => !p.IsOnsiteIncrease).Id != adjusted.SourcePaymentId ||
            (decimal)adjusted.EffectiveWalletRial + adjusted.EffectiveGatewayRial != adjusted.NewPayableRial ||
            !await db.Set<LedgerDocument>().AnyAsync(d => d.Id == adjusted.DocumentId && d.PurchaseId == purchase.Id, ct)))
            return new(OrderClosingOutcome.InvalidSnapshot);
        CompletedOrderSplit amounts;
        try
        {
            using var snapshot = JsonDocument.Parse(purchase.PolicySnapshotJson);
            if (!snapshot.RootElement.TryGetProperty("CommissionBands", out var frozen) || frozen.ValueKind != JsonValueKind.Array)
                return new(OrderClosingOutcome.InvalidSnapshot);
            var bands = frozen.Deserialize<MoneyBand[]>() ?? [];
            amounts = PriceAndRefundPolicy.CompleteUniformRateOrder(counted.Sum(p => p.NominalRial),
                adjusted is null ? counted.Sum(p => p.TotalRial) : checked(adjusted.NewPayableRial +
                      counted.Where(p => p.IsOnsiteIncrease).Sum(p => p.TotalRial)), invoice.NominalRial, bands);
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException or JsonException)
        { return new(OrderClosingOutcome.InvalidSnapshot); }

        if (amounts.PaidRial <= 0) return new(OrderClosingOutcome.InvalidSnapshot);
        var clearing = await AccountAsync(LedgerAccountKind.OrderPrepayment, null, null, ct);
        var branch = amounts.BranchRial > 0 ? await AccountAsync(LedgerAccountKind.BranchPayable, purchase.BranchId, null, ct) : null;
        var site = amounts.PlatformRial > 0 ? await AccountAsync(LedgerAccountKind.PlatformRevenue, null, null, ct) : null;
        var wallet = amounts.WalletReturnRial > 0 ? await AccountAsync(LedgerAccountKind.CustomerWallet, null, booking.CustomerId, ct) : null;
        if (!clearing.HasValue || (amounts.PlatformRial > 0 && !site.HasValue) || (amounts.BranchRial > 0 && !branch.HasValue) ||
            (amounts.WalletReturnRial > 0 && !wallet.HasValue))
            return new(OrderClosingOutcome.FinanceSetupMissing);

        foreach (var account in new[] { clearing, branch, site, wallet }.OfType<Guid>().Distinct().OrderBy(x => x))
            if (!await LockAsync("SELECT Id FROM dbo.LedgerAccounts WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", account, ct))
                return new(OrderClosingOutcome.FinanceSetupMissing);
        var escrow = await (from e in db.Set<LedgerEntry>().AsNoTracking()
            join d in db.Set<LedgerDocument>().AsNoTracking() on e.DocumentId equals d.Id
            where d.PurchaseId == purchase.Id && e.AccountId == clearing.Value
            select new { e.Side, e.AmountRial }).ToListAsync(ct);
        if (escrow.Aggregate(BigInteger.Zero, (sum, x) => sum + (x.Side == EntrySide.Credit ? (BigInteger)x.AmountRial : -(BigInteger)x.AmountRial))
            != amounts.PaidRial)
            return new(OrderClosingOutcome.PaymentPending);

        var documentId = Guid.NewGuid(); var now = clock.GetUtcNow();
        db.Add(new LedgerDocument { Id = documentId, EventKey = eventKey, PurchaseId = purchase.Id, CreatedUtc = now });
        var seq = 1;
        void Line(Guid account, EntrySide side, long rial) => db.Add(new LedgerEntry
        { DocumentId = documentId, LineNumber = seq++, AccountId = account, Side = side, AmountRial = rial });
        Line(clearing.Value, EntrySide.Debit, amounts.PaidRial);
        if (branch.HasValue) Line(branch.Value, EntrySide.Credit, amounts.BranchRial);
        if (site.HasValue) Line(site.Value, EntrySide.Credit, amounts.PlatformRial);
        if (wallet.HasValue)
        {
            Line(wallet.Value, EntrySide.Credit, amounts.WalletReturnRial);
            var nominalSources = adjusted is null
                ? counted.SelectMany(p => new[] { new Source(p.Id, FundingSource.Wallet, p.WalletRial), new Source(p.Id, FundingSource.Gateway, p.GatewayRial) })
                : new[] { new Source(adjusted.SourcePaymentId, FundingSource.Wallet, adjusted.EffectiveWalletRial),
                    new Source(adjusted.SourcePaymentId, FundingSource.Gateway, adjusted.EffectiveGatewayRial) }
                  .Concat(counted.Where(p => p.IsOnsiteIncrease).SelectMany(p =>
                    new[] { new Source(p.Id, FundingSource.Wallet, p.WalletRial), new Source(p.Id, FundingSource.Gateway, p.GatewayRial) }));
            var sources = nominalSources.Where(s => s.Paid > 0);
            foreach (var (source, rial) in DistributeRefund(sources, amounts.WalletReturnRial, amounts.PaidRial))
                db.Add(new PaymentRefund { Id = Guid.NewGuid(), PaymentId = source.Payment, Source = source.Kind,
                    AmountRial = rial, DocumentId = documentId, BeneficiaryWalletId = wallet.Value, EventKey = eventKey });
        }
        // This event records liability, not proof of provider clearing or approval for a bank transfer.
        db.Add(new OutboxEvent { Id = Guid.NewGuid(), EventKey = $"order-finance-closed:{invoiceId:N}",
            ContractName = "order-finance-closed", ContractVersion = 1, OccurredUtc = now,
            PayloadJson = JsonSerializer.Serialize(new { PurchaseId = purchase.Id, InvoiceId = invoiceId, DocumentId = documentId }) });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(OrderClosingOutcome.Posted, documentId, amounts);
    }

    private static IEnumerable<(Source source, long rial)> DistributeRefund(IEnumerable<Source> sources, long refund, long total)
    {
        var allocated = sources.Select(s =>
        {
            var floor = BigInteger.DivRem((BigInteger)refund * s.Paid, total, out var rem);
            return new Allocation(s, (long)floor, rem);
        }).OrderByDescending(a => a.Remainder).ThenBy(a => a.Source.Payment).ThenBy(a => a.Source.Kind).ToArray();
        var remainder = refund - allocated.Sum(a => a.Floor);
        for (var i=0; i<allocated.Length; i++)
        {
            var added = allocated[i].Floor + (i < remainder ? 1 : 0);
            if (added > 0) yield return (allocated[i].Source, added);
        }
    }

    private Task<Guid?> AccountAsync(LedgerAccountKind kind, Guid? branch, Guid? customer, CancellationToken ct) =>
        db.Set<LedgerAccount>().AsNoTracking().Where(a => a.Kind == kind && a.BranchId == branch && a.CustomerId == customer)
            .Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);

    private async Task<bool> LockAsync(string sql, Guid id, CancellationToken ct)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = sql;
        var p = cmd.CreateParameter(); p.ParameterName = "@id"; p.DbType = DbType.Guid; p.Value = id; cmd.Parameters.Add(p);
        return await cmd.ExecuteScalarAsync(ct) is Guid;
    }
}

