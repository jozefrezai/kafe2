using Kafe2.Application.RestaurantWeb;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record RestaurantOwnerSuggestion(DateOnly LocalDate, TimeOnly LocalStart, QuietSlotAdvice Advice);

/// <summary>Reads first-party facts for the actual restaurant owner; the target comes from a trusted schedule.</summary>
public sealed class RestaurantOwnerSuggestionReader(KafeDbContext core, TimeProvider clock)
{
    private sealed record Scope(string TimeZoneId);

    public async Task<RestaurantOwnerSuggestion?> ReadAsync(OrganizationSessionPrincipal? actor, Guid branch,
        QuietSlotTarget target, CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var now=clock.GetUtcNow();
        if (actor is null || actor.UserId==Guid.Empty || actor.ExpiresUtc<=now || branch==Guid.Empty ||
            target.LocalDate.Year is <2000 or >9998) return null;
        await using var tx=await core.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var owner=await core.Database.SqlQuery<Scope>($"""
            SELECT c.TimeZoneId FROM dbo.Branches b JOIN dbo.Cities c ON c.Id=b.CityId
            JOIN dbo.Businesses z ON z.Id=b.BusinessId JOIN dbo.AspNetUsers u ON u.Id=z.OwnerId
            WHERE b.Id={branch} AND z.Type=2 AND z.OwnerId={actor.UserId}
                AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
                AND b.BusinessReview=1 AND b.OwnerAcceptance=1 AND b.MapReview=1
            """).SingleOrDefaultAsync(ct);
        if (owner is null || !TimeZoneInfo.TryFindSystemTimeZoneById(owner.TimeZoneId,out var zone)) return null;
        var local=target.LocalDate.ToDateTime(target.LocalStart);
        if (zone.IsInvalidTime(local)||zone.IsAmbiguousTime(local)) return null;
        var time=new DateTimeOffset(local,zone.GetUtcOffset(local)).ToUniversalTime();
        if (time<=now || time>now.AddDays(90)) return null;
        var samples=await core.Database.SqlQuery<QuietSlotSample>($"""
            SELECT BranchId,LocalDate,LocalStart,IsHoliday,AvailableSeatMinutes,OccupiedSeatMinutes,
                SearchRequests,NetSalesRial,PriorOfferOrders,Weather
            FROM v3.RestaurantQuietSlotObservations
            WHERE BranchId={branch} AND LocalDate>={target.LocalDate.AddDays(-90)} AND LocalDate<{target.LocalDate}
                AND LocalStart={target.LocalStart} AND IsHoliday={target.IsHoliday}
            """).ToListAsync(ct);
        var result=RestaurantQuietSlotAdvisor.Evaluate(branch,target,samples);
        await tx.CommitAsync(ct);
        return new(target.LocalDate,target.LocalStart,result);
    }
}
