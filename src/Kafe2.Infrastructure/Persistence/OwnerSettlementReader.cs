using System.Globalization;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record OwnerSettlementItem(string State,string AmountRial,DateTime EligibleUtc,DateTime? ConfirmedUtc);
public sealed record OwnerSettlementPage(Guid BranchId,IReadOnlyList<OwnerSettlementItem> Items,bool HasMore);

/// <summary>Only recorded settlement status for this owner's accepted branch. No bank/provider
/// reference, payment/purchase identity, customer details, payout action, or financial ETA.</summary>
public sealed class OwnerSettlementReader(KafeDbContext db,TimeProvider clock)
{
    internal const int Maximum=25;
    internal sealed record Row(Guid InternalSettlementId,long AmountRial,SettlementState State,DateTimeOffset EligibleUtc,
        DateTimeOffset? SentUtc,DateTimeOffset? ConfirmedUtc,bool LinksValid);
    internal static IQueryable<Guid> Scope(KafeDbContext context,Guid owner,Guid branch)=>
        from b in context.Branches.AsNoTracking()
        join business in context.Businesses.AsNoTracking() on b.BusinessId equals business.Id
        where b.Id==branch&&business.OwnerId==owner&&b.OwnerAcceptance==ReviewState.Accepted
        select b.Id;
    internal static IQueryable<Row> Latest(KafeDbContext context,IQueryable<Guid> scoped)=>
        (from request in context.Set<SettlementRequest>().AsNoTracking()
         join purchase in context.Set<Purchase>().AsNoTracking() on request.PurchaseId equals purchase.Id
         join booking in context.Bookings.AsNoTracking() on purchase.BookingId equals booking.Id
         join obligation in context.Set<LedgerDocument>().AsNoTracking() on request.ObligationDocumentId equals obligation.Id
         where scoped.Contains(purchase.BranchId)
         orderby request.EligibleUtc descending,request.Id descending
         select new Row(request.Id,request.AmountRial,request.State,request.EligibleUtc,request.SentUtc,request.ConfirmedUtc,
             purchase.BranchId==booking.BranchId&&obligation.PurchaseId==purchase.Id)).Take(Maximum+1);
    internal static OwnerSettlementPage Finish(Guid branch,IReadOnlyList<Row> rows,DateTimeOffset now)
    {
        if(branch==Guid.Empty||rows.Count>Maximum+1||now.Offset!=TimeSpan.Zero)
            throw new InvalidOperationException("Invalid bounded settlement result.");
        var items=new List<OwnerSettlementItem>();
        var seen=new HashSet<Guid>();
        var previous=DateTimeOffset.MaxValue;
        // The extra row is only a truncation sentinel, but its recorded timeline and links
        // must be valid too. Do not silently drop corrupt rows and display a misleading list.
        foreach(var row in rows)
        {
            if(row.InternalSettlementId==Guid.Empty||!seen.Add(row.InternalSettlementId)||!row.LinksValid||
                row.AmountRial<=0||!Enum.IsDefined(row.State)||row.EligibleUtc==default||
                row.EligibleUtc>previous||row.EligibleUtc>now||
                (row.SentUtc is {} sent&&(sent<row.EligibleUtc||sent>now))||
                (row.ConfirmedUtc is {} confirmed&&(row.SentUtc is null||confirmed<row.SentUtc.Value||confirmed>now))||
                (row.State==SettlementState.Queued&&row.SentUtc.HasValue)||
                (row.State!=SettlementState.Queued&&!row.SentUtc.HasValue)||
                (row.State==SettlementState.Paid)!=row.ConfirmedUtc.HasValue)
                throw new InvalidOperationException("Invalid recorded settlement shape.");
            previous=row.EligibleUtc;
            // Keep the existing four-field DTO unchanged; no internal ID, send timestamp,
            // financial proof or estimated payout is returned.
            if(items.Count<Maximum)
                items.Add(new(row.State.ToString().ToLowerInvariant(),row.AmountRial.ToString(CultureInfo.InvariantCulture),
                    row.EligibleUtc.UtcDateTime,row.ConfirmedUtc?.UtcDateTime));
        }
        return new(branch,items,rows.Count>Maximum);
    }
    public async Task<OwnerSettlementPage?> ReadAsync(Guid owner,Guid branch,CancellationToken ct=default)
    {
        if(owner==Guid.Empty||branch==Guid.Empty)return null;
        var scope=Scope(db,owner,branch);
        if(!await scope.AnyAsync(ct))return null;
        var rows=await Latest(db,scope).ToListAsync(ct);
        // Recheck ownership after the bounded read, before shaping the response.
        // This narrows concurrent ownership change, not a proof of no future transfer.
        if(!await scope.AnyAsync(ct))return null;
        return Finish(branch,rows,clock.GetUtcNow());
    }
}
