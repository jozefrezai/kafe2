using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    private sealed record MarketerInsightRow(Guid Id,Guid BranchId,string BranchName,long AmountRial,
        DateTimeOffset EarnedAtUtc,int PayoutState,DateTimeOffset? StatusAtUtc,
        decimal EarnedTotal,decimal PendingTotal,decimal PaidTotal,int BucketIndex,decimal BucketEarnedRial,long DetailRank,long BucketRank,long BranchRank,long BranchEarnedCount,decimal BranchEarnedRial,decimal BranchPendingRial,decimal BranchPaidRial);

    internal static async Task<IResult> MarketerInsights(KafeDbContext core,Guid user,Guid city,int days,
        DateTimeOffset untilUtc,CancellationToken ct)
    {
        if(!Kafe2.Web.MarketerInsightsRange.TryWindow(days,untilUtc,out var fromUtc)) return Results.BadRequest();

        var bucketWidth=Kafe2.Web.MarketerInsightsRange.BucketWidth(days);
        var bucketNanoseconds=bucketWidth.Ticks*100;
        var scoped = from b in core.Branches.AsNoTracking()
                     join v in core.Businesses.AsNoTracking() on b.BusinessId equals v.Id
                     where b.CityId==city && v.Type==VenueType.Cafe &&
                       (v.RecruitedById==user || (from a in core.Set<ScopedRoleAssignment>().AsNoTracking()
                         join p in core.Set<RolePermission>().AsNoTracking() on a.RoleId equals p.RoleId
                         where a.UserId==user && a.BranchId==b.Id &&
                            (p.PermissionKey=="Offers.Draft" || p.PermissionKey=="Commission.Configure")
                         select a.BranchId).Any())
                     orderby b.Name,b.Id
                     select new { b.Id,b.Name,introduced=v.RecruitedById==user,b.OwnerAcceptance,b.MapReview,b.BusinessReview };
        var introduced=await scoped.Where(x=>x.introduced).GroupBy(_=>1).Select(g=>new {
            Count=g.Count(), Approved=g.Count(x=>x.BusinessReview==ReviewState.Accepted)
        }).SingleOrDefaultAsync(ct);
        var cafeRows=await scoped.Take(80).ToListAsync(ct);
        var cafes=cafeRows.Select(x=>new {x.Id,x.Name,x.introduced,ownerStatus=x.OwnerAcceptance.ToString(),
            mapStatus=x.MapReview.ToString(),businessStatus=x.BusinessReview.ToString()});
        bool hasFunding=false;
        List<MarketerInsightRow> rows=[];
        if(Enabled)
        {
            await using var db=Open(core);
            hasFunding=await db.FeatureActivations.AsNoTracking()
                .AnyAsync(x=>x.Feature==GrowthFeature.MarketerRewards && x.Enabled,ct);
            if(hasFunding)
                rows=await db.Database.SqlQuery<MarketerInsightRow>($"""
                    WITH Eligible AS(
                        SELECT a.Id,b.Id BranchId,b.Name BranchName,a.GrantedRial AmountRial,a.RecordedUtc EarnedAtUtc,
                            COALESCE(last.State,0) PayoutState,last.RecordedUtc StatusAtUtc
                        FROM v2.MarketerRewardEvents a
                        JOIN v2.MarketerRewardPeriods p ON p.Id=a.PeriodId AND p.ProgramId=a.ProgramId
                            AND p.MarketerId=a.BeneficiaryId
                        JOIN dbo.Purchases o ON o.Id=a.PurchaseId AND o.BranchId=p.BranchId
                        JOIN dbo.Branches b ON b.Id=p.BranchId
                        JOIN dbo.Businesses v ON v.Id=b.BusinessId
                        OUTER APPLY (SELECT TOP(1) d.State,d.RecordedUtc
                            FROM v2.MarketerPayoutPreviewEvents d
                            WHERE d.AwardId=a.Id AND d.RecordedUtc<{untilUtc} AND d.RecordedUtc>=a.RecordedUtc
                            ORDER BY d.Revision DESC) last
                        WHERE a.BeneficiaryId={user} AND b.CityId={city} AND v.Type={(int)VenueType.Cafe}
                            AND a.RecordedUtc<{untilUtc}
                            AND (v.RecruitedById={user} OR EXISTS(
                                SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions rp ON rp.RoleId=s.RoleId
                                WHERE s.UserId={user} AND s.BranchId=b.Id
                                   AND rp.PermissionKey IN ('Offers.Draft','Commission.Configure')))
                            AND (a.RecordedUtc>={fromUtc} OR (last.State=2 AND last.RecordedUtc>={fromUtc}))
                    ), Bucketed AS (
                        SELECT *,CASE WHEN EarnedAtUtc>={fromUtc} THEN
                            CONVERT(int,DATEDIFF_BIG(nanosecond,{fromUtc},EarnedAtUtc)/{bucketNanoseconds}) ELSE -1 END BucketIndex
                        FROM Eligible
                    ), Ranked AS (
                    SELECT Id,BranchId,BranchName,AmountRial,EarnedAtUtc,PayoutState,StatusAtUtc,BucketIndex,
                        ROW_NUMBER() OVER(ORDER BY COALESCE(StatusAtUtc,EarnedAtUtc) DESC,Id) DetailRank,
                        ROW_NUMBER() OVER(PARTITION BY BucketIndex ORDER BY Id) BucketRank,
                        ROW_NUMBER() OVER(PARTITION BY BranchId ORDER BY Id) BranchRank,
                        COUNT_BIG(CASE WHEN BucketIndex>=0 THEN 1 END) OVER(PARTITION BY BranchId) BranchEarnedCount,
                        CONVERT(decimal(28,0),SUM(CASE WHEN BucketIndex>=0 THEN CONVERT(decimal(38,0),AmountRial) ELSE 0 END) OVER(PARTITION BY BranchId)) BranchEarnedRial,
                        CONVERT(decimal(28,0),SUM(CASE WHEN BucketIndex>=0 AND PayoutState<>2 THEN CONVERT(decimal(38,0),AmountRial) ELSE 0 END) OVER(PARTITION BY BranchId)) BranchPendingRial,
                        CONVERT(decimal(28,0),SUM(CASE WHEN PayoutState=2 AND StatusAtUtc>={fromUtc} THEN CONVERT(decimal(38,0),AmountRial) ELSE 0 END) OVER(PARTITION BY BranchId)) BranchPaidRial,
                        CONVERT(decimal(28,0),SUM(CASE WHEN BucketIndex>=0 THEN CONVERT(decimal(38,0),AmountRial) ELSE 0 END) OVER(PARTITION BY BucketIndex)) BucketEarnedRial,
                        CONVERT(decimal(28,0),SUM(CASE WHEN EarnedAtUtc>={fromUtc} THEN CONVERT(decimal(38,0),AmountRial) ELSE 0 END) OVER()) EarnedTotal,
                        CONVERT(decimal(28,0),SUM(CASE WHEN EarnedAtUtc>={fromUtc} AND PayoutState<>2 THEN CONVERT(decimal(38,0),AmountRial) ELSE 0 END) OVER()) PendingTotal,
                        CONVERT(decimal(28,0),SUM(CASE WHEN PayoutState=2 AND StatusAtUtc>={fromUtc} THEN CONVERT(decimal(38,0),AmountRial) ELSE 0 END) OVER()) PaidTotal
                    FROM Bucketed
                    )
                    SELECT * FROM Ranked WHERE DetailRank<=80 OR (BucketIndex>=0 AND BucketRank=1) OR BranchRank=1
                    ORDER BY DetailRank
                    """).ToListAsync(ct);
        }
        var totals=rows.FirstOrDefault();
        var series=Kafe2.Web.MarketerInsightsRange.Series(days,fromUtc,
            rows.Where(x=>x.BucketRank==1 && x.BucketIndex>=0).ToDictionary(x=>x.BucketIndex,x=>x.BucketEarnedRial));
        var byBranch=rows.Where(x=>x.BranchRank==1).ToDictionary(x=>x.BranchId);
        var branchMetrics=cafeRows.Select(c=>{
            byBranch.TryGetValue(c.Id,out var b);
            return new { branchId=c.Id, enabled=hasFunding, earnedCount=b?.BranchEarnedCount??0,
                earnedRial=b?.BranchEarnedRial??0, pendingRial=b?.BranchPendingRial??0, simulatedPaidRial=b?.BranchPaidRial??0 };
        });
        return Results.Ok(new{preview=true,bankConnected=false,fromUtc,untilUtc,days,cafes,series,branchMetrics,
            introducedCount=introduced?.Count??0,approvedIntroducedCount=introduced?.Approved??0,
            financial=new {enabled=hasFunding,earnedRial=totals?.EarnedTotal??0,pendingRial=totals?.PendingTotal??0,
                simulatedPaidRial=totals?.PaidTotal??0,bankPaidRial=(decimal?)null},
            settlements=rows.Where(x=>x.DetailRank<=80).Select(x=>new{x.Id,x.BranchId,x.BranchName,x.AmountRial,x.EarnedAtUtc,
                status=Kafe2.Web.MarketerInsightsRange.PayoutStatus(x.PayoutState),x.StatusAtUtc})});
    }
}
