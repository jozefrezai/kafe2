using Kafe2.Domain.Trading;
using System.Data;
using Kafe2.Application.Finance;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticCouponOutcome { Disabled, Missing, Forbidden, Ineligible, Capacity, Budget, Replayed, Held, AwaitPaymentStatus, Released, Captured }
public sealed record SyntheticCouponResult(SyntheticCouponOutcome Outcome, Guid? ReservationId=null, CouponQuote? Quote=null);

/// <summary>Local acceptance writer. Reserves V2 capacity/budget only; it does not change or charge a V1 purchase.</summary>
public sealed class SyntheticCouponHoldWriter(KafeGrowthDbContext db, TimeProvider clock)
{
    private sealed class PurchaseBasis
    {
        public Guid BuyerId { get; set; }
        public Guid CityId { get; set; }
        public Guid BranchId { get; set; }
        public long PayableRial { get; set; }
        public int DiscountBasisPoints { get; set; }
        public int State { get; set; }
        public DateTimeOffset? HoldExpiresUtc { get; set; }
        public int HasConfirmedFunds { get; set; }
        public int HasOtherConfirmed { get; set; }
    }

    public async Task<SyntheticCouponResult> ReserveAsync(Guid campaignId, Guid purchaseId, Guid authenticatedCustomer,
        Guid requestId, CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticCouponOutcome.Disabled);
        if(campaignId==Guid.Empty||purchaseId==Guid.Empty||authenticatedCustomer==Guid.Empty||requestId==Guid.Empty)return new(SyntheticCouponOutcome.Missing);
        EnsureFresh();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var result=await ReserveInTransactionAsync(campaignId,purchaseId,authenticatedCustomer,requestId,ct);
        if(result.Outcome==SyntheticCouponOutcome.Held)await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<SyntheticCouponResult> ReserveInTransactionAsync(Guid campaignId,Guid purchaseId,Guid authenticatedCustomer,
        Guid requestId,CancellationToken ct)
    {
        if(!Allowed()||db.Database.CurrentTransaction is null||db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Reserve only inside an isolated transaction with a fresh tracker.");
        if(!await LockPurchase(purchaseId,ct)||!await LockCampaign(campaignId,ct))return new(SyntheticCouponOutcome.Missing);
        var order=await db.Database.SqlQuery<PurchaseBasis>($"""
            SELECT p.PayerId AS BuyerId,b.State,b.HoldExpiresUtc,p.BranchId,br.CityId,p.PayableRial,p.DiscountBasisPoints,
              CASE WHEN EXISTS(SELECT 1 FROM dbo.PurchasePayments f WHERE f.PurchaseId=p.Id AND f.State={(int)PaymentState.Received}) THEN 1 ELSE 0 END AS HasConfirmedFunds,
              CASE WHEN EXISTS(SELECT 1 FROM dbo.Purchases old JOIN dbo.LedgerDocuments d ON d.PurchaseId=old.Id
                   WHERE old.PayerId=p.PayerId AND old.Id<>p.Id AND d.EventKey LIKE 'invoice:close:%')
                   THEN 1 ELSE 0 END AS HasOtherConfirmed
            FROM dbo.Purchases p JOIN dbo.Bookings b ON b.Id=p.BookingId JOIN dbo.Branches br ON br.Id=p.BranchId
            WHERE p.Id={purchaseId}
            """).SingleOrDefaultAsync(ct);
        if(order is null)return new(SyntheticCouponOutcome.Missing);
        if(order.BuyerId!=authenticatedCustomer)return new(SyntheticCouponOutcome.Forbidden);
        var replay=await db.Set<CouponReservation>().AsNoTracking().SingleOrDefaultAsync(r=>r.CouponId==campaignId&&r.RequestId==requestId,ct);
        if(replay is not null)return replay.PurchaseId==purchaseId&&replay.CustomerId==authenticatedCustomer
            ?new(SyntheticCouponOutcome.Replayed,replay.Id):new(SyntheticCouponOutcome.Forbidden);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.Coupons&&f.Enabled,ct))
            return new(SyntheticCouponOutcome.Disabled);
        var now=clock.GetUtcNow();
        if(order.State!=(int)BookingState.Held||order.HasConfirmedFunds!=0||order.HoldExpiresUtc is not { } checkoutExpiry||checkoutExpiry<=now)return new(SyntheticCouponOutcome.Ineligible);
        var coupon=await db.Set<CouponCampaign>().SingleAsync(x=>x.Id==campaignId,ct);
        var used=await db.Set<CouponReservation>().CountAsync(r=>r.CouponId==campaignId&&r.CustomerId==authenticatedCustomer&&
            r.State!=CouponReservationState.Released,ct);
        var otherCode=await db.Set<CouponReservation>().AnyAsync(r=>r.PurchaseId==purchaseId&&r.State!=CouponReservationState.Released,ct);
        if(otherCode&&await (from r in db.Set<CouponReservation>() join old in db.Set<CouponCampaign>() on r.CouponId equals old.Id
            where r.PurchaseId==purchaseId&&r.State!=CouponReservationState.Released&&!old.Stackable select r.Id).AnyAsync(ct))
            return new(SyntheticCouponOutcome.Ineligible);
        var opted=await db.Set<OptionalServiceSelection>().AsNoTracking().Where(s=>s.PurchaseId==purchaseId).ToListAsync(ct);
        long service;
        try { service=PriceAndRefundPolicy.ApplyDiscount(opted.Sum(s=>checked(s.UnitPriceRial*s.Quantity)),order.DiscountBasisPoints); }
        catch(OverflowException){return new(SyntheticCouponOutcome.Ineligible);}
        var quote=GrowthPromotionPolicy.QuoteCoupon(
            new CouponTerms(coupon.Enabled,coupon.CityId,coupon.BranchId,coupon.StartsUtc,coupon.EndsUtc,coupon.Stackable,coupon.FirstPurchaseOnly,
                coupon.MinimumOrderRial,coupon.FixedDiscountRial,coupon.DiscountBasisPoints,coupon.PlatformFundingBasisPoints),
            new CouponQuoteInput(order.CityId,order.BranchId,now,order.PayableRial,service,opted.All(s=>s.ConsentVersion>0&&s.CustomerId==authenticatedCustomer),
                otherCode,order.HasOtherConfirmed==0,coupon.TotalLimit-coupon.ReservedCount-coupon.UsedCount,
                coupon.PerCustomerLimit-used,coupon.BudgetRial-coupon.HeldBudgetRial-coupon.SpentRial));
        if(quote.Outcome!=CampaignOutcome.Accepted)
            return new(quote.Outcome switch
            {
                CampaignOutcome.Capacity=>SyntheticCouponOutcome.Capacity,
                CampaignOutcome.Budget=>SyntheticCouponOutcome.Budget,
                CampaignOutcome.Disabled=>SyntheticCouponOutcome.Disabled,
                _=>SyntheticCouponOutcome.Ineligible
            });
        var expiry=now.AddMinutes(10);
        if(coupon.EndsUtc<expiry)expiry=coupon.EndsUtc;
        if(checkoutExpiry<expiry)expiry=checkoutExpiry;
        var hold=new CouponReservation {Id=Guid.NewGuid(),CouponId=campaignId,PurchaseId=purchaseId,
            CustomerId=authenticatedCustomer,RequestId=requestId,State=CouponReservationState.Held,
            DiscountRial=quote.DiscountRial,PlatformFundingRial=quote.SiteRial,BranchFundingRial=quote.BranchRial,HeldUtc=now,ExpiresUtc=expiry};
        coupon.ReservedCount++;
        coupon.HeldBudgetRial=checked(coupon.HeldBudgetRial+quote.DiscountRial);
        db.Add(hold);
        await db.SaveChangesAsync(ct);
        return new(SyntheticCouponOutcome.Held,hold.Id,quote);
    }

    public async Task<SyntheticCouponResult> ReleaseDeclinedAsync(Guid reservationId,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticCouponOutcome.Disabled);
        EnsureFresh();
        var identity=await db.Set<CouponReservation>().AsNoTracking().Where(r=>r.Id==reservationId)
            .Select(r=>new{r.CouponId,r.PurchaseId}).SingleOrDefaultAsync(ct);
        if(identity?.PurchaseId is not { } purchaseId)return new(SyntheticCouponOutcome.Missing);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        if(!await LockPurchase(purchaseId,ct)||!await LockCampaign(identity.CouponId,ct))return new(SyntheticCouponOutcome.Missing);
        var hold=await db.Set<CouponReservation>().SingleAsync(r=>r.Id==reservationId,ct);
        if(hold.State==CouponReservationState.Released)return new(SyntheticCouponOutcome.Replayed,hold.Id);
        if(hold.State!=CouponReservationState.Held)return new(SyntheticCouponOutcome.Ineligible);
        // No release while any payment is pending, unknown or received; gateway reconciliation owns definitive state.
        var declined=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.PurchasePayments f WHERE f.PurchaseId={purchaseId})
              AND NOT EXISTS(SELECT 1 FROM dbo.PurchasePayments f WHERE f.PurchaseId={purchaseId} AND f.State<>{(int)PaymentState.Declined})
              AND NOT EXISTS(SELECT 1 FROM dbo.GatewayAttempts a JOIN dbo.PurchasePayments f ON f.Id=a.PaymentId
                  WHERE f.PurchaseId={purchaseId} AND a.State<>{(int)PaymentState.Declined})
              THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);
        if(declined!=1)return new(SyntheticCouponOutcome.AwaitPaymentStatus,hold.Id);
        var campaign=await db.Set<CouponCampaign>().SingleAsync(x=>x.Id==identity.CouponId,ct);
        if(campaign.ReservedCount<=0||campaign.HeldBudgetRial<hold.DiscountRial)return new(SyntheticCouponOutcome.Ineligible);
        campaign.ReservedCount--;
        campaign.HeldBudgetRial-=hold.DiscountRial;
        hold.State=CouponReservationState.Released;
        hold.CompletedUtc=clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SyntheticCouponOutcome.Released,hold.Id);
    }

    private async Task<bool> LockPurchase(Guid id,CancellationToken ct)=>
        (await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Purchases WITH (UPDLOCK,HOLDLOCK) WHERE Id={id}
            """).SingleOrDefaultAsync(ct))==id;
    private async Task<bool> LockCampaign(Guid id,CancellationToken ct)=>
        (await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.CouponCampaigns WITH (UPDLOCK,HOLDLOCK) WHERE Id={id}
            """).SingleOrDefaultAsync(ct))==id;
    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
    private void EnsureFresh()
    {
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
    }
}

