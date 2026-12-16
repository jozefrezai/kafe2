using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kafe2.Application.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SponsoredSandboxCancellationOutcome { Disabled, Missing, Ineligible, Cancelled, Replayed }
public sealed record SponsoredSandboxCancellationResult(SponsoredSandboxCancellationOutcome Outcome,SponsoredCancellationQuote? Quote=null);

/// <summary>Test-only coupon budget reversal. Does not issue wallet credit or change V1 rows.</summary>
public sealed class SponsoredSandboxCancellationWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    private sealed class Captured
    {
        public Guid CouponHoldId{get;set;} public DateTimeOffset StartsUtc{get;set;} public DateTimeOffset SettlementUtc{get;set;} public string PolicySnapshotJson{get;set;}="";
        public long GrossRial{get;set;} public long WalletRial{get;set;} public long GatewayRial{get;set;}
        public long CustomerRial{get;set;} public long SiteSponsorRial{get;set;} public long BranchSponsorRial{get;set;}
    }
    private sealed class Existing
    {
        public long RefundedNetRial{get;set;} public long RetainedCustomerRial{get;set;}
        public long RestoredSiteRial{get;set;} public long RestoredBranchRial{get;set;} public bool CouponReusable{get;set;}
    }

    public async Task<SponsoredSandboxCancellationResult> CancelAsync(Guid purchase,Guid authenticatedCustomer,CancellationToken ct=default)
    {
        if(!Allowed())return new(SponsoredSandboxCancellationOutcome.Disabled);
        if(purchase==Guid.Empty||authenticatedCustomer==Guid.Empty)return new(SponsoredSandboxCancellationOutcome.Missing);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh synthetic cancellation context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Purchases WITH(UPDLOCK,HOLDLOCK) WHERE Id={purchase} AND PayerId={authenticatedCustomer}
            """).SingleOrDefaultAsync(ct);
        if(locked!=purchase)return new(SponsoredSandboxCancellationOutcome.Missing);
        var before=await db.Database.SqlQuery<Existing>($"""
            SELECT RefundedNetRial,RetainedCustomerRial,RestoredSiteRial,RestoredBranchRial,CouponReusable
            FROM v2.SponsoredCancellationSandbox WHERE PurchaseId={purchase} AND CustomerId={authenticatedCustomer}
            """).SingleOrDefaultAsync(ct);
        if(before is not null)return new(SponsoredSandboxCancellationOutcome.Replayed,new(SponsoredCancellationOutcome.Ready,
            before.RefundedNetRial,before.RestoredSiteRial,before.RestoredBranchRial,before.CouponReusable,before.RetainedCustomerRial));
        var captured=await db.Database.SqlQuery<Captured>($"""
            SELECT f.CouponHoldId,s.CustomerRial,s.GrossRial,s.SiteSponsorRial,s.BranchSponsorRial,f.WalletRial,f.GatewayRial,
                b.StartsUtc,s.RecordedUtc AS SettlementUtc,p.PolicySnapshotJson
            FROM v2.SponsoredSettlementSandbox s JOIN v2.SponsoredCheckoutSnapshots f ON f.PurchaseId=s.PurchaseId
              JOIN dbo.Purchases p ON p.Id=s.PurchaseId JOIN dbo.Bookings b ON b.Id=p.BookingId
            WHERE s.PurchaseId={purchase} AND f.CustomerId={authenticatedCustomer}
            """).SingleOrDefaultAsync(ct);
        if(captured is null)return new(SponsoredSandboxCancellationOutcome.Ineligible);
        ReservationTerminalPolicy? terminal=null;
        try{
            using var json=JsonDocument.Parse(captured.PolicySnapshotJson);
            if(json.RootElement.TryGetProperty("TerminalPolicy",out var frozen))terminal=frozen.Deserialize<ReservationTerminalPolicy>();
        }catch(JsonException){return new(SponsoredSandboxCancellationOutcome.Ineligible);}
        if(terminal is null||!terminal.Valid())return new(SponsoredSandboxCancellationOutcome.Ineligible);
        var plan=new SponsoredFunding(captured.GrossRial,captured.WalletRial,captured.GatewayRial,captured.SiteSponsorRial,captured.BranchSponsorRial);
        if(!SponsoredCheckoutFunding.Matches(plan,plan.Wallet,plan.Gateway,plan.SiteSponsor,plan.BranchSponsor)||
            plan.CustomerDue!=captured.CustomerRial)return new(SponsoredSandboxCancellationOutcome.Ineligible);
        var couponId=await db.Set<CouponReservation>().AsNoTracking()
            .Where(c=>c.Id==captured.CouponHoldId&&c.PurchaseId==purchase&&c.CustomerId==authenticatedCustomer)
            .Select(c=>c.CouponId).SingleOrDefaultAsync(ct);
        if(couponId==Guid.Empty)return new(SponsoredSandboxCancellationOutcome.Missing);
        if(await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.CouponCampaigns WITH(UPDLOCK,HOLDLOCK) WHERE Id={couponId}
            """).SingleOrDefaultAsync(ct)!=couponId)return new(SponsoredSandboxCancellationOutcome.Missing);
        var hold=await db.Set<CouponReservation>().SingleAsync(x=>x.Id==captured.CouponHoldId,ct);
        var campaign=await db.Set<CouponCampaign>().SingleAsync(x=>x.Id==couponId,ct);
        if(hold.State!=CouponReservationState.Used||campaign.UsedCount<=0||campaign.SpentRial<plan.Coupon||
            hold.PlatformFundingRial!=plan.SiteSponsor||hold.BranchFundingRial!=plan.BranchSponsor||hold.DiscountRial!=plan.Coupon)
            return new(SponsoredSandboxCancellationOutcome.Ineligible);
        var now=clock.GetUtcNow();
        if(now<captured.SettlementUtc)return new(SponsoredSandboxCancellationOutcome.Ineligible);
        var quote=SponsoredCancellationPolicy.Quote(plan,captured.StartsUtc,now,campaign.EndsUtc,campaign.Enabled,terminal.Cancellation);
        if(quote.Outcome!=SponsoredCancellationOutcome.Ready)return new(SponsoredSandboxCancellationOutcome.Ineligible);
        campaign.UsedCount--;campaign.SpentRial-=plan.Coupon;
        hold.State=CouponReservationState.Released;hold.CompletedUtc=now;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v2.SponsoredCancellationSandbox(PurchaseId,CustomerId,RefundedNetRial,RetainedCustomerRial,RestoredSiteRial,
                RestoredBranchRial,CouponReusable,PolicyRevision,RecordedUtc)
            VALUES({purchase},{authenticatedCustomer},{quote.CustomerWalletRial},{quote.RetainedCustomerRial},{quote.SiteBudgetRial},
                {quote.BranchBudgetRial},{quote.CouponReusable},{SponsoredCancellationPolicy.Revision},{now})
            """,ct);
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return new(SponsoredSandboxCancellationOutcome.Cancelled,quote);
    }
    private bool Allowed()=>db.Database.IsSqlServer()&&db.Database.GetDbConnection() is SqlConnection c&&SponsoredTestCatalog.Allows(c);
}

