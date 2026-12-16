namespace Kafe2.Application.RestaurantWeb;

public enum QuietSlotDecision { Candidate, InsufficientHistory, LikelyBusy, NoDemand }
public enum WeatherBand { Dry=1, Rain, ExtremeHeat }
public sealed record QuietSlotSample(Guid BranchId, DateOnly LocalDate, TimeOnly LocalStart, bool IsHoliday,
    int AvailableSeatMinutes, int OccupiedSeatMinutes, int SearchRequests, long NetSalesRial,
    int? PriorOfferOrders=null, WeatherBand? Weather=null);
public sealed record QuietSlotTarget(DateOnly LocalDate, TimeOnly LocalStart, bool IsHoliday, WeatherBand? AuthorizedWeather=null);
public sealed record QuietSlotAdvice(QuietSlotDecision Decision, int SampleCount, decimal? OccupancyRate,
    decimal? MedianDemand, decimal? MedianSalesRial, decimal? PriorOfferOrders, bool WeatherUsed);

/// <summary>Explains a candidate using scoped first-party observations; this service cannot create or publish an offer.</summary>
public static class RestaurantQuietSlotAdvisor
{
    public static QuietSlotAdvice Evaluate(Guid branchId, QuietSlotTarget target, IEnumerable<QuietSlotSample> observations)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(observations);
        if(branchId==Guid.Empty || target.LocalDate.Year<2000 || target.AuthorizedWeather is { } w && !Enum.IsDefined(w))
            throw new ArgumentOutOfRangeException(nameof(target));
        var earliest=target.LocalDate.AddDays(-90);
        var eligible=observations.Where(x=>x.BranchId==branchId && x.LocalDate>=earliest && x.LocalDate<target.LocalDate
                && x.LocalDate.DayOfWeek==target.LocalDate.DayOfWeek && x.LocalStart==target.LocalStart && x.IsHoliday==target.IsHoliday
                && x.AvailableSeatMinutes>0 && x.OccupiedSeatMinutes>=0 && x.OccupiedSeatMinutes<=x.AvailableSeatMinutes
                && x.SearchRequests>=0 && x.NetSalesRial>=0 && x.PriorOfferOrders is null or >=0)
            .GroupBy(x=>x.LocalDate).Where(g=>g.Count()==1).Select(g=>g.Single()).ToArray();
        var sameWeather=target.AuthorizedWeather is { } weather ? eligible.Where(x=>x.Weather==weather).ToArray() : [];
        var useWeather=sameWeather.Length>=4;
        var basis=useWeather?sameWeather:eligible;
        if(basis.Length<4) return new(QuietSlotDecision.InsufficientHistory,basis.Length,null,null,null,null,false);

        var occupancy=basis.Sum(x=>(decimal)x.OccupiedSeatMinutes)/basis.Sum(x=>(decimal)x.AvailableSeatMinutes);
        var demand=Median(basis.Select(x=>(decimal)x.SearchRequests));
        var sales=Median(basis.Select(x=>(decimal)x.NetSalesRial));
        var offers=basis.Where(x=>x.PriorOfferOrders.HasValue).Select(x=>(decimal)x.PriorOfferOrders!.Value).ToArray();
        var prior=offers.Length>=3?(decimal?)Median(offers):null;
        var decision=occupancy>=0.45m ? QuietSlotDecision.LikelyBusy
            : demand==0 && sales==0 && prior is null or 0 ? QuietSlotDecision.NoDemand : QuietSlotDecision.Candidate;
        return new(decision,basis.Length,Math.Round(occupancy,4),demand,sales,prior,useWeather);
    }

    private static decimal Median(IEnumerable<decimal> items)
    {
        var ordered=items.Order().ToArray();
        var middle=ordered.Length/2;
        return ordered.Length%2==1?ordered[middle]:(ordered[middle-1]+ordered[middle])/2m;
    }
}

