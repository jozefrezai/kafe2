using System.Text.RegularExpressions;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SponsoredTestOrderState { AwaitingProof, HoldExpired, Released, CaptureRecorded, CancellationRecorded, NeedsReview }

/// <summary>Customer-scoped view of synthetic evidence. These values never certify a payment or wallet credit.</summary>
public sealed record SponsoredTestOrder(SponsoredTestOrderState State,long GrossRial,long CustomerDueRial,
    long SponsorRial,long? CalculatedRefundRial,bool? CouponReusableAtCancellation)
{
    public bool IsSynthetic => true;
}

public sealed class SponsoredTestOrderReader(KafeGrowthDbContext db,TimeProvider clock)
{
    private sealed class Row
    {
        public long GrossRial{get;set;} public long WalletRial{get;set;} public long GatewayRial{get;set;}
        public long SiteSponsorRial{get;set;} public long BranchSponsorRial{get;set;}
        public DateTimeOffset ExpiresUtc{get;set;} public int CouponState{get;set;}
        public long? CapturedCustomerRial{get;set;} public long? CapturedSiteRial{get;set;} public long? CapturedBranchRial{get;set;}
        public long? RefundedRial{get;set;} public long? RetainedRial{get;set;}
        public bool? ReusableAtCancellation{get;set;}
    }

    public async Task<SponsoredTestOrder?> FindAsync(Guid id,Guid authenticatedCustomer,CancellationToken ct=default)
    {
        if(id==Guid.Empty||authenticatedCustomer==Guid.Empty||!Allowed())return null;
        var x=await db.Database.SqlQuery<Row>($"""
            SELECT f.GrossRial,f.WalletRial,f.GatewayRial,f.SiteSponsorRial,f.BranchSponsorRial,f.ExpiresUtc,
             CONVERT(int,h.State) AS CouponState,s.CustomerRial AS CapturedCustomerRial,
             s.SiteSponsorRial AS CapturedSiteRial,s.BranchSponsorRial AS CapturedBranchRial,
             c.RefundedNetRial AS RefundedRial,c.RetainedCustomerRial AS RetainedRial,c.CouponReusable AS ReusableAtCancellation
            FROM v2.SponsoredCheckoutSnapshots f JOIN dbo.Purchases p ON p.Id=f.PurchaseId AND p.PayerId=f.CustomerId
              JOIN v2.CouponReservations h ON h.Id=f.CouponHoldId AND h.PurchaseId=p.Id AND h.CustomerId=f.CustomerId
              LEFT JOIN v2.SponsoredSettlementSandbox s ON s.PurchaseId=p.Id
              LEFT JOIN v2.SponsoredCancellationSandbox c ON c.PurchaseId=p.Id AND c.CustomerId=f.CustomerId
            WHERE f.PurchaseId={id} AND f.CustomerId={authenticatedCustomer}
            """).SingleOrDefaultAsync(ct);
        if(x is null)return null;
        var plan=new SponsoredFunding(x.GrossRial,x.WalletRial,x.GatewayRial,x.SiteSponsorRial,x.BranchSponsorRial);
        if(!SponsoredCheckoutFunding.Matches(plan,plan.Wallet,plan.Gateway,plan.SiteSponsor,plan.BranchSponsor))return null;
        var now=clock.GetUtcNow();
        var coupon=(CouponReservationState)x.CouponState;
        var captured=x.CapturedCustomerRial==plan.CustomerDue&&x.CapturedSiteRial==plan.SiteSponsor&&x.CapturedBranchRial==plan.BranchSponsor;
        var cancelled=captured&&x.RefundedRial is {} refund&&x.RetainedRial is {} retained&&refund>=0&&retained>=0&&
            retained<=plan.CustomerDue&&refund==plan.CustomerDue-retained&&x.ReusableAtCancellation is not null;
        var state=cancelled ? SponsoredTestOrderState.CancellationRecorded :
            x.RefundedRial is not null ? SponsoredTestOrderState.NeedsReview :
            captured&&coupon==CouponReservationState.Used ? SponsoredTestOrderState.CaptureRecorded :
            x.CapturedCustomerRial is not null ? SponsoredTestOrderState.NeedsReview :
            coupon==CouponReservationState.Released ? SponsoredTestOrderState.Released :
            coupon==CouponReservationState.Held ? (now< x.ExpiresUtc ? SponsoredTestOrderState.AwaitingProof : SponsoredTestOrderState.HoldExpired) :
            SponsoredTestOrderState.NeedsReview;
        return new(state,plan.Gross,plan.CustomerDue,plan.Coupon,cancelled?x.RefundedRial:null,cancelled?x.ReusableAtCancellation:null);
    }

    private bool Allowed()=>db.Database.IsSqlServer()&&db.Database.GetDbConnection() is SqlConnection c&&SponsoredTestCatalog.Allows(c);
}