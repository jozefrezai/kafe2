using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record RestaurantWaitEntryOptions(
    string TimeZoneId,int MaximumParty,int AdvanceDays,int MaximumWindowMinutes,DateTimeOffset ServerUtc);

/// <summary>Controls whether a customer is offered the waitlist form, not queue admission or a guarantee of table availability.</summary>
public sealed class RestaurantWaitEntryEligibility(KafeRestaurantWebDbContext db,TimeProvider clock)
{
    private sealed record PolicyRow(string TimeZoneId,int MaximumParty,int? AdvanceDays,int? MaximumWindowMinutes);

    public async Task<RestaurantWaitEntryOptions?> ReadAsync(Guid branch,CancellationToken ct=default)
    {
        if(branch==Guid.Empty)return null;
        var accepted=(int)ReviewState.Accepted;
        var restaurant=(int)VenueType.Restaurant;
        var policy=(await db.Database.SqlQuery<PolicyRow>($"""
            SELECT c.TimeZoneId,cap.MaximumParty,q.AdvanceDays,q.MaximumWindowMinutes
            FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId JOIN dbo.Cities c ON c.Id=b.CityId
            CROSS APPLY(SELECT CONVERT(int,MAX(OnlineSeats)) MaximumParty FROM dbo.SeatResources r WHERE r.BranchId=b.Id) cap
            OUTER APPLY(SELECT TOP(1) AdvanceDays,MaximumWindowMinutes FROM v3.RestaurantQueuePolicies p
                WHERE p.BranchId=b.Id ORDER BY p.Revision DESC) q
            WHERE b.Id={branch} AND z.Type={restaurant} AND b.OwnerAcceptance={accepted} AND b.BusinessReview={accepted}
                AND b.MapReview={accepted} AND b.Latitude IS NOT NULL AND b.Longitude IS NOT NULL AND cap.MaximumParty>0
            """).ToListAsync(ct)).SingleOrDefault();
        if(policy is null||string.IsNullOrWhiteSpace(policy.TimeZoneId))return null;
        var defaults=RestaurantQueuePolicy.Default;
        return new(policy.TimeZoneId,Math.Min(100,policy.MaximumParty),policy.AdvanceDays??defaults.AdvanceDays,
            policy.MaximumWindowMinutes??defaults.MaximumWindowMinutes,clock.GetUtcNow().ToUniversalTime());
    }
}
