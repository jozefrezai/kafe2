using Kafe2.Application.RestaurantWeb;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum QuietDraftStatus { Created, Replayed, NotRecommended, Forbidden, Incompatible, Invalid }
public sealed record QuietDraftRequest(Guid RequestId,Guid BranchId,TimeOnly EndsAtLocal,int BasisPoints,int Quota);
public sealed record QuietDraftResult(QuietDraftStatus Status,Guid? OfferId=null);

/// <summary>First-party evidence can suggest a draft; it cannot approve or publish one.</summary>
public sealed class RestaurantQuietDraftWriter(KafeDbContext core,TimeProvider clock)
{
    private sealed record Scope(string TimeZoneId);
    private sealed record Prior(Guid OfferId,Guid ActorId,DateOnly LocalDate,TimeOnly LocalStart,TimeOnly LocalEnd,int BasisPoints,int Quota);

    public async Task<QuietDraftResult> ConfirmDraftAsync(OrganizationSessionPrincipal? owner,QuietDraftRequest input,
        QuietSlotTarget trustedTarget,OfferLimits platformLimits,CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(trustedTarget);
        var now=clock.GetUtcNow().ToUniversalTime();
        if(owner is null || owner.UserId==Guid.Empty || owner.ExpiresUtc<=now) return new(QuietDraftStatus.Forbidden);
        var start=trustedTarget.LocalStart;
        var local=trustedTarget.LocalDate;
        if(input.RequestId==Guid.Empty || input.BranchId==Guid.Empty || local.Year<2000 || input.Quota is <1 or >1000 ||
            input.EndsAtLocal<=start || (input.EndsAtLocal-start).TotalMinutes is <15 or >120 ||
            platformLimits.MinimumBasisPoints is <1 or >=10000 || platformLimits.MaximumBasisPoints>=10000 ||
            input.BasisPoints<platformLimits.MinimumBasisPoints || input.BasisPoints>platformLimits.MaximumBasisPoints)
            return new(QuietDraftStatus.Invalid);
        if(core.Database.CurrentTransaction is not null || core.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh offer permission context.");

        await using var tx=await core.Database.BeginTransactionAsync(ct);
        if(!await BookingAllocation.Lock(core,"AspNetUsers",owner.UserId,ct) ||
            !await BookingAllocation.Lock(core,"Branches",input.BranchId,ct))
            return new(QuietDraftStatus.Forbidden);
        var scope=(await core.Database.SqlQuery<Scope>($"""
            SELECT c.TimeZoneId FROM dbo.Branches b JOIN dbo.Cities c ON c.Id=b.CityId
            JOIN dbo.Businesses z ON z.Id=b.BusinessId JOIN dbo.AspNetUsers u ON u.Id=z.OwnerId
            WHERE b.Id={input.BranchId} AND z.Type=2 AND z.OwnerId={owner.UserId}
                AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
                AND b.BusinessReview=1 AND b.OwnerAcceptance=1 AND b.MapReview=1
            """).ToListAsync(ct)).SingleOrDefault();
        if(scope is null) return new(QuietDraftStatus.Forbidden);
        var prior=(await core.Database.SqlQuery<Prior>($"""
            SELECT OfferId,ActorId,LocalDate,LocalStart,LocalEnd,BasisPoints,Quota
            FROM v3.RestaurantQuietDraftLinks WHERE BranchId={input.BranchId} AND RequestId={input.RequestId}
            """).ToListAsync(ct)).SingleOrDefault();
        if(prior is not null)
            return prior.ActorId==owner.UserId && prior.LocalDate==local && prior.LocalStart==start &&
                prior.LocalEnd==input.EndsAtLocal && prior.BasisPoints==input.BasisPoints && prior.Quota==input.Quota
                ?new(QuietDraftStatus.Replayed,prior.OfferId):new(QuietDraftStatus.Incompatible);
        var zone=TimeZoneInfo.FindSystemTimeZoneById(scope.TimeZoneId);
        var localStart=local.ToDateTime(start);
        var localStop=local.ToDateTime(input.EndsAtLocal);
        if(zone.IsInvalidTime(localStart)||zone.IsInvalidTime(localStop)||zone.IsAmbiguousTime(localStart)||
            zone.IsAmbiguousTime(localStop)) return new(QuietDraftStatus.Invalid);
        var appointment=new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localStart,zone));
        if(appointment<=now || appointment>now.AddDays(90)) return new(QuietDraftStatus.Invalid);
        var rows=await core.Database.SqlQuery<QuietSlotSample>($"""
            SELECT BranchId,LocalDate,LocalStart,IsHoliday,AvailableSeatMinutes,OccupiedSeatMinutes,SearchRequests,
                NetSalesRial,PriorOfferOrders,Weather
            FROM v3.RestaurantQuietSlotObservations WITH(HOLDLOCK)
            WHERE BranchId={input.BranchId} AND LocalDate>={local.AddDays(-90)} AND LocalDate<{local}
                AND LocalStart={start} AND IsHoliday={trustedTarget.IsHoliday}
            """).ToListAsync(ct);
        var advice=RestaurantQuietSlotAdvisor.Evaluate(input.BranchId,trustedTarget,rows);
        if(advice.Decision!=QuietSlotDecision.Candidate) return new(QuietDraftStatus.NotRecommended);

        var id=Guid.NewGuid();
        core.Add(new BranchOffer
        {
            Id=id,BranchId=input.BranchId,DraftedById=owner.UserId,FirstLocalDate=local,LastLocalDate=local,
            StartsAtLocal=start,EndsAtLocal=input.EndsAtLocal,DiscountBasisPoints=input.BasisPoints,
            QuotaPerWindow=input.Quota,OwnerApproval=ReviewState.Pending,ManagerApproval=ReviewState.Pending
        });
        core.Add(new AuditRecord
        {
            Id=Guid.NewGuid(),ActorId=owner.UserId,BranchId=input.BranchId,CorrelationId=input.RequestId,
            TargetId=id,TargetKind="BranchOffer",Action="OfferDrafted",RecordedUtc=now
        });
        await core.SaveChangesAsync(ct);
        await core.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.RestaurantQuietDraftLinks(BranchId,RequestId,ActorId,OfferId,LocalDate,LocalStart,LocalEnd,
                BasisPoints,Quota,SampleCount,CreatedUtc) VALUES({input.BranchId},{input.RequestId},{owner.UserId},{id},
                {local},{start},{input.EndsAtLocal},{input.BasisPoints},{input.Quota},{advice.SampleCount},{now});
            """,ct);
        await tx.CommitAsync(ct);
        return new(QuietDraftStatus.Created,id);
    }
}