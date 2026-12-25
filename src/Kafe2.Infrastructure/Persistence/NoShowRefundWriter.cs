using System.Data;
using System.Text.Json;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum NoShowRefundOutcome { Invalid, Missing, Forbidden, Ineligible, Requested, Approved, Declined, Replayed, NeedsReview }
public sealed record NoShowRefundResult(NoShowRefundOutcome Outcome, Guid? CaseId = null, long WalletRial = 0);

public sealed class NoShowRefundWriter(KafeDbContext db, TimeProvider clock)
{
    public const string Permission = "Finance.NoShowRefund";
    private sealed class Terms
    {
        public Guid BookingId { get; set; }
        public Guid PurchaseId { get; set; }
        public Guid DocumentId { get; set; }
        public long PaidRial { get; set; }
        public int BranchRate { get; set; }
        public int RefundRate { get; set; }
    }

    public async Task<NoShowRefundResult> RequestAsync(Guid customer, Guid bookingId, string reason, CancellationToken ct = default)
    {
        if (customer == Guid.Empty || bookingId == Guid.Empty || string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            return new(NoShowRefundOutcome.Invalid);
        EnsureFresh();
        var terms = await db.Database.SqlQuery<Terms>($"""
            SELECT * FROM dbo.NoShowTerms WHERE BookingId={bookingId}
            """).SingleOrDefaultAsync(ct);
        if (terms is null) return new(NoShowRefundOutcome.Missing);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Purchases", terms.PurchaseId, ct))
            return new(NoShowRefundOutcome.Missing);
        var order = await db.Set<Purchase>().AsNoTracking().SingleAsync(p => p.Id == terms.PurchaseId, ct);
        var b = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == bookingId, ct);
        if (order.PayerId != customer || b.CustomerId != customer) return new(NoShowRefundOutcome.Forbidden);
        if (b.State != BookingState.NoShow || terms.RefundRate == 0 || !await HasMatchingClosingDocumentAsync(terms, order, b, ct))
            return new(NoShowRefundOutcome.Ineligible);
        var prior = await db.Set<PurchaseCase>().AsNoTracking().SingleOrDefaultAsync(c => c.Kind == CaseKind.NoShowRefund &&
            c.PurchaseId == order.Id, ct);
        if (prior is not null) return new(NoShowRefundOutcome.Replayed, prior.Id);
        var c = new PurchaseCase { Id = Guid.NewGuid(), PurchaseId = order.Id, RequestedById = customer,
            Kind = CaseKind.NoShowRefund, State = ReviewState.Pending, OpenedUtc = clock.GetUtcNow(), PrivateReason = reason.Trim() };
        db.Add(c);
        Event("no-show-refund-requested", c, b.BranchId, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(NoShowRefundOutcome.Requested, c.Id);
    }

    public async Task<NoShowRefundResult> DecideAsync(Guid manager, Guid caseId, bool approve, CancellationToken ct = default)
    {
        if (manager == Guid.Empty || caseId == Guid.Empty) return new(NoShowRefundOutcome.Invalid);
        EnsureFresh();
        var id = await db.Set<PurchaseCase>().AsNoTracking().Where(c => c.Id == caseId && c.Kind == CaseKind.NoShowRefund)
            .Select(c => (Guid?)c.PurchaseId).SingleOrDefaultAsync(ct);
        if (id is null) return new(NoShowRefundOutcome.Missing);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Purchases", id.Value, ct)) return new(NoShowRefundOutcome.Missing);
        var order = await db.Set<Purchase>().AsNoTracking().SingleAsync(p => p.Id == id, ct);
        var permitted = await (from branch in db.Branches.AsNoTracking()
                               from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
                               join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
                               where branch.Id == order.BranchId && assignment.UserId == manager
                                   && EF.Functions.Collate(grant.PermissionKey, "Latin1_General_100_BIN2") == Permission
                                   && EF.Functions.DataLength(grant.PermissionKey) == Permission.Length * 2
                                   && ((assignment.BranchId == null && assignment.CityId == null)
                                       || assignment.BranchId == branch.Id || assignment.CityId == branch.CityId)
                               select assignment.Id).AnyAsync(ct);
        if (!permitted)
            return new(NoShowRefundOutcome.Forbidden);
        var request = await db.Set<PurchaseCase>().SingleAsync(c => c.Id == caseId && c.Kind == CaseKind.NoShowRefund, ct);
        if (request.RequestedById == manager) return new(NoShowRefundOutcome.Forbidden);
        var requested = approve ? ReviewState.Accepted : ReviewState.Rejected;
        if (request.State != ReviewState.Pending)
            return request.State == requested ? new(NoShowRefundOutcome.Replayed, caseId) : new(NoShowRefundOutcome.Ineligible, caseId);
        var terms = await db.Database.SqlQuery<Terms>($"""
            SELECT * FROM dbo.NoShowTerms WHERE PurchaseId={order.Id}
            """).SingleOrDefaultAsync(ct);
        var b = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == order.BookingId, ct);
        if (terms is null || b.State != BookingState.NoShow || b.CustomerId != request.RequestedById ||
            order.PayerId != request.RequestedById || terms.RefundRate == 0 || !await HasMatchingClosingDocumentAsync(terms, order, b, ct))
            return new(NoShowRefundOutcome.Ineligible);
        var now = clock.GetUtcNow();
        var credit = 0L;
        if (approve)
        {
            var split = PriceAndRefundPolicy.NoShow(terms.PaidRial, terms.BranchRate, terms.RefundRate, true);
            credit = split.WalletReturnRial;
            if (credit <= 0) return new(NoShowRefundOutcome.Ineligible);
            var revenue = await db.Set<LedgerAccount>().Where(a => a.Kind == LedgerAccountKind.PlatformRevenue &&
                a.BranchId == null && a.CustomerId == null).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
            var wallet = await db.Set<LedgerAccount>().Where(a => a.Kind == LedgerAccountKind.CustomerWallet &&
                a.CustomerId == request.RequestedById && a.BranchId == null).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
            if (revenue is null || wallet is null) return new(NoShowRefundOutcome.NeedsReview);
            foreach (var account in new[] { revenue.Value, wallet.Value }.Order())
                if (!await BookingAllocation.Lock(db, "LedgerAccounts", account, ct)) return new(NoShowRefundOutcome.NeedsReview);
            if (!await db.Set<LedgerEntry>().AnyAsync(e => e.DocumentId == terms.DocumentId && e.AccountId == revenue.Value &&
                e.Side == EntrySide.Credit && e.AmountRial >= credit, ct)) return new(NoShowRefundOutcome.NeedsReview);
            var doc = new LedgerDocument { Id = Guid.NewGuid(), PurchaseId = order.Id, AdjustsDocumentId = terms.DocumentId,
                CreatedUtc = now, EventKey = $"no-show-refund-approved:{caseId:N}" };
            db.AddRange(doc, new LedgerEntry { DocumentId = doc.Id, LineNumber = 1, AccountId = revenue.Value,
                Side = EntrySide.Debit, AmountRial = credit }, new LedgerEntry { DocumentId = doc.Id, LineNumber = 2,
                AccountId = wallet.Value, Side = EntrySide.Credit, AmountRial = credit });
        }
        request.State = requested; request.DecidedById = manager; request.ResolvedUtc = now;
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = manager, BranchId = order.BranchId,
            CorrelationId = caseId, TargetKind = "PurchaseCase", TargetId = caseId,
            Action = approve ? "NoShowRefundApproved" : "NoShowRefundRejected", RecordedUtc = now });
        Event(approve ? "no-show-refund-approved" : "no-show-refund-rejected", request, order.BranchId, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(approve ? NoShowRefundOutcome.Approved : NoShowRefundOutcome.Declined, caseId, credit);
    }


    // The policy snapshot must identify this exact booking and the immutable journal of its no-show closure.
    private Task<bool> HasMatchingClosingDocumentAsync(Terms terms, Purchase purchase, Booking booking, CancellationToken ct)
    {
        if (terms.PurchaseId != purchase.Id || terms.BookingId != booking.Id || purchase.BookingId != booking.Id ||
            purchase.BranchId != booking.BranchId) return Task.FromResult(false);
        var key = $"reservation-terminal:{(int)ReservationTerminalKind.NoShow}:{booking.Id:N}";
        return db.Set<LedgerDocument>().AsNoTracking()
            .AnyAsync(d => d.Id == terms.DocumentId && d.PurchaseId == purchase.Id && d.EventKey == key, ct);
    }

    private void Event(string name, PurchaseCase c, Guid branch, DateTimeOffset now) => db.Add(new OutboxEvent
    {
        Id = Guid.NewGuid(), EventKey = $"{name}:{c.Id:N}", ContractName = name, ContractVersion = 1, OccurredUtc = now,
        PayloadJson = JsonSerializer.Serialize(new { CaseId = c.Id, c.PurchaseId, BranchId = branch })
    });
    private void EnsureFresh()
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh no-show refund context.");
    }
}
