using Kafe2.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

internal static class MarketerInsightsProbe
{
    internal static void Run()
    {
        static QueryCollection Q(params string[] values)=>new(new Dictionary<string,StringValues>{["days"]=new(values)});
        void Check(bool success,string label){if(!success)throw new Exception(label);Console.WriteLine("PASS: "+label);}
        Check(MarketerInsightsRange.ReadDays(new QueryCollection(),out var normal)&&normal==30 &&
              MarketerInsightsRange.ReadDays(Q("7"),out var shortDays)&&shortDays==7 &&
              MarketerInsightsRange.ReadDays(Q("90"),out var longDays)&&longDays==90 &&
              !MarketerInsightsRange.ReadDays(Q("7","90"),out _)&&!MarketerInsightsRange.ReadDays(Q("07"),out _),
              "marketer date filter accepts exact single 7, 30 or 90 and defaults to 30");
        var now=new DateTimeOffset(2026,12,15,12,0,0,TimeSpan.Zero);
        Check(MarketerInsightsRange.TryWindow(7,now,out var first)&&first==now.AddDays(-7)&&
            !MarketerInsightsRange.TryWindow(100,now,out _)&&!MarketerInsightsRange.TryWindow(7,now.ToOffset(TimeSpan.FromHours(1)),out _),
            "report dates operate on an exact bounded UTC window");
        foreach(var days in new[]{7,30,90})
        {
            var from=now.AddDays(-days).AddTicks(37);
            var width=MarketerInsightsRange.BucketWidth(days);
            var count=days==7?7:6;
            var sample=Enumerable.Range(0,100).Select(i=>(At:from.AddTicks(i*width.Ticks/100),Amount:125m))
                .Concat(new[]{(At:from.AddTicks(width.Ticks*(count-1)),Amount:500m)}).ToArray();
            var aggregates=sample.GroupBy(x=>(int)((x.At-from).Ticks/width.Ticks))
                .ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Amount));
            var series=MarketerInsightsRange.Series(days,from,aggregates);
            Check(series.Length==count&&series[0].FromUtc==from&&series[^1].FromUtc.Add(width)==from.AddDays(days)&&
                series.Sum(x=>x.EarnedRial)==sample.Sum(x=>x.Amount)&&series[0].EarnedRial==12500m&&
                series[1].EarnedRial==0&&series[^1].EarnedRial==500m,
                $"marketer {days}d chart fills exact rolling UTC buckets and keeps earnings beyond 80 detail rows");
        }
        Check(MarketerInsightsRange.MayReadRole("Marketer") &&
            new string?[]{null,"Owner","Manager","Customer","marketer"}.All(x=>!MarketerInsightsRange.MayReadRole(x)) &&
            MarketerInsightsRange.PayoutStatus(2)=="simulated_paid" && MarketerInsightsRange.PayoutStatus(0)=="pending",
            "only authenticated marketer role is allowed and simulated payout is never labeled bank-paid");
    }
}
