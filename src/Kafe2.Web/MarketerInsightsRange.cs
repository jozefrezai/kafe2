namespace Kafe2.Web;

public static class MarketerInsightsRange
{
    public static bool ReadDays(IQueryCollection query,out int days)
    {
        days=30;
        if(query.Count==0)return true;
        if(query.Count!=1 || !query.TryGetValue("days",out var values) || values.Count!=1)return false;
        days=values[0] switch {"7"=>7,"30"=>30,"90"=>90,_=>0};
        return days!=0;
    }

    public static bool TryWindow(int days,DateTimeOffset untilUtc,out DateTimeOffset fromUtc)
    {
        fromUtc=default;
        if(days is not(7 or 30 or 90) || untilUtc.Offset!=TimeSpan.Zero || untilUtc<DateTimeOffset.MinValue.AddDays(days))
            return false;
        fromUtc=untilUtc.AddDays(-days);
        return true;
    }

    public sealed record EarningsBucket(DateTimeOffset FromUtc,decimal EarnedRial);

    public static TimeSpan BucketWidth(int days)=>TimeSpan.FromDays(days switch {
        7=>1,30=>5,90=>15,_=>throw new ArgumentOutOfRangeException(nameof(days))
    });

    public static EarningsBucket[] Series(int days,DateTimeOffset fromUtc,IReadOnlyDictionary<int,decimal> totals)
    {
        var width=BucketWidth(days);
        return Enumerable.Range(0,days==7?7:6).Select(i=>
            new EarningsBucket(fromUtc.AddTicks(width.Ticks*i),totals.GetValueOrDefault(i))).ToArray();
    }

    public static bool MayReadRole(string? role)=>string.Equals(role,"Marketer",StringComparison.Ordinal);
    public static string PayoutStatus(int state)=>state switch {
        0=>"pending",1=>"under_review",2=>"simulated_paid",3=>"failed",_=>"unknown"
    };
}
