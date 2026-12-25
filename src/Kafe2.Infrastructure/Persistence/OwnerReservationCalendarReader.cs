using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record OwnerReservationCalendar(Guid BranchId,string View,string AnchorLocalDate,string TodayLocalDate,
    string TimeZone,string RequestedFromLocal,string RequestedUntilLocal,string ReadableFromLocal,string ReadableUntilLocal,
    DateTime FromUtc,DateTime UntilUtc,IReadOnlyList<OwnerTodayReservation> Items,bool Truncated);

public sealed class OwnerReservationCalendarDateOutOfRangeException : ArgumentException {}

/// <summary>Branch-scoped display of verified confirmed/arrived reservation starts, not occupancy or availability.
/// Local period bounds are half-open; readable dates are intersected with today through today+31 inclusive.
/// Gregorian ISO dates on the wire, Persian month and Saturday-start week on the calendar.</summary>
public sealed class OwnerReservationCalendarReader(KafeDbContext db,TimeProvider clock)
{
    internal sealed record Period(string View,DateOnly Anchor,DateOnly Today,DateOnly RequestedFrom,DateOnly RequestedUntil,
        DateOnly ReadableFrom,DateOnly ReadableUntil);
    internal sealed record Window(Period Period,string TimeZone,DateTimeOffset From,DateTimeOffset Until);
    internal static string Iso(DateOnly day)=>day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    public static bool TryParseRequest(string? view,string? date,out DateOnly anchor)
    {
        anchor=default;
        return (view is "day" or "week" or "month") &&
            DateOnly.TryParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out anchor) &&
            string.Equals(date,Iso(anchor),StringComparison.Ordinal);
    }
    internal static Period GetPeriod(string view,DateOnly anchor,DateOnly today)
    {
        var horizon=today.AddDays(32);
        if(anchor<today||anchor>=horizon)throw new OwnerReservationCalendarDateOutOfRangeException();
        DateOnly from,until;
        switch(view)
        {
            case "day":
                from=anchor;until=anchor.AddDays(1);break;
            case "week":
                from=anchor.AddDays(-(((int)anchor.DayOfWeek+1)%7));until=from.AddDays(7);break;
            case "month":
                var calendar=new PersianCalendar();
                var stamp=anchor.ToDateTime(TimeOnly.MinValue);
                var start=calendar.ToDateTime(calendar.GetYear(stamp),calendar.GetMonth(stamp),1,0,0,0,0);
                from=DateOnly.FromDateTime(start);until=DateOnly.FromDateTime(calendar.AddMonths(start,1));break;
            default: throw new ArgumentException("Unsupported calendar view.");
        }
        var readFrom=from<today?today:from;
        var readUntil=until>horizon?horizon:until;
        if(readFrom>=readUntil)throw new InvalidOperationException("Empty calendar intersection.");
        return new(view,anchor,today,from,until,readFrom,readUntil);
    }
    internal static Window GetWindow(string view,DateOnly anchor,DateTimeOffset now,string zoneName)
    {
        var day=OwnerTodayReservationsReader.Today(now,zoneName);
        if(day is null||!TimeZoneInfo.TryFindSystemTimeZoneById(zoneName,out var zone)||
            !DateOnly.TryParseExact(day.LocalDay,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var today))
            throw new InvalidOperationException("Branch local day unavailable.");
        try
        {
            var period=GetPeriod(view,anchor,today);
            // Every readable local date boundary must map uniquely and monotonically to UTC.
            // Do not invent a shifted midnight at a daylight-saving transition.
            DateTimeOffset first=default,last=default;
            for(var date=period.ReadableFrom;;date=date.AddDays(1))
            {
                var local=date.ToDateTime(TimeOnly.MinValue);
                if(zone.IsAmbiguousTime(local)||zone.IsInvalidTime(local))
                    throw new InvalidOperationException("Calendar midnight unavailable.");
                var utc=new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local,zone));
                if(date==period.ReadableFrom) first=utc;
                else if(utc<=last)throw new InvalidOperationException("Non-monotonic calendar boundaries.");
                last=utc;
                if(date==period.ReadableUntil)break;
            }
            return new(period,day.TimeZone,first,last);
        }
        catch(OwnerReservationCalendarDateOutOfRangeException){throw;}
        catch(ArgumentException e){throw new InvalidOperationException("Branch calendar unavailable.",e);}
    }
    public async Task<OwnerReservationCalendar?> ReadAsync(Guid owner,Guid branch,string view,DateOnly anchor,CancellationToken ct=default)
    {
        if(owner==Guid.Empty||branch==Guid.Empty)return null;
        var scope=OwnerTodayReservationsReader.Scope(db,owner,branch);
        var zone=await scope.SingleOrDefaultAsync(ct);
        if(zone is null)return null;
        var window=GetWindow(view,anchor,clock.GetUtcNow(),zone);
        var candidates=OwnerTodayReservationsReader.Candidates(db,scope,branch,window.From,window.Until);
        var rows=await OwnerTodayReservationsReader.First(candidates).ToListAsync(ct);
        async Task<bool> Proof(OwnerTodayReservationsReader.Candidate row,CancellationToken stop)
        {
            var (order,payment)=OwnerTodayReservationsReader.EvidenceInput(row);
            return await InitialCheckoutEvidence.IsConfirmedAsync(db,order,payment,stop);
        }
        var verified=await OwnerTodayReservationsReader.VerifyAsync(rows,Proof,ct);
        var ids=verified.Select(x=>x.Id).ToArray();
        var current=ids.Length==0?[]:await OwnerTodayReservationsReader.Candidates(db,scope,branch,window.From,window.Until,ids).ToArrayAsync(ct);
        if(!string.Equals(zone,await scope.SingleOrDefaultAsync(ct),StringComparison.Ordinal))return null;
        // Branch-local today, zone and every calendar boundary must still be the same.
        try
        {
            if(GetWindow(view,anchor,clock.GetUtcNow(),zone)!=window)
                throw new InvalidOperationException("Calendar period changed.");
        }
        catch(OwnerReservationCalendarDateOutOfRangeException e){throw new InvalidOperationException("Calendar period changed.",e);}
        var p=window.Period;
        var bounded=OwnerTodayReservationsReader.Finish(branch,
            new(Iso(p.Today),window.TimeZone,window.From,window.Until),verified,current,
            rows.Count>OwnerTodayReservationsReader.Maximum);
        return new(branch,p.View,Iso(p.Anchor),Iso(p.Today),window.TimeZone,Iso(p.RequestedFrom),Iso(p.RequestedUntil),
            Iso(p.ReadableFrom),Iso(p.ReadableUntil),bounded.FromUtc,bounded.UntilUtc,bounded.Items,bounded.Truncated);
    }
}
