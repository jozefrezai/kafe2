using Kafe2.Infrastructure.Persistence;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

// Endpoint-specific projection: does not alter the shared CentralReservation contract.
public sealed record CentralReservationHistoryItem(Guid Id,Guid BranchId,Guid OfferId,DateTime StartsUtc,int Party,string Status,DateTime? HoldExpiresAt,string? CurrentBranchName);
public sealed record CentralReservationHistoryPage(IReadOnlyList<CentralReservationHistoryItem> Items,string? NextCursor,bool HasMore);

/// <summary>Bounded read-only current-holder history. Keep payer/order finance separate.</summary>
public sealed class CentralReservationHistoryReader(KafeDbContext db,TimeProvider clock)
{
    public const int MaximumPageSize=25;
    // These are also exercised by offline SQL Server translation tests with no connection.
    internal static IQueryable<Booking> CurrentHolder(KafeDbContext context,Guid customer)=>
        context.Bookings.AsNoTracking().Where(b=>b.CustomerId==customer);
    internal static IQueryable<Booking> BeforeCursor(IQueryable<Booking> scoped,DateTimeOffset startsUtc,Guid marker)=>
        scoped.Where(b=>b.StartsUtc<startsUtc||(b.StartsUtc==startsUtc&&b.Id.CompareTo(marker)<0));
    internal static IQueryable<Guid> PageIds(IQueryable<Booking> scoped,int limit)=>
        scoped.OrderByDescending(b=>b.StartsUtc).ThenByDescending(b=>b.Id).Select(b=>b.Id).Take(limit+1);
    internal sealed record HolderBranch(Guid Id,Guid BranchId,string? CurrentBranchName);
    internal static IQueryable<HolderBranch> RecheckReturnedIds(IQueryable<Booking> scoped,IQueryable<Branch> branches,Guid[] returnedIds)=>
        from booking in scoped
        where returnedIds.Contains(booking.Id)
        join branch in branches on booking.BranchId equals branch.Id into matches
        from branch in matches.DefaultIfEmpty()
        select new HolderBranch(booking.Id,booking.BranchId,branch==null?null:branch.Name);
    // Branch.Name is a display label, not a historical snapshot. Reject controls and
    // bidirectional overrides while preserving Persian letters/ZWNJ and ordinary punctuation.
    internal static string? SafeBranchName(string? name)
    {
        if(string.IsNullOrWhiteSpace(name)||name.Length>160||name.Any(c=>char.IsControl(c)||c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' or '\u200E' or '\u200F' or '\u061C' or '\uFEFF' or '\u2028' or '\u2029'))return null;
        return name.Trim();
    }
    internal static CentralReservationHistoryPage FinishPage(IReadOnlyList<CentralReservation> rows,IReadOnlyList<HolderBranch> stillHeld,bool hasMore)
    {
        var lookup=stillHeld.ToDictionary(r=>r.Id);
        var retained=rows.Where(r=>lookup.TryGetValue(r.Id,out var current)&&current.BranchId==r.BranchId)
            .Select(r=>new CentralReservationHistoryItem(r.Id,r.BranchId,r.OfferId,r.StartsUtc,r.Party,r.Status,r.HoldExpiresAt,SafeBranchName(lookup[r.Id].CurrentBranchName))).ToArray();
        // Keep the original continuation signal. Never return an unseen or vanished
        // cursor. If all rows vanished but an extra candidate exists, UI must reload.
        return new(retained,hasMore&&retained.Length>0?retained[^1].Id.ToString("N"):null,hasMore);
    }
    public async Task<CentralReservationHistoryPage?> ListAsync(Guid customer,int limit,string? cursor,CancellationToken ct=default)
    {
        if(customer==Guid.Empty||limit is <1 or >MaximumPageSize)return null;
        var scoped=CurrentHolder(db,customer);
        if(cursor is not null)
        {
            if(!Guid.TryParseExact(cursor,"N",out var id)||id==Guid.Empty)return null;
            var mark=await scoped.Where(b=>b.Id==id).Select(b=>new{b.StartsUtc,b.Id}).SingleOrDefaultAsync(ct);
            if(mark is null)return null;
            scoped=BeforeCursor(scoped,mark.StartsUtc,mark.Id);
        }
        var ids=await PageIds(scoped,limit).ToListAsync(ct);
        var rows=new List<CentralReservation>(limit);
        // Re-use the existing recipient-scoped authoritative projection, which rechecks customer ownership.
        var reader=new CentralReservationPaymentReader(db,clock);
        foreach(var id in ids.Take(limit))
            if(await reader.ReservationAsync(customer,id,ct) is { } row)rows.Add(row);
        var more=ids.Count>limit;
        // The individual detail queries may span time. Recheck all actually returned
        // IDs once, against current holder, immediately before constructing the page.
        // This narrows (but cannot eliminate) the concurrent transfer window.
        if(rows.Count==0)return FinishPage(rows,Array.Empty<HolderBranch>(),more);
        var returnedIds=rows.Select(r=>r.Id).ToArray();
        var stillHeld=await RecheckReturnedIds(CurrentHolder(db,customer),db.Branches.AsNoTracking(),returnedIds).ToListAsync(ct);
        return FinishPage(rows,stillHeld,more);
    }
}
