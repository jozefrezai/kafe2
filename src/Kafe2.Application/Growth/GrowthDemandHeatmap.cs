using System.Globalization;

namespace Kafe2.Application.Growth;

public sealed record DemandObservation(DateTimeOffset StartsUtc,long Count);
public sealed record DemandHeatCell(string PersianDate,int LocalHour,long BookingCount);

public static class GrowthDemandHeatmap
{
    public static IReadOnlyList<DemandHeatCell> Summarize(IEnumerable<DemandObservation> observations,TimeZoneInfo timeZone,int minimumCell)
    {
        if(minimumCell<3)throw new ArgumentOutOfRangeException(nameof(minimumCell));
        var calendar=new PersianCalendar();
        return observations.Where(x=>x.Count>0&&x.StartsUtc.Offset==TimeSpan.Zero)
            .Select(x=>new{Local=TimeZoneInfo.ConvertTime(x.StartsUtc,timeZone).DateTime,x.Count})
            .GroupBy(x=>new{x.Local.Date,x.Local.Hour}).Select(g=>new{g.Key.Date,g.Key.Hour,Count=g.Sum(x=>x.Count)})
            .Where(x=>x.Count>=minimumCell).OrderBy(x=>x.Date).ThenBy(x=>x.Hour)
            .Select(x=>new DemandHeatCell(FormattableString.Invariant($"{calendar.GetYear(x.Date):D4}/{calendar.GetMonth(x.Date):D2}/{calendar.GetDayOfMonth(x.Date):D2}"),
                x.Hour,x.Count)).ToArray();
    }
}

