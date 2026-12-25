using Kafe2.Infrastructure.Persistence;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class OwnerReservationCalendarTests
{
    private static DateOnly D(int y,int m,int d)=>new(y,m,d);
    private static DateTimeOffset U(int y,int m,int d,int hour=12)=>new(y,m,d,hour,0,0,TimeSpan.Zero);
    [Theory]
    [InlineData("day","2026-01-10",true)]
    [InlineData("week","2024-02-29",true)]
    [InlineData("month","2026-12-09",true)]
    [InlineData("DAY","2026-01-10",false)]
    [InlineData("month ","2026-01-10",false)]
    [InlineData("month","2026-1-10",false)]
    [InlineData("month","2026-01-10 ",false)]
    [InlineData("month","2026-02-29",false)]
    [InlineData("month","۱۴۰۵-۰۱-۰۱",false)]
    [InlineData("month","2026-01-10T00:00:00",false)]
    [InlineData(null,"2026-01-10",false)]
    [InlineData("day",null,false)]
    public void ExactMachineRequest(string? view,string? date,bool expected)
        =>Assert.Equal(expected,OwnerReservationCalendarReader.TryParseRequest(view,date,out _));

    [Fact]
    public void InclusiveHorizonAndExclusiveEnd()
    {
        var today=D(2026,1,10);
        var first=OwnerReservationCalendarReader.GetPeriod("day",today,today);
        Assert.Equal(today,first.RequestedFrom);Assert.Equal(today.AddDays(1),first.ReadableUntil);
        var last=OwnerReservationCalendarReader.GetPeriod("day",today.AddDays(31),today);
        Assert.Equal(today.AddDays(31),last.ReadableFrom);
        Assert.Equal(today.AddDays(32),last.ReadableUntil);
        Assert.Throws<OwnerReservationCalendarDateOutOfRangeException>(()=>OwnerReservationCalendarReader.GetPeriod("day",today.AddDays(-1),today));
        Assert.Throws<OwnerReservationCalendarDateOutOfRangeException>(()=>OwnerReservationCalendarReader.GetPeriod("month",today.AddDays(32),today));
    }
    [Fact]
    public void SaturdayWeekRequestedAndClippedAtBothEnds()
    {
        var today=D(2026,1,12); // Monday
        var early=OwnerReservationCalendarReader.GetPeriod("week",today,today);
        Assert.Equal(D(2026,1,10),early.RequestedFrom);Assert.Equal(D(2026,1,17),early.RequestedUntil);
        Assert.Equal(today,early.ReadableFrom);Assert.Equal(early.RequestedUntil,early.ReadableUntil);
        var late=OwnerReservationCalendarReader.GetPeriod("week",today.AddDays(31),today);
        Assert.Equal(D(2026,2,7),late.RequestedFrom);Assert.Equal(D(2026,2,14),late.RequestedUntil);
        Assert.Equal(late.RequestedFrom,late.ReadableFrom);Assert.Equal(today.AddDays(32),late.ReadableUntil);
    }
    [Fact]
    public void PersianMonthStartsAtNowruzAndNotGregorianFirst()
    {
        var today=D(2024,3,25);
        var early=OwnerReservationCalendarReader.GetPeriod("month",today,today);
        Assert.Equal(D(2024,3,20),early.RequestedFrom);Assert.Equal(D(2024,4,20),early.RequestedUntil);
        Assert.Equal(today,early.ReadableFrom);Assert.Equal(early.RequestedUntil,early.ReadableUntil);
        var late=OwnerReservationCalendarReader.GetPeriod("month",today.AddDays(31),today);
        Assert.Equal(D(2024,4,20),late.RequestedFrom);Assert.Equal(D(2024,5,21),late.RequestedUntil);
        Assert.Equal(late.RequestedFrom,late.ReadableFrom);Assert.Equal(today.AddDays(32),late.ReadableUntil);
    }
    [Fact]
    public void BranchLocalClockNotUtcDayAndHalfHourOffset()
    {
        var w=OwnerReservationCalendarReader.GetWindow("day",D(2026,1,11),U(2026,1,10,22),"Asia/Tehran");
        Assert.Equal(D(2026,1,11),w.Period.Today);
        Assert.Equal(new DateTimeOffset(2026,1,10,20,30,0,TimeSpan.Zero),w.From);
        Assert.Equal(new DateTimeOffset(2026,1,11,20,30,0,TimeSpan.Zero),w.Until);
        Assert.Throws<OwnerReservationCalendarDateOutOfRangeException>(()=>OwnerReservationCalendarReader.GetWindow("day",D(2026,1,10),U(2026,1,10,22),"Asia/Tehran"));
    }
    [Fact]
    public void UnknownZoneFailsClosed()
        =>Assert.Throws<InvalidOperationException>(()=>OwnerReservationCalendarReader.GetWindow("day",D(2026,1,10),U(2026,1,10),"Invalid/Zone"));
    [Theory]
    [InlineData(2026,3,7)] // Havana midnight gap March 8 is inside readable week
    [InlineData(2026,10,31)] // Havana midnight overlap November 1
    public void MidnightGapOrOverlapFailsClosedInsidePeriod(int y,int m,int d)
        =>Assert.Throws<InvalidOperationException>(()=>OwnerReservationCalendarReader.GetWindow("week",D(y,m,d),U(y,m,d),"America/Havana"));
    [Fact]
    public void OrdinaryDstInsideDayUsesRealUtcBounds()
    {
        var w=OwnerReservationCalendarReader.GetWindow("day",D(2026,3,8),U(2026,3,8),"America/New_York");
        Assert.Equal(TimeSpan.FromHours(23),w.Until-w.From);
    }
    [Fact]
    public void CalendarChangesAtLocalMidnightEvenIfRequestedMonthDoesNotChange()
    {
        var anchor=D(2026,1,12);
        var before=OwnerReservationCalendarReader.GetWindow("month",anchor,U(2026,1,10,20),"Asia/Tehran");
        var after=OwnerReservationCalendarReader.GetWindow("month",anchor,U(2026,1,10,21),"Asia/Tehran");
        Assert.NotEqual(before,after);Assert.Equal(before.Period.RequestedFrom,after.Period.RequestedFrom);
    }
    [Fact]
    public void DTOHasOnlySixExistingReservationFieldsAndExplicitPeriodBounds()
    {
        Assert.Equal(new[]{"CurrentSeatLabel","Id","Party","StartsUtc","State","VisitEndsUtc"},
            typeof(OwnerTodayReservation).GetProperties().Select(p=>p.Name).OrderBy(x=>x,StringComparer.Ordinal).ToArray());
        Assert.Equal(new[]{"AnchorLocalDate","BranchId","FromUtc","Items","ReadableFromLocal","ReadableUntilLocal","RequestedFromLocal","RequestedUntilLocal","TimeZone","TodayLocalDate","Truncated","UntilUtc","View"},
            typeof(OwnerReservationCalendar).GetProperties().Select(p=>p.Name).OrderBy(x=>x,StringComparer.Ordinal).ToArray());
    }
}
