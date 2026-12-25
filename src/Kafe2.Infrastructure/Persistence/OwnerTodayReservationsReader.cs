using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record OwnerTodayReservation(Guid Id,string? CurrentSeatLabel,int Party,DateTime StartsUtc,DateTime VisitEndsUtc,string State);
public sealed record OwnerTodayReservations(Guid BranchId,string LocalDay,string TimeZone,DateTime FromUtc,DateTime UntilUtc,
    IReadOnlyList<OwnerTodayReservation> Items,bool Truncated);

/// <summary>Read-only active confirmed/arrived reservations starting in this owner's branch-local today.
/// Initial checkout evidence is required; unpaid holds and direct unpaid bookings never reach the owner list.
/// No customer contact, payer, funds, payment ID, QR credential or mutation is projected to the portal.</summary>
public sealed class OwnerTodayReservationsReader(KafeDbContext db,TimeProvider clock)
{
    internal const int Maximum=25;
    internal sealed record Window(string LocalDay,string TimeZone,DateTimeOffset From,DateTimeOffset Until);
    internal sealed record Candidate(Guid Id,Guid BranchId,Guid SeatId,string? SeatLabel,int Party,DateTimeOffset StartsUtc,DateTimeOffset VisitEndsUtc,BookingState State,
        Guid PurchaseId,Guid PayerId,long OrderNominal,long OrderPayable,int OrderDiscount,
        Guid PaymentId,Guid RequestedById,long PaymentNominal,long PaymentTotal,long Wallet,long Gateway,int PaymentDiscount);
    internal static IQueryable<string> Scope(KafeDbContext context,Guid owner,Guid branch)=>
        from b in context.Branches.AsNoTracking()
        join business in context.Businesses.AsNoTracking() on b.BusinessId equals business.Id
        join city in context.Cities.AsNoTracking() on b.CityId equals city.Id
        where b.Id==branch&&business.OwnerId==owner&&b.OwnerAcceptance==ReviewState.Accepted
        select city.TimeZoneId;
    internal static Window? Today(DateTimeOffset now,string zoneName)
    {
        if(!TimeZoneInfo.TryFindSystemTimeZoneById(zoneName,out var zone))return null;
        try
        {
            var today=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,zone).DateTime);
            var from=today.ToDateTime(TimeOnly.MinValue);var until=today.AddDays(1).ToDateTime(TimeOnly.MinValue);
            if(zone.IsInvalidTime(from)||zone.IsInvalidTime(until)||zone.IsAmbiguousTime(from)||zone.IsAmbiguousTime(until))return null;
            var start=new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(from,zone));var end=new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(until,zone));
            if(start>=end||now<start||now>=end)return null;
            var timeZone=TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id,out var iana)?iana:zone.Id;
            return new(today.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),timeZone,start,end);
        }
        catch(ArgumentException){return null;}
    }
    internal static IQueryable<Candidate> Candidates(KafeDbContext context,IQueryable<string> scope,Guid branch,DateTimeOffset fromUtc,DateTimeOffset untilUtc,Guid[]? ids=null)
    {
        var bookings=context.Bookings.AsNoTracking();
        if(ids is not null)bookings=bookings.Where(b=>ids.Contains(b.Id));
        return from booking in bookings
        join seat in context.SeatResources.AsNoTracking() on new{booking.BranchId,Id=booking.SeatResourceId} equals new{seat.BranchId,seat.Id}
        join order in context.Set<Purchase>().AsNoTracking() on new{booking.BranchId,BookingId=booking.Id} equals new{order.BranchId,order.BookingId}
        join payment in context.Set<PurchasePayment>().AsNoTracking() on order.Id equals payment.PurchaseId
        where scope.Any()&&booking.BranchId==branch&&booking.StartsUtc>=fromUtc&&booking.StartsUtc<untilUtc&&
            (booking.State==BookingState.Confirmed||booking.State==BookingState.Arrived)&&
            !payment.IsOnsiteIncrease&&payment.State==PaymentState.Received&&payment.RequestedById==order.PayerId
        orderby booking.StartsUtc,booking.Id
        select new Candidate(booking.Id,booking.BranchId,seat.Id,seat.Label,booking.PartySize,booking.StartsUtc,booking.VisitEndsUtc,booking.State,
            order.Id,order.PayerId,order.NominalRial,order.PayableRial,order.DiscountBasisPoints,
            payment.Id,payment.RequestedById,payment.NominalRial,payment.TotalRial,payment.WalletRial,payment.GatewayRial,payment.DiscountBasisPoints);
    }
    internal static IQueryable<Candidate> First(IQueryable<Candidate> source)=>source.Take(Maximum+1);
    internal static async Task<Candidate[]> VerifyAsync(IReadOnlyList<Candidate> rows,Func<Candidate,CancellationToken,Task<bool>> proof,CancellationToken ct)
    {
        if(rows.Count>Maximum+1)throw new InvalidOperationException("Unbounded owner reservation results.");
        var verified=new List<Candidate>();
        foreach(var row in rows.Take(Maximum))
            if((row.State is BookingState.Confirmed or BookingState.Arrived)&&await proof(row,ct))verified.Add(row);
        return verified.ToArray();
    }
    internal static (Purchase Order,PurchasePayment Payment) EvidenceInput(Candidate r)=>
        (new Purchase{Id=r.PurchaseId,BookingId=r.Id,PayerId=r.PayerId,BranchId=r.BranchId,NominalRial=r.OrderNominal,PayableRial=r.OrderPayable,DiscountBasisPoints=r.OrderDiscount},
         new PurchasePayment{Id=r.PaymentId,PurchaseId=r.PurchaseId,RequestedById=r.RequestedById,NominalRial=r.PaymentNominal,TotalRial=r.PaymentTotal,WalletRial=r.Wallet,GatewayRial=r.Gateway,DiscountBasisPoints=r.PaymentDiscount,State=PaymentState.Received,IsOnsiteIncrease=false});
    private static string? SafeSeatLabel(string? label)=>string.IsNullOrWhiteSpace(label)||label.Length>80||
        label.Any(c=>char.IsControl(c)||c is >= '\u2028' and <= '\u202E' or >= '\u2066' and <= '\u2069' or '\u200E' or '\u200F' or '\u061C' or '\uFEFF')?null:label.Trim();
    internal static OwnerTodayReservations Finish(Guid branch,Window window,IReadOnlyList<Candidate> verified,IReadOnlyList<Candidate> current,bool truncated)
    {
        if(branch==Guid.Empty||verified.Count>Maximum||current.Count>Maximum)throw new InvalidOperationException("Unbounded result.");
        var live=current.ToHashSet();var rows=new List<OwnerTodayReservation>();var seen=new HashSet<Guid>();var previous=window.From;
        foreach(var row in verified)
        {
            if(!live.Contains(row)||row.BranchId!=branch||row.State is not(BookingState.Confirmed or BookingState.Arrived))continue;
            if(row.Id==Guid.Empty||!seen.Add(row.Id)||row.Party is <1 or >100||row.StartsUtc<previous||row.StartsUtc>=window.Until||row.VisitEndsUtc<=row.StartsUtc)
                throw new InvalidOperationException("Invalid active reservation shape.");
            previous=row.StartsUtc;
            rows.Add(new(row.Id,SafeSeatLabel(row.SeatLabel),row.Party,row.StartsUtc.UtcDateTime,row.VisitEndsUtc.UtcDateTime,
                row.State==BookingState.Confirmed?"confirmed":"arrived"));
        }
        return new(branch,window.LocalDay,window.TimeZone,window.From.UtcDateTime,window.Until.UtcDateTime,rows,truncated);
    }
    public async Task<OwnerTodayReservations?> ReadAsync(Guid owner,Guid branch,CancellationToken ct=default)
    {
        if(owner==Guid.Empty||branch==Guid.Empty)return null;
        var scope=Scope(db,owner,branch);var zone=await scope.SingleOrDefaultAsync(ct);
        if(zone is null)return null;
        var window=Today(clock.GetUtcNow(),zone)??throw new InvalidOperationException("Branch local day unavailable.");
        var candidates=Candidates(db,scope,branch,window.From,window.Until);
        var rows=await First(candidates).ToListAsync(ct);
        async Task<bool> Proof(Candidate row,CancellationToken stop){var (order,payment)=EvidenceInput(row);return await InitialCheckoutEvidence.IsConfirmedAsync(db,order,payment,stop);}
        var verified=await VerifyAsync(rows,Proof,ct);
        // Re-observe actual verified IDs, their current booking/payment shape and branch grant.
        // Narrow the concurrent state/ownership race; no absolute post-read guarantee.
        var ids=verified.Select(x=>x.Id).ToArray();
        var current=ids.Length==0?[]:await Candidates(db,scope,branch,window.From,window.Until,ids).ToArrayAsync(ct);
        var currentZone=await scope.SingleOrDefaultAsync(ct);
        if(!string.Equals(zone,currentZone,StringComparison.Ordinal))return null;
        if(Today(clock.GetUtcNow(),zone)!=window)throw new InvalidOperationException("Report day changed.");
        return Finish(branch,window,verified,current,rows.Count>Maximum);
    }
}
