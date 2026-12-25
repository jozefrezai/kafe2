using System.Data;
using System.Text.Json;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

// The composition root supplies senior-manager policy, never a customer request.
public sealed record OnsiteIncreasePolicy(bool Enabled = false, int MaximumCount = 2,
    long MaximumNominalRial = 1_000_000, int MaximumMinutesFromArrival = 60,
    int? DiscountBasisPoints = null);
public enum OnsiteIncreaseOutcome { Missing, Invalid, Disabled, Forbidden, WindowClosed, RateUnsupported, LimitReached,
    EarlierPaymentPending, Started, ChangedRequest, Replayed, AwaitBank, Declined, Posted, WalletCredited, NeedsReview }
public sealed record OnsiteIncreaseResult(OnsiteIncreaseOutcome Outcome, Guid? PaymentId = null, Guid? AttemptId = null,
    long GatewayRial = 0, Guid? JournalId = null);

public sealed class OnsiteIncreaseWriter(KafeDbContext db, TimeProvider clock, OnsiteIncreasePolicy policy)
{
    internal const string SimulatedProvider = "synthetic-onsite";

    public Task<OnsiteIncreaseResult> StartAsync(Guid customer, Guid purchaseId, Guid requestId, long nominalRial,
        CancellationToken ct = default) => StartCoreAsync(customer,purchaseId,requestId,nominalRial,false,ct);

    // Independent non-financial claim, only when the trusted manager policy
    // enables onsite increases and the original visit and extra amount are both 100% free.
    // No HTTP route or real payment/gateway is enabled here.
    public Task<OnsiteIncreaseResult> ClaimZeroDueAsync(Guid customer,Guid purchaseId,Guid requestId,long nominalRial,
        CancellationToken ct=default) => StartCoreAsync(customer,purchaseId,requestId,nominalRial,true,ct);

    private async Task<OnsiteIncreaseResult> StartCoreAsync(Guid customer, Guid purchaseId, Guid requestId, long nominalRial,
        bool zeroDueClaim,CancellationToken ct)
    {
        if (customer == Guid.Empty || purchaseId == Guid.Empty || requestId == Guid.Empty || nominalRial <= 0)
            return new(OnsiteIncreaseOutcome.Invalid);
        ValidatePolicy();
        if (!policy.Enabled) return new(OnsiteIncreaseOutcome.Disabled);
        EnsureFresh();
        var id = await db.Set<Purchase>().AsNoTracking().Where(p => p.Id == purchaseId).Select(p => (Guid?)p.BookingId).SingleOrDefaultAsync(ct);
        if (id is null) return new(OnsiteIncreaseOutcome.Missing);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockOrder(id.Value, purchaseId, ct)) return new(OnsiteIncreaseOutcome.Missing);
        var order = await db.Set<Purchase>().AsNoTracking().SingleAsync(p => p.Id == purchaseId, ct);
        var booking = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == id, ct);
        if (booking.CustomerId != customer || order.PayerId != customer) return new(OnsiteIncreaseOutcome.Forbidden);
        var prior = await db.Set<PurchasePayment>().AsNoTracking().SingleOrDefaultAsync(p => p.PurchaseId == order.Id &&
            p.RequestKey == requestId, ct);
        if (prior is not null)
        {
            if (!prior.IsOnsiteIncrease || prior.NominalRial != nominalRial ||
                zeroDueClaim != (prior.TotalRial==0))return new(OnsiteIncreaseOutcome.ChangedRequest);
            if(zeroDueClaim)
                return await ZeroDueOnsiteEvidence.IsConfirmedAsync(db,order,prior,ct)
                    ?new(OnsiteIncreaseOutcome.Replayed,prior.Id):new(OnsiteIncreaseOutcome.NeedsReview);
            var priorAttempt = await db.Set<GatewayAttempt>().AsNoTracking().Where(a => a.PaymentId == prior.Id)
                .Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
            return new(OnsiteIncreaseOutcome.Replayed, prior.Id, priorAttempt, prior.GatewayRial);
        }
        var now = clock.GetUtcNow();
        if (!await WindowOpen(booking, order.Id, now, ct)) return new(OnsiteIncreaseOutcome.WindowClosed);
        var adjustedRate = await db.Database.SqlQuery<int?>($"""
            SELECT q.NewDiscountBasisPoints AS [Value] FROM dbo.RescheduleApplied a
             JOIN dbo.RescheduleFinancialQuotes q ON a.OriginalBookingId=q.OriginalBookingId AND a.RequestId=q.RequestId
            WHERE a.PurchaseId={order.Id}
            """).SingleOrDefaultAsync(ct);
        var rate = policy.DiscountBasisPoints ?? adjustedRate ?? order.DiscountBasisPoints;
        var existing = await db.Set<PurchasePayment>().AsNoTracking().Where(p => p.PurchaseId == order.Id).ToListAsync(ct);
        var baselines=existing.Where(p=>!p.IsOnsiteIncrease&&p.State==PaymentState.Received).ToArray();
        if(baselines.Length!=1||baselines[0].TotalRial!=order.PayableRial)return new(OnsiteIncreaseOutcome.NeedsReview);
        var baseline=baselines[0];
        if(zeroDueClaim){
            if(order.PayableRial!=0||rate!=10_000||adjustedRate is not null)return new(OnsiteIncreaseOutcome.RateUnsupported);
            if(await db.Set<LedgerDocument>().AnyAsync(d=>d.PurchaseId==order.Id,ct)||
                !await InitialCheckoutEvidence.IsConfirmedAsync(db,order,baseline,ct))return new(OnsiteIncreaseOutcome.NeedsReview);
        }else{
            // Preserve the established positive-money increase workflow. Mixed
            // paid/free visits are not activated by this limited internal path.
            if(rate>=10_000||order.PayableRial==0)return new(OnsiteIncreaseOutcome.RateUnsupported);
            if(!await db.Set<LedgerDocument>().AnyAsync(d=>d.PurchaseId==order.Id&&d.EventKey==$"checkout:initial:{baseline.Id:N}",ct))
                return new(OnsiteIncreaseOutcome.NeedsReview);
        }
        if (existing.Any(p => p.IsOnsiteIncrease && p.State is PaymentState.Created or PaymentState.Verifying or PaymentState.Uncertain))
            return new(OnsiteIncreaseOutcome.EarlierPaymentPending);
        var paid = existing.Where(p => p.IsOnsiteIncrease && p.State == PaymentState.Received).ToArray();
        if (paid.Length >= policy.MaximumCount || paid.Sum(p => (decimal)p.NominalRial) + nominalRial > policy.MaximumNominalRial)
            return new(OnsiteIncreaseOutcome.LimitReached);
        if(zeroDueClaim)
            foreach(var extra in paid)
                if(!await ZeroDueOnsiteEvidence.IsConfirmedAsync(db,order,extra,ct))
                    return new(OnsiteIncreaseOutcome.NeedsReview);
        var payable = PriceAndRefundPolicy.ApplyDiscount(nominalRial, rate);
        if(zeroDueClaim ? payable!=0 : payable==0)return new(OnsiteIncreaseOutcome.Invalid);
        var pay = new PurchasePayment { Id = Guid.NewGuid(), PurchaseId = order.Id, RequestedById = customer,
            RequestKey = requestId, IsOnsiteIncrease = true, NominalRial = nominalRial, DiscountBasisPoints = rate,
            GatewayRial = payable, TotalRial = payable, State = zeroDueClaim?PaymentState.Received:PaymentState.Verifying };
        if(zeroDueClaim){
            if(!ZeroDueOnsiteEvidence.IsExact(order,pay))return new(OnsiteIncreaseOutcome.Invalid);
            db.Add(pay);
            AddEvent("onsite-zero-due-confirmed",pay,now);
            await db.SaveChangesAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.ZeroDueOnsiteProofs(PaymentId,PurchaseId,BookingId,RecordedUtc)
                VALUES({pay.Id},{order.Id},{booking.Id},{now})
                """,ct);
            await tx.CommitAsync(ct);
            return new(OnsiteIncreaseOutcome.Posted,pay.Id);
        }
        var attempt = new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = pay.Id, ProviderCode = SimulatedProvider,
            RequestReference = pay.Id.ToString("N"), State = PaymentState.Verifying, StartedUtc = now };
        db.AddRange(pay, attempt);
        db.Add(new OutboxEvent
        {
            Id = Guid.NewGuid(), EventKey = $"onsite-increase-started:{pay.Id:N}", ContractName = "onsite-increase-started",
            ContractVersion = 2, OccurredUtc = now, PayloadJson = JsonSerializer.Serialize(new
            {
                PaymentId = pay.Id, pay.PurchaseId, pay.TotalRial, policy.MaximumMinutesFromArrival
            })
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(OnsiteIncreaseOutcome.Started, pay.Id, attempt.Id, payable);
    }

    // Only persisted server inquiry results can reach the ledger. This is not a public endpoint.
    public async Task<OnsiteIncreaseResult> ReconcileAsync(Guid paymentId, CancellationToken ct = default)
    {
        ValidatePolicy();
        EnsureFresh();
        var target = await (from p in db.Set<PurchasePayment>().AsNoTracking()
            join o in db.Set<Purchase>().AsNoTracking() on p.PurchaseId equals o.Id
            where p.Id == paymentId && p.IsOnsiteIncrease select new { o.Id, o.BookingId }).SingleOrDefaultAsync(ct);
        if (target is null) return new(OnsiteIncreaseOutcome.Missing);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockOrder(target.BookingId, target.Id, ct) || !await BookingAllocation.Lock(db, "PurchasePayments", paymentId, ct))
            return new(OnsiteIncreaseOutcome.Missing);
        var order = await db.Set<Purchase>().AsNoTracking().SingleAsync(p => p.Id == target.Id, ct);
        var payment = await db.Set<PurchasePayment>().SingleAsync(p => p.Id == paymentId, ct);
        var booking = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == target.BookingId, ct);
        var attempts = await db.Set<GatewayAttempt>().AsNoTracking().Where(a => a.PaymentId == paymentId).Take(2).ToListAsync(ct);
        if (attempts.Count != 1 || attempts[0].ProviderCode != SimulatedProvider || payment.PurchaseId != order.Id ||
            payment.RequestedById != order.PayerId || !payment.IsOnsiteIncrease || payment.WalletRial != 0 ||
            payment.GatewayRial != payment.TotalRial || payment.TotalRial <= 0 || payment.DiscountBasisPoints is < 0 or >= 10_000 ||
            PriceAndRefundPolicy.ApplyDiscount(payment.NominalRial, payment.DiscountBasisPoints) != payment.TotalRial)
            return new(OnsiteIncreaseOutcome.NeedsReview);
        var attempt = attempts[0];
        var creditedKey = $"checkout:increase-late:{payment.Id:N}";
        var receivedKey = $"checkout:increase:{payment.Id:N}";
        var previous = await db.Set<LedgerDocument>().AsNoTracking().SingleOrDefaultAsync(d => d.PurchaseId == order.Id &&
            (d.EventKey == creditedKey || d.EventKey == receivedKey), ct);
        if (previous is not null) return new(OnsiteIncreaseOutcome.Replayed, payment.Id, attempt.Id, payment.TotalRial, previous.Id);
        if (attempt.State == PaymentState.Declined && payment.State != PaymentState.Declined)
        {
            payment.State = PaymentState.Declined;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new(OnsiteIncreaseOutcome.Declined);
        }
        if (attempt.State == PaymentState.Declined) return new(OnsiteIncreaseOutcome.Declined);
        if (attempt.State != PaymentState.Received || attempt.FundsReceivedUtc is null || attempt.ProviderReference is null)
            return new(OnsiteIncreaseOutcome.AwaitBank);
        var now = clock.GetUtcNow();
        var frozenMinutes = await ReadFrozenMinutes(db, payment.Id, order.Id, payment.TotalRial, ct);
        if (frozenMinutes is < 1 or > 720 || attempt.FundsReceivedUtc < attempt.StartedUtc || attempt.FundsReceivedUtc > now)
            return new(OnsiteIncreaseOutcome.NeedsReview);
        var honor = (frozenMinutes.HasValue || policy.Enabled) && payment.State != PaymentState.Declined &&
            booking.CustomerId == payment.RequestedById &&
            await WindowOpen(booking, order.Id, attempt.FundsReceivedUtc.Value, ct, frozenMinutes);
        var gateway = await Account(LedgerAccountKind.GatewayClearing, null, ct);
        var recipient = honor ? await Account(LedgerAccountKind.OrderPrepayment, null, ct) :
            await Account(LedgerAccountKind.CustomerWallet, payment.RequestedById, ct);
        if (gateway is null || recipient is null) return new(OnsiteIncreaseOutcome.NeedsReview);
        foreach (var account in new[] { gateway.Value, recipient.Value }.Order())
            if (!await BookingAllocation.Lock(db, "LedgerAccounts", account, ct)) return new(OnsiteIncreaseOutcome.NeedsReview);
        var doc = new LedgerDocument { Id = Guid.NewGuid(), PurchaseId = order.Id, EventKey = honor ? receivedKey : creditedKey, CreatedUtc = now };
        db.AddRange(doc, new LedgerEntry { DocumentId = doc.Id, LineNumber = 1, AccountId = gateway.Value,
            Side = EntrySide.Debit, AmountRial = payment.TotalRial }, new LedgerEntry { DocumentId = doc.Id, LineNumber = 2,
            AccountId = recipient.Value, Side = EntrySide.Credit, AmountRial = payment.TotalRial });
        payment.State = honor ? PaymentState.Received : PaymentState.Reversed;
        // The owner is notified only after successful posting; no owner may start the increase.
        AddEvent(honor ? "onsite-increase-funded" : "onsite-increase-wallet-credit", payment, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(honor ? OnsiteIncreaseOutcome.Posted : OnsiteIncreaseOutcome.WalletCredited,
            payment.Id, attempt.Id, payment.TotalRial, doc.Id);
    }

    // Null represents a legacy intent; zero is a malformed current snapshot requiring review.
    internal static async Task<int?> ReadFrozenMinutes(KafeDbContext db, Guid payment, Guid purchase, long amount, CancellationToken ct)
    {
        var e = await db.Set<OutboxEvent>().AsNoTracking().SingleOrDefaultAsync(e =>
            e.EventKey == $"onsite-increase-started:{payment:N}" && e.ContractName == "onsite-increase-started" &&
            e.ContractVersion == 2, ct);
        if (e is null) return null;
        try
        {
            using var json = JsonDocument.Parse(e.PayloadJson);
            var f = json.RootElement;
            return f.GetProperty("PaymentId").GetGuid() == payment && f.GetProperty("PurchaseId").GetGuid() == purchase &&
                f.GetProperty("TotalRial").GetInt64() == amount ? f.GetProperty("MaximumMinutesFromArrival").GetInt32() : 0;
        }
        catch (Exception x) when (x is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        { return 0; }
    }

    private async Task<bool> WindowOpen(Booking b, Guid purchase, DateTimeOffset now, CancellationToken ct, int? frozenMinutes = null)
    {
        if (b.State != BookingState.Arrived || b.VisitEndsUtc <= now ||
            await db.Set<PurchaseInvoice>().AnyAsync(i => i.PurchaseId == purchase, ct) ||
            await db.Set<PurchaseCase>().AnyAsync(i => i.PurchaseId == purchase && i.State == ReviewState.Pending, ct))
            return false;
        var arrived = await db.Set<Visit>().Where(v => v.BookingId == b.Id).Select(v => (DateTimeOffset?)v.ArrivedUtc).SingleOrDefaultAsync(ct);
        return arrived is { } time && time <= now && now < time.AddMinutes(frozenMinutes ?? policy.MaximumMinutesFromArrival);
    }
    private Task<Guid?> Account(LedgerAccountKind kind, Guid? customer, CancellationToken ct) =>
        db.Set<LedgerAccount>().Where(a => a.Kind == kind && a.CustomerId == customer && a.BranchId == null)
            .Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
    private async Task<bool> LockOrder(Guid booking, Guid purchase, CancellationToken ct) =>
        await BookingAllocation.Lock(db, "Bookings", booking, ct) && await BookingAllocation.Lock(db, "Purchases", purchase, ct);
    private void AddEvent(string name, PurchasePayment payment, DateTimeOffset now) => db.Add(new OutboxEvent
    {
        Id = Guid.NewGuid(), EventKey = $"{name}:{payment.Id:N}", ContractName = name, ContractVersion = 1,
        OccurredUtc = now, PayloadJson = JsonSerializer.Serialize(new { PaymentId = payment.Id, payment.PurchaseId, payment.TotalRial })
    });
    private void EnsureFresh()
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh increase context.");
    }
    private void ValidatePolicy()
    {
        if (policy.MaximumCount is < 1 or > 20 || policy.MaximumNominalRial <= 0 ||
            policy.MaximumMinutesFromArrival is < 1 or > 720 || policy.DiscountBasisPoints is < 0 or > 10_000)
            throw new ArgumentException("Invalid trusted onsite policy.");
    }
}
