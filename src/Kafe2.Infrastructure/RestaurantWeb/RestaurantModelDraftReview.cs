using System.Text;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum RestaurantDraftKind { Menu, Advertisement }
public enum RestaurantDraftReviewState { NeedsOwnerReview, NotAvailable, Forbidden, Rejected }
public sealed record RestaurantDraftReview(RestaurantDraftReviewState State,string? Title=null,long? VerifiedPriceRial=null,
    int? VerifiedDiscountBasisPoints=null)
{
    public bool CanPublish => false;
}
public sealed record RestaurantPaymentReviewEvidence(long AttemptCount,long UnresolvedCount,bool NeedsManualReview)
{
    public long PaymentsWithRepeatedDeclines { get; init; }
    public bool CanBlockAccount => false;
}

/// <summary>Grounds model output in server facts. This service never mutates business data or publishes text.</summary>
public sealed class RestaurantModelDraftReview(KafeDbContext db,TimeProvider clock)
{
    internal async Task<bool> IsScopedOwner(OrganizationSessionPrincipal? principal,Guid branch,CancellationToken ct)
    {
        if(principal is null || principal.UserId==Guid.Empty || branch==Guid.Empty || principal.ExpiresUtc<=clock.GetUtcNow())
            return false;
        var now=clock.GetUtcNow();
        return await (from b in db.Branches.AsNoTracking()
            join business in db.Businesses.AsNoTracking() on b.BusinessId equals business.Id
            join user in db.Users.AsNoTracking() on business.OwnerId equals user.Id
            where b.Id==branch&&business.Type==VenueType.Restaurant&&user.Id==principal.UserId&&user.TwoFactorEnabled&&
                (user.LockoutEnd==null||user.LockoutEnd<=now)&&b.BusinessReview==ReviewState.Accepted&&
                b.OwnerAcceptance==ReviewState.Accepted&&b.MapReview==ReviewState.Accepted
            select b.Id).AnyAsync(ct);
    }

    public async Task<RestaurantDraftReview> ReviewAsync(OrganizationSessionPrincipal? principal,Guid branch,
        RestaurantDraftKind purpose,string? untrustedReply,CancellationToken ct=default)
    {
        if(!await IsScopedOwner(principal,branch,ct)) return new(RestaurantDraftReviewState.Forbidden);
        if(!Enum.IsDefined(purpose)||!TryGetReference(untrustedReply,
            purpose==RestaurantDraftKind.Menu?"menu":"advertisement",out var id))
            return new(RestaurantDraftReviewState.Rejected);
        var now=clock.GetUtcNow();
        if(purpose==RestaurantDraftKind.Menu)
        {
            var item=await (from v in db.Set<MenuVariant>().AsNoTracking()
                join m in db.Set<MenuItem>().AsNoTracking() on v.ItemId equals m.Id
                join price in db.Set<MenuVariantPrice>().AsNoTracking() on v.Id equals price.VariantId
                where v.Id==id&&v.BranchId==branch&&m.BranchId==branch&&m.IsActive&&
                    (v.StockOnHand==null||v.StockOnHand>0)&&price.PriceRial>0&&price.EffectiveFromUtc<=now&&
                    (price.EffectiveUntilUtc==null||price.EffectiveUntilUtc>now)
                orderby price.EffectiveFromUtc descending, price.Id descending
                select new {m.Name,v.SizeName,price.PriceRial}).FirstOrDefaultAsync(ct);
            return item is null ? new(RestaurantDraftReviewState.NotAvailable)
                : new(RestaurantDraftReviewState.NeedsOwnerReview,
                    string.IsNullOrWhiteSpace(item.SizeName)?item.Name:item.Name+" · "+item.SizeName,item.PriceRial);
        }
        var minimum = (await new GlobalOfferFloorStore(db, clock).ReadAsync(ct)).MinimumBasisPoints;
        var offer=await (from o in db.Set<BranchOffer>().AsNoTracking()
            join b in db.Branches.AsNoTracking() on o.BranchId equals b.Id
            join c in db.Cities.AsNoTracking() on b.CityId equals c.Id
            where o.Id==id&&o.BranchId==branch&&o.OwnerApproval==ReviewState.Accepted&&o.ManagerApproval==ReviewState.Accepted&&
                o.StoppedUtc==null&&o.DiscountBasisPoints>=minimum&&o.DiscountBasisPoints<10000
            select new {b.Name,c.TimeZoneId,o.DiscountBasisPoints,o.FirstLocalDate,o.LastLocalDate}).SingleOrDefaultAsync(ct);
        if(offer is null) return new(RestaurantDraftReviewState.NotAvailable);
        var local=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,TimeZoneInfo.FindSystemTimeZoneById(offer.TimeZoneId)).DateTime);
        return local<offer.FirstLocalDate||local>offer.LastLocalDate ? new(RestaurantDraftReviewState.NotAvailable)
            : new(RestaurantDraftReviewState.NeedsOwnerReview,offer.Name,VerifiedDiscountBasisPoints:offer.DiscountBasisPoints);
    }

    public async Task<RestaurantPaymentReviewEvidence?> ReviewPaymentSignalsAsync(OrganizationSessionPrincipal? principal,
        Guid branch,CancellationToken ct=default)
    {
        var now=clock.GetUtcNow();
        if(principal is null || principal.UserId==Guid.Empty || branch==Guid.Empty || principal.ExpiresUtc<=now)
            return null;
        var windowStart=now.AddDays(-1);
        // Keep authorization and all counters in one SQL statement; no account or payment identifier is returned.
        var totals=(await db.Database.SqlQuery<PaymentSignalTotals>($"""
            WITH Authorized AS (
                SELECT b.Id
                  FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId
                  JOIN dbo.AspNetUsers u ON u.Id=z.OwnerId
                 WHERE b.Id={branch} AND z.Type={(int)VenueType.Restaurant} AND u.Id={principal.UserId}
                   AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
                   AND b.BusinessReview={(int)ReviewState.Accepted} AND b.OwnerAcceptance={(int)ReviewState.Accepted}
                   AND b.MapReview={(int)ReviewState.Accepted}
            ),
            PerPayment AS (
                SELECT p.State,COUNT_BIG(*) AS Attempts,
                       COUNT_BIG(CASE WHEN a.State={(int)PaymentState.Declined} THEN 1 END) AS Declines
                  FROM dbo.GatewayAttempts a JOIN dbo.PurchasePayments p ON a.PaymentId=p.Id
                  JOIN dbo.Purchases o ON p.PurchaseId=o.Id JOIN Authorized s ON o.BranchId=s.Id
                 WHERE a.StartedUtc>={windowStart} AND a.StartedUtc<={now}
                 GROUP BY p.Id,p.State
            ),
            Totals AS (
                SELECT COALESCE(SUM(Attempts),CONVERT(bigint,0)) AS AttemptCount,
                       COUNT_BIG(CASE WHEN State={(int)PaymentState.Uncertain} THEN 1 END) AS UnresolvedCount,
                       COUNT_BIG(CASE WHEN Declines>=3 AND State NOT IN ({(int)PaymentState.Received},
                           {(int)PaymentState.Reversed}) THEN 1 END) AS RepeatedDeclineCount
                  FROM PerPayment
            )
            SELECT t.AttemptCount,t.UnresolvedCount,t.RepeatedDeclineCount FROM Authorized a CROSS JOIN Totals t
            """).ToListAsync(ct)).SingleOrDefault();
        return totals is null ? null : new(totals.AttemptCount,totals.UnresolvedCount,
            totals.UnresolvedCount>0 || totals.RepeatedDeclineCount>0)
            {PaymentsWithRepeatedDeclines=totals.RepeatedDeclineCount};
    }

    private sealed record PaymentSignalTotals(long AttemptCount,long UnresolvedCount,long RepeatedDeclineCount);


    private static bool TryGetReference(string? value,string kind,out Guid id)
    {
        id=Guid.Empty;
        if(string.IsNullOrWhiteSpace(value)||Encoding.UTF8.GetByteCount(value)>512)return false;
        try{
            using var json=JsonDocument.Parse(value,new JsonDocumentOptions{MaxDepth=3});
            var r=json.RootElement;
            return r.ValueKind==JsonValueKind.Object&&r.EnumerateObject().Count()==2&&
                r.TryGetProperty("draft",out var d)&&d.ValueKind==JsonValueKind.String&&d.GetString()==kind&&
                r.TryGetProperty("reference",out var p)&&p.ValueKind==JsonValueKind.String&&p.TryGetGuid(out id)&&id!=Guid.Empty;
        }catch(JsonException){return false;}
    }
}
