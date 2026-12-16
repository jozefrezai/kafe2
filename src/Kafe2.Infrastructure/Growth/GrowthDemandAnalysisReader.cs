using System.Text.Json;
using Kafe2.Application.Growth;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

/// <summary>Demand by local time bucket. No customer information enters the heatmap.</summary>
public sealed class GrowthDemandAnalysisReader(KafeGrowthDbContext db,TimeProvider clock)
{
    private sealed class SlotAggregate { public DateTimeOffset StartsUtc {get;set;} public long N {get;set;} }

    public async Task<IReadOnlyList<DemandHeatCell>> ReadAsync(Guid authenticatedActor,Guid city,DateTimeOffset fromInclusive,
        DateTimeOffset untilExclusive,int minimumCell=5,CancellationToken ct=default)
    {
        if(minimumCell<3||fromInclusive.Offset!=TimeSpan.Zero||untilExclusive.Offset!=TimeSpan.Zero||
            untilExclusive-fromInclusive>TimeSpan.FromDays(90)||untilExclusive<=fromInclusive)return [];
        var scope=await new GrowthScopedReportReader(db,clock).ReadAsync(authenticatedActor,city,fromInclusive,untilExclusive,100,ct);
        if(scope.Count==0)return [];
        var zoneId=await db.Database.SqlQuery<string>($"""
            SELECT TimeZoneId AS [Value] FROM dbo.Cities WHERE Id={city}
            """).SingleOrDefaultAsync(ct);
        if(string.IsNullOrWhiteSpace(zoneId))return [];
        TimeZoneInfo zone;
        try{zone=TimeZoneInfo.FindSystemTimeZoneById(zoneId);}
        catch(TimeZoneNotFoundException){return [];}
        catch(InvalidTimeZoneException){return [];}
        var branches=JsonSerializer.Serialize(scope.Select(s=>s.BranchId));
        var readings=await db.Database.SqlQuery<SlotAggregate>($"""
            SELECT TOP(100001) b.StartsUtc,COUNT_BIG(*) AS N
            FROM dbo.Bookings b JOIN OPENJSON({branches}) j ON b.BranchId=TRY_CONVERT(uniqueidentifier,j.[value])
            WHERE b.StartsUtc>={fromInclusive} AND b.StartsUtc<{untilExclusive} AND b.State IN({(int)BookingState.Confirmed},{(int)BookingState.Arrived})
            GROUP BY b.StartsUtc ORDER BY b.StartsUtc
            """).ToListAsync(ct);
        if(readings.Count>100000)throw new InvalidOperationException("Split the date range before requesting this report.");
        return GrowthDemandHeatmap.Summarize(readings.Select(x=>new DemandObservation(x.StartsUtc,x.N)),zone,minimumCell);
    }
}

