using System.Data;
using System.Text.RegularExpressions;
using Kafe2.Application.Growth;
using Kafe2.Application.Finance;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SandboxSponsorPost { Disabled, Missing, Waiting, NeedsReview, Late, Posted, Replayed, Released }

/// <summary>Unit/integration test runner only: posts a balanced V2 proof and updates the coupon test budget in one transaction.
/// It is not a gateway worker, never changes V1 payment or accounting rows, and has no production HTTP entry point.</summary>
public sealed class SponsoredSandboxSettlementWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    private sealed class CurrentBasis
    {
        public long NetMenuRial{get;set;}
        public int Rate{get;set;}
        public DateTimeOffset HeldUtc{get;set;}
    }
    private sealed class Snapshot
    {
        public Guid CustomerId{get;set;} public Guid PaymentId{get;set;} public Guid CouponHoldId{get;set;}
        public long GrossRial{get;set;} public long WalletRial{get;set;} public long GatewayRial{get;set;}
        public long SiteSponsorRial{get;set;} public long BranchSponsorRial{get;set;}
        public DateTimeOffset FrozenUtc{get;set;} public DateTimeOffset ExpiresUtc{get;set;}
    }

    public async Task<SandboxSponsorPost> RecordAsync(SponsoredCaptureEvidence evidence,CancellationToken ct=default)
    {
        if(!Allowed())return SandboxSponsorPost.Disabled;
        if(evidence.Checkout==Guid.Empty)return SandboxSponsorPost.Missing;
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh sponsored settlement test context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var purchase=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Purchases WITH(UPDLOCK,HOLDLOCK) WHERE Id={evidence.Checkout}
            """).SingleOrDefaultAsync(ct);
        if(purchase!=evidence.Checkout)return SandboxSponsorPost.Missing;
        var snapshot=await db.Database.SqlQuery<Snapshot>($"""
            SELECT CustomerId,PaymentId,CouponHoldId,GrossRial,WalletRial,GatewayRial,SiteSponsorRial,BranchSponsorRial,FrozenUtc,ExpiresUtc
            FROM v2.SponsoredCheckoutSnapshots WHERE PurchaseId={purchase}
            """).SingleOrDefaultAsync(ct);
        if(snapshot is null||snapshot.CustomerId!=evidence.Customer||snapshot.PaymentId!=evidence.Payment||
            snapshot.CouponHoldId!=evidence.Coupon)return SandboxSponsorPost.Missing;
        var now=clock.GetUtcNow();
        var plan=new SponsoredFunding(snapshot.GrossRial,snapshot.WalletRial,snapshot.GatewayRial,snapshot.SiteSponsorRial,snapshot.BranchSponsorRial);
        var hold=new SponsoredCaptureHold(purchase,snapshot.CustomerId,snapshot.PaymentId,snapshot.CouponHoldId,
            snapshot.FrozenUtc,snapshot.ExpiresUtc,plan);
        var recorded=await db.Database.SqlQuery<Guid>($"""
            SELECT TestReceiptId AS [Value] FROM v2.SponsoredSettlementSandbox WHERE PurchaseId={purchase}
            """).SingleOrDefaultAsync(ct);
        var decision=SponsoredCapturePolicy.Check(hold,evidence,now,recorded==Guid.Empty?null:new(purchase,recorded));
        if(decision==SponsoredCaptureOutcome.Replayed)return SandboxSponsorPost.Replayed;
        if(decision==SponsoredCaptureOutcome.Waiting)return SandboxSponsorPost.Waiting;
        if(decision==SponsoredCaptureOutcome.LateReceipt)return SandboxSponsorPost.Late;
        if(decision is not (SponsoredCaptureOutcome.Declined or SponsoredCaptureOutcome.Accepted))return SandboxSponsorPost.NeedsReview;
        if(decision==SponsoredCaptureOutcome.Accepted&&await db.Set<CouponReservation>().AsNoTracking()
            .AnyAsync(x=>x.PurchaseId==purchase&&x.Id!=snapshot.CouponHoldId&&x.State!=CouponReservationState.Released,ct))
            return SandboxSponsorPost.NeedsReview;
        if(decision==SponsoredCaptureOutcome.Accepted)
        {
            var basis=await db.Database.SqlQuery<CurrentBasis>($"""
                SELECT p.PayableRial AS NetMenuRial,p.DiscountBasisPoints AS Rate,h.HeldUtc
                FROM dbo.Purchases p JOIN v2.CouponReservations h ON h.PurchaseId=p.Id
                WHERE p.Id={purchase} AND h.Id={snapshot.CouponHoldId} AND h.CustomerId={snapshot.CustomerId}
                """).SingleOrDefaultAsync(ct);
            if(basis is null)return SandboxSponsorPost.NeedsReview;
            var services=await db.Set<OptionalServiceSelection>().AsNoTracking().Where(s=>s.PurchaseId==purchase)
                .Select(s=>new{s.CustomerId,s.ConsentVersion,s.AcceptedUtc,s.UnitPriceRial,s.Quantity}).ToListAsync(ct);
            if(services.Any(s=>s.CustomerId!=snapshot.CustomerId||s.ConsentVersion<=0||s.AcceptedUtc>basis.HeldUtc))
                return SandboxSponsorPost.NeedsReview;
            try
            {
                var currentGross=checked(basis.NetMenuRial+PriceAndRefundPolicy.ApplyDiscount(
                    services.Sum(s=>checked(s.UnitPriceRial*s.Quantity)),basis.Rate));
                if(currentGross!=plan.Gross)return SandboxSponsorPost.NeedsReview;
            }
            catch(OverflowException){return SandboxSponsorPost.NeedsReview;}
        }
        var couponId=await db.Set<CouponReservation>().AsNoTracking().Where(x=>x.Id==snapshot.CouponHoldId&&x.PurchaseId==purchase&&x.CustomerId==snapshot.CustomerId)
            .Select(x=>x.CouponId).SingleOrDefaultAsync(ct);
        if(couponId==Guid.Empty)return SandboxSponsorPost.Missing;
        if(await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.CouponCampaigns WITH(UPDLOCK,HOLDLOCK) WHERE Id={couponId}
            """).SingleOrDefaultAsync(ct)!=couponId)return SandboxSponsorPost.Missing;
        var reservation=await db.Set<CouponReservation>().SingleAsync(x=>x.Id==snapshot.CouponHoldId,ct);
        if(reservation.State==CouponReservationState.Released&&decision==SponsoredCaptureOutcome.Declined)return SandboxSponsorPost.Replayed;
        if(reservation.State!=CouponReservationState.Held||reservation.PlatformFundingRial!=plan.SiteSponsor||
            reservation.BranchFundingRial!=plan.BranchSponsor||reservation.DiscountRial!=plan.Coupon||
            now<reservation.HeldUtc)return SandboxSponsorPost.NeedsReview;
        var campaign=await db.Set<CouponCampaign>().SingleAsync(x=>x.Id==couponId,ct);
        if(campaign.ReservedCount<=0||campaign.HeldBudgetRial<plan.Coupon)return SandboxSponsorPost.NeedsReview;
        if(decision==SponsoredCaptureOutcome.Accepted)
        {
            var receipt=evidence.Receipt!.Value;
            var lockName="kafe2:test-sponsored-receipt:"+receipt.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @result int;
                EXEC @result=sys.sp_getapplock @Resource={lockName},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
                IF @result<0 THROW 51496,'Test receipt lock unavailable',1;
                """,ct);
            var reused=await db.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM v2.SponsoredSettlementSandbox WHERE TestReceiptId={receipt}
                """).SingleAsync(ct)!=0;
            if(reused)return SandboxSponsorPost.NeedsReview;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT v2.SponsoredSettlementSandbox(PurchaseId,TestReceiptId,ProofUtc,RecordedUtc,CustomerRial,SiteSponsorRial,BranchSponsorRial,GrossRial)
                 VALUES({purchase},{receipt},{evidence.ConfirmedUtc!.Value},{now},{plan.CustomerDue},{plan.SiteSponsor},{plan.BranchSponsor},{plan.Gross});
                """,ct);
            campaign.UsedCount++;campaign.SpentRial=checked(campaign.SpentRial+plan.Coupon);
            reservation.State=CouponReservationState.Used;
        }
        else reservation.State=CouponReservationState.Released;
        reservation.CompletedUtc=now;
        campaign.ReservedCount--;campaign.HeldBudgetRial-=plan.Coupon;
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return decision==SponsoredCaptureOutcome.Accepted?SandboxSponsorPost.Posted:SandboxSponsorPost.Released;
    }
    private bool Allowed()=>db.Database.IsSqlServer()&&db.Database.GetDbConnection() is SqlConnection c&&SponsoredTestCatalog.Allows(c);
}

