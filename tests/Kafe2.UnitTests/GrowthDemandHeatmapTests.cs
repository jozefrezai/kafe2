using Kafe2.Application.Growth;
using Xunit;
namespace Kafe2.UnitTests;

public sealed class GrowthDemandHeatmapTests
{
    [Fact]
    public void LocalHalfHourOffsetAndSmallCellsAreHandled()
    {
        var zone=TimeZoneInfo.CreateCustomTimeZone("Fixture",TimeSpan.FromHours(3.5),"Fixture","Fixture");
        var at=new DateTimeOffset(2026,12,14,8,35,0,TimeSpan.Zero);
        var values=new[]{new DemandObservation(at,3),new DemandObservation(at.AddMinutes(25),2),new DemandObservation(at.AddHours(1),4)};
        var cell=Assert.Single(GrowthDemandHeatmap.Summarize(values,zone,5));
        Assert.Equal(12,cell.LocalHour);Assert.Equal(5,cell.BookingCount);
        Assert.Matches(@"^1405/\d\d/\d\d$",cell.PersianDate);
    }
}

