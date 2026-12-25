using System.Data;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum OperationalNoticeOutcome { Missing, Unsupported, Recorded, Replayed }
public sealed record OwnOperationalNotice(Guid Id, string Template, DateTimeOffset DueUtc, NotificationState State);
public sealed record BranchDailyOperations(int Bookings, int Arrivals, int Cancelled, int NoShows, int OpenDisputes, long PaidSettlementRial);

public sealed class OperationalNotices(KafeDbContext db, TimeProvider clock)
{
    public async Task<OperationalNoticeOutcome> MaterializeAsync(Guid outboxId, CancellationToken ct = default)
    {
        if (outboxId == Guid.Empty) return OperationalNoticeOutcome.Missing;
        var evt = await db.Set<OutboxEvent>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == outboxId, ct);
        if (evt is null) return OperationalNoticeOutcome.Missing;
        var contract = ParseContract(evt);
        if (contract is null) return OperationalNoticeOutcome.Unsupported;

        // Booking-funded producer has no PurchaseId. Resolve its actual original
        // payment, then recheck every link after the existing purchase lock.
        var id = contract.PurchaseId;
        if (id is null && contract.PaymentId is Guid payId)
            id = await db.Set<PurchasePayment>().AsNoTracking().Where(p=>p.Id==payId)
                .Select(p=>(Guid?)p.PurchaseId).SingleOrDefaultAsync(ct);
        if (id is null) return OperationalNoticeOutcome.Missing;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Purchases", id.Value, ct)) return OperationalNoticeOutcome.Missing;
        if (contract.InvoiceId is Guid invoiceId &&
            !await db.Set<PurchaseInvoice>().AsNoTracking().AnyAsync(i=>i.Id==invoiceId&&i.PurchaseId==id.Value,ct))
            return OperationalNoticeOutcome.Unsupported;
        if (contract.PaymentId is Guid paymentId)
        {
            var payment=await db.Set<PurchasePayment>().AsNoTracking().SingleOrDefaultAsync(p=>p.Id==paymentId&&p.PurchaseId==id.Value,ct);
            var onsite=evt.ContractName=="onsite-increase-funded";
            if(payment is null||payment.IsOnsiteIncrease!=onsite||
                (onsite&&payment.TotalRial!=contract.TotalRial))return OperationalNoticeOutcome.Unsupported;
            var documentKey=onsite?$"checkout:increase:{paymentId:N}":$"checkout:initial:{paymentId:N}";
            // Only booking-funded carries DocumentId. Onsite producer carries no
            // document identifier; its exact immutable posting key links the
            // document. Do not require a field absent from that producer.
            var documents=db.Set<LedgerDocument>().AsNoTracking().Where(d=>d.PurchaseId==id.Value&&
                EF.Functions.Collate(d.EventKey,"Latin1_General_100_BIN2")==documentKey&&
                EF.Functions.DataLength(d.EventKey)==documentKey.Length*2);
            if(contract.DocumentId is Guid docId)documents=documents.Where(d=>d.Id==docId);
            if(!await documents.AnyAsync(ct))return OperationalNoticeOutcome.Unsupported;
        }
        var bookingId=contract.BookingId;
        var owner=evt.ContractName=="onsite-increase-funded";
        var recipient = await (from o in db.Set<Purchase>()
            join b in db.Bookings on o.BookingId equals b.Id
            join branch in db.Branches on o.BranchId equals branch.Id
            join business in db.Businesses on branch.BusinessId equals business.Id
            where o.Id == id && b.BranchId == branch.Id && (bookingId==null||b.Id==bookingId)
            select owner ? (Guid?)business.OwnerId : b.CustomerId).SingleOrDefaultAsync(ct);
        if (recipient is null) return OperationalNoticeOutcome.Missing;
        var template = evt.ContractName;
        if (await db.Set<UserNotification>().AnyAsync(n => n.RecipientId == recipient && n.EventKey == evt.EventKey &&
            n.TemplateKey == template, ct)) return OperationalNoticeOutcome.Replayed;
        db.Add(new UserNotification { Id = Guid.NewGuid(), RecipientId = recipient.Value, EventKey = evt.EventKey,
            TemplateKey = template, DueUtc = clock.GetUtcNow(), State = NotificationState.Pending });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return OperationalNoticeOutcome.Recorded;
    }

    // Internal pure contract parser for the six actual version-1 producers.
    // No new recipient policy, action, route, worker, payment or provider.
    internal sealed record NoticeContract(Guid? PurchaseId=null,Guid? BookingId=null,Guid? InvoiceId=null,
        Guid? PaymentId=null,Guid? DocumentId=null,long? TotalRial=null);
    internal static NoticeContract? ParseContract(OutboxEvent evt)
    {
        if(evt.ContractVersion!=1||evt.ContractName is not ("onsite-increase-funded" or "booking-funded" or
            "reservation-terminal" or "invoice-issued" or "invoice-reminder" or "invoice-accepted"))return null;
        try
        {
            using var payload=JsonDocument.Parse(evt.PayloadJson);
            if(payload.RootElement.ValueKind!=JsonValueKind.Object)return null;
            var fields=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
            foreach(var field in payload.RootElement.EnumerateObject())
                if(!fields.TryAdd(field.Name,field.Value))return null;
            bool Shape(params string[] expected)=>fields.Count==expected.Length&&expected.All(fields.ContainsKey);
            Guid Id(string name)=>fields.TryGetValue(name,out var value)&&value.ValueKind==JsonValueKind.String&&
                value.TryGetGuid(out var id)?id:Guid.Empty;
            bool Amount(string name,out long rial){
                rial=0;return fields.TryGetValue(name,out var value)&&value.ValueKind==JsonValueKind.Number&&
                    value.TryGetInt64(out rial)&&rial>=0;
            }
            bool Key(string expected)=>string.Equals(evt.EventKey,expected,StringComparison.Ordinal);
            if(evt.ContractName is "invoice-issued" or "invoice-reminder" or "invoice-accepted")
            {
                if(!Shape("PurchaseId","InvoiceId"))return null;
                var purchase=Id("PurchaseId");var invoice=Id("InvoiceId");
                return purchase!=Guid.Empty&&invoice!=Guid.Empty&&Key($"{evt.ContractName}:{invoice:N}")?
                    new(PurchaseId:purchase,InvoiceId:invoice):null;
            }
            if(evt.ContractName=="booking-funded")
            {
                if(!Shape("PaymentId","BookingId","DocumentId"))return null;
                var payment=Id("PaymentId");var booking=Id("BookingId");var doc=Id("DocumentId");
                return payment!=Guid.Empty&&booking!=Guid.Empty&&doc!=Guid.Empty&&Key($"booking-funded:{payment:N}")?
                    new(BookingId:booking,PaymentId:payment,DocumentId:doc):null;
            }
            if(evt.ContractName=="onsite-increase-funded")
            {
                if(!Shape("PaymentId","PurchaseId","TotalRial")||!Amount("TotalRial",out var total)||total==0)return null;
                var payment=Id("PaymentId");var purchase=Id("PurchaseId");
                return payment!=Guid.Empty&&purchase!=Guid.Empty&&Key($"onsite-increase-funded:{payment:N}")?
                    new(PurchaseId:purchase,PaymentId:payment,TotalRial:total):null;
            }
            // Both real terminal contracts: normal closure and zero-due closure
            // share the event name but have distinct exact key and field shape.
            var zero=fields.ContainsKey("ZeroDueClaim");
            if(!(zero?Shape("BookingId","PurchaseId","Kind","WalletRial","RetainedRial","ZeroDueClaim"):
                Shape("BookingId","PurchaseId","Kind","WalletRial","RetainedRial"))||
                !Amount("WalletRial",out var wallet)||!Amount("RetainedRial",out var retained)||
                !fields.TryGetValue("Kind",out var kind)||kind.ValueKind!=JsonValueKind.Number||
                !kind.TryGetInt32(out var kindValue)||!Enum.IsDefined((ReservationTerminalKind)kindValue))return null;
            if(zero&&(fields["ZeroDueClaim"].ValueKind!=JsonValueKind.True||wallet!=0||retained!=0))return null;
            var terminalBooking=Id("BookingId");var terminalPurchase=Id("PurchaseId");
            var prefix=zero?"reservation-zero-due-terminal":"reservation-terminal";
            return terminalBooking!=Guid.Empty&&terminalPurchase!=Guid.Empty&&Key($"{prefix}:{kindValue}:{terminalBooking:N}")?
                new(PurchaseId:terminalPurchase,BookingId:terminalBooking):null;
        }
        catch(JsonException){return null;}
    }

    public Task<List<OwnOperationalNotice>> ReadOwnAsync(Guid user, CancellationToken ct = default) =>
        db.Set<UserNotification>().AsNoTracking().Where(n => n.RecipientId == user)
            .OrderByDescending(n => n.DueUtc).ThenBy(n => n.Id)
            .Select(n => new OwnOperationalNotice(n.Id, n.TemplateKey, n.DueUtc, n.State)).Take(100).ToListAsync(ct);
}

public sealed class BranchOperationsReader(KafeDbContext db)
{
    public async Task<BranchDailyOperations?> ReadAsync(Guid actor, Guid branch, DateTimeOffset fromUtc, DateTimeOffset until,
        CancellationToken ct = default)
    {
        if (actor == Guid.Empty || branch == Guid.Empty || fromUtc.Offset != TimeSpan.Zero || until.Offset != TimeSpan.Zero ||
            until <= fromUtc || until - fromUtc > TimeSpan.FromDays(31)) return null;
        var scope = new BranchAccessReader(db);
        if (!await scope.CanOwnerReadAsync(actor, branch, ct) && !await scope.HasScopedPermissionAsync(actor, branch, "Reports.Branch", ct))
            return null;
        var states = await db.Bookings.AsNoTracking().Where(b => b.BranchId == branch && b.StartsUtc >= fromUtc && b.StartsUtc < until)
            .GroupBy(b => b.State).Select(g => new { State = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.State, x => x.Count, ct);
        var disputes = await (from c in db.Set<PurchaseCase>().AsNoTracking()
            join p in db.Set<Purchase>().AsNoTracking() on c.PurchaseId equals p.Id
            where p.BranchId == branch && c.OpenedUtc >= fromUtc && c.OpenedUtc < until &&
                c.Kind == CaseKind.Dispute && c.State == ReviewState.Pending select c.Id).CountAsync(ct);
        var paid = await (from s in db.Set<SettlementRequest>().AsNoTracking()
            join p in db.Set<Purchase>().AsNoTracking() on s.PurchaseId equals p.Id
            where p.BranchId == branch && s.State == SettlementState.Paid && s.ConfirmedUtc >= fromUtc && s.ConfirmedUtc < until
            select (decimal)s.AmountRial).SumAsync(ct);
        return new(states.Values.Sum(), states.GetValueOrDefault(BookingState.Arrived), states.GetValueOrDefault(BookingState.Cancelled),
            states.GetValueOrDefault(BookingState.NoShow), disputes, checked((long)paid));
    }
}
