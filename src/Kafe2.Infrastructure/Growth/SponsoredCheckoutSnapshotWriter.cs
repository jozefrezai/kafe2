using System.Data;
using System.Text.RegularExpressions;
using Kafe2.Application.Finance;
using Kafe2.Application.Growth;
using Kafe2.Domain.Trading;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SponsoredFreezeOutcome { Disabled, Missing, Ineligible, Ready, Replayed, Conflict }
public sealed record SponsoredFreezeResult(SponsoredFreezeOutcome Outcome,SponsoredFunding? Funding=null);

/// <summary>Writes only a frozen sponsor funding snapshot in the disposable test schema. Never starts a gateway.</summary>
public sealed class SponsoredCheckoutSnapshotWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    private sealed class Source
    {
        public Guid CustomerId{get;set;}
        public Guid PaymentId{get;set;}
        public long MenuRial{get;set;}
        public long WalletRial{get;set;}
        public int Rate{get;set;}
        public DateTimeOffset BookingExpiry{get;set;}
    }
    private sealed class Frozen
    {
        public Guid CustomerId{get;set;}
        public Guid CouponHoldId{get;set;}
        public long GrossRial{get;set;}
        public long WalletRial{get;set;}
        public long GatewayRial{get;set;}
        public long SiteSponsorRial{get;set;}
        public long BranchSponsorRial{get;set;}
    }
    public async Task<SponsoredFreezeResult> FreezeAsync(Guid purchase,Guid holdId,Guid authenticatedCustomer,CancellationToken ct=default)
    {
        if(!Allowed())return new(SponsoredFreezeOutcome.Disabled);
        if(purchase==Guid.Empty||holdId==Guid.Empty||authenticatedCustomer==Guid.Empty)return new(SponsoredFreezeOutcome.Missing);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh checkout snapshot context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var result=await FreezeInTransactionAsync(purchase,holdId,authenticatedCustomer,ct);
        if(result.Outcome==SponsoredFreezeOutcome.Ready)await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<SponsoredFreezeResult> FreezeInTransactionAsync(Guid purchase,Guid holdId,Guid authenticatedCustomer,CancellationToken ct)
    {
        if(!Allowed()||db.Database.CurrentTransaction is null||db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Freeze only inside an isolated transaction with a fresh tracker.");
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Purchases WITH(UPDLOCK,HOLDLOCK) WHERE Id={purchase} AND PayerId={authenticatedCustomer}
            """).SingleOrDefaultAsync(ct);
        if(locked!=purchase)return new(SponsoredFreezeOutcome.Missing);
        // This V2 proof supports one funded coupon only. Do not silently charge a stale amount
        // if a second eligible coupon was reserved before the freeze (or between replays).
        var anotherCoupon=await db.Set<CouponReservation>().AsNoTracking()
            .AnyAsync(x=>x.PurchaseId==purchase&&x.Id!=holdId&&x.State!=CouponReservationState.Released,ct);
        if(anotherCoupon)return new(SponsoredFreezeOutcome.Conflict);
        var old=await db.Database.SqlQuery<Frozen>($"""
            SELECT CustomerId,CouponHoldId,GrossRial,WalletRial,GatewayRial,SiteSponsorRial,BranchSponsorRial
            FROM v2.SponsoredCheckoutSnapshots WHERE PurchaseId={purchase}
            """).SingleOrDefaultAsync(ct);
        if(old is not null)return old.CustomerId==authenticatedCustomer&&old.CouponHoldId==holdId ?
            new(SponsoredFreezeOutcome.Replayed,new(old.GrossRial,old.WalletRial,old.GatewayRial,old.SiteSponsorRial,old.BranchSponsorRial)):
            new(SponsoredFreezeOutcome.Conflict);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.Coupons&&f.Enabled,ct))
            return new(SponsoredFreezeOutcome.Disabled);
        var candidates=await db.Database.SqlQuery<Source>($"""
            SELECT p.PayerId AS CustomerId,f.Id AS PaymentId,p.PayableRial AS MenuRial,f.WalletRial,
                   p.DiscountBasisPoints AS Rate,b.HoldExpiresUtc AS BookingExpiry
            FROM dbo.Purchases p JOIN dbo.Bookings b ON b.Id=p.BookingId
              JOIN dbo.PurchasePayments f ON f.PurchaseId=p.Id AND f.IsOnsiteIncrease=0
            WHERE p.Id={purchase} AND p.PayerId={authenticatedCustomer} AND b.CustomerId={authenticatedCustomer}
              AND f.RequestedById={authenticatedCustomer} AND f.State={(int)PaymentState.Created}
              AND b.State={(int)BookingState.Held} AND b.HoldExpiresUtc IS NOT NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.GatewayAttempts g WHERE g.PaymentId=f.Id)
            """).Take(2).ToListAsync(ct);
        if(candidates.Count!=1)return new(SponsoredFreezeOutcome.Ineligible);
        var src=candidates[0];
        var now=clock.GetUtcNow();
        var hold=await db.Set<CouponReservation>().AsNoTracking().SingleOrDefaultAsync(x=>x.Id==holdId&&x.PurchaseId==purchase&&
            x.CustomerId==authenticatedCustomer&&x.State==CouponReservationState.Held,ct);
        if(hold is null||hold.HeldUtc>now||hold.ExpiresUtc<=now||src.BookingExpiry<=now)return new(SponsoredFreezeOutcome.Ineligible);
        var service=await db.Set<OptionalServiceSelection>().AsNoTracking().Where(x=>x.PurchaseId==purchase)
            .Select(x=>new{x.CustomerId,x.ConsentVersion,x.AcceptedUtc,x.UnitPriceRial,x.Quantity}).ToListAsync(ct);
        if(service.Any(x=>x.CustomerId!=authenticatedCustomer||x.ConsentVersion<=0||x.AcceptedUtc>hold.HeldUtc))
            return new(SponsoredFreezeOutcome.Conflict);
        SponsoredPlanResult proposal;
        try{
            var gross=checked(src.MenuRial+PriceAndRefundPolicy.ApplyDiscount(service.Sum(x=>checked(x.UnitPriceRial*x.Quantity)),src.Rate));
            proposal=SponsoredCheckoutFunding.Freeze(new(CampaignOutcome.Accepted,gross,hold.DiscountRial,checked(gross-hold.DiscountRial),
                hold.PlatformFundingRial,hold.BranchFundingRial),src.WalletRial);
        }catch(OverflowException){return new(SponsoredFreezeOutcome.Ineligible);}
        if(proposal.Outcome!=SponsoredPlanOutcome.Ready||proposal.Plan is not { } f)return new(SponsoredFreezeOutcome.Ineligible);
        var expiry=hold.ExpiresUtc<src.BookingExpiry?hold.ExpiresUtc:src.BookingExpiry;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v2.SponsoredCheckoutSnapshots(PurchaseId,CustomerId,PaymentId,CouponHoldId,GrossRial,WalletRial,GatewayRial,SiteSponsorRial,
              BranchSponsorRial,FrozenUtc,ExpiresUtc) VALUES({purchase},{authenticatedCustomer},{src.PaymentId},{holdId},
              {f.Gross},{f.Wallet},{f.Gateway},{f.SiteSponsor},{f.BranchSponsor},{now},{expiry})
            """,ct);
        return new(SponsoredFreezeOutcome.Ready,f);
    }
    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

