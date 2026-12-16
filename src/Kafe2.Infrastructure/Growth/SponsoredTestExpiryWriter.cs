using System.Data;
using System.Text.RegularExpressions;
using Kafe2.Domain.Trading;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SponsoredTestExpiryOutcome { Disabled, Missing, Waiting, AlreadyFinalized, Replayed, Released }

/// <summary>Releases only expired synthetic coupon capacity after the booking and payment are definitively expired.</summary>
public sealed class SponsoredTestExpiryWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    private sealed class Basis
    {
        public Guid HoldId{get;set;} public DateTimeOffset ExpiresUtc{get;set;} public int Booking{get;set;}
        public int Payment{get;set;} public int HasGatewayAttempt{get;set;} public int HasSettlement{get;set;}
    }

    public async Task<SponsoredTestExpiryOutcome> RunAsync(Guid purchase,CancellationToken ct=default)
    {
        if(!Allowed())return SponsoredTestExpiryOutcome.Disabled;
        if(purchase==Guid.Empty)return SponsoredTestExpiryOutcome.Missing;
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh isolated expiry context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Purchases WITH(UPDLOCK,HOLDLOCK) WHERE Id={purchase}
            """).SingleOrDefaultAsync(ct);
        if(locked!=purchase)return SponsoredTestExpiryOutcome.Missing;
        var basis=await db.Database.SqlQuery<Basis>($"""
            SELECT f.CouponHoldId AS HoldId,f.ExpiresUtc,CONVERT(int,b.State) AS Booking,
             CONVERT(int,q.State) AS Payment,
             CASE WHEN EXISTS(SELECT 1 FROM dbo.GatewayAttempts a WHERE a.PaymentId=q.Id) THEN 1 ELSE 0 END AS HasGatewayAttempt,
             CASE WHEN EXISTS(SELECT 1 FROM v2.SponsoredSettlementSandbox s WHERE s.PurchaseId=p.Id) THEN 1 ELSE 0 END AS HasSettlement
            FROM v2.SponsoredCheckoutSnapshots f JOIN dbo.Purchases p ON p.Id=f.PurchaseId
              JOIN dbo.Bookings b ON b.Id=p.BookingId
              JOIN dbo.PurchasePayments q ON q.Id=f.PaymentId AND q.PurchaseId=p.Id
            WHERE f.PurchaseId={purchase}
            """).SingleOrDefaultAsync(ct);
        if(basis is null)return SponsoredTestExpiryOutcome.Missing;
        if(basis.HasSettlement!=0)return SponsoredTestExpiryOutcome.AlreadyFinalized;
        var now=clock.GetUtcNow();
        if(now<basis.ExpiresUtc||basis.Booking!=(int)BookingState.Expired||
            basis.Payment!=(int)PaymentState.Declined||basis.HasGatewayAttempt!=0)return SponsoredTestExpiryOutcome.Waiting;
        var campaignId=await db.Set<CouponReservation>().AsNoTracking()
            .Where(x=>x.Id==basis.HoldId&&x.PurchaseId==purchase).Select(x=>x.CouponId).SingleOrDefaultAsync(ct);
        if(campaignId==Guid.Empty||await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.CouponCampaigns WITH(UPDLOCK,HOLDLOCK) WHERE Id={campaignId}
            """).SingleOrDefaultAsync(ct)!=campaignId)return SponsoredTestExpiryOutcome.Missing;
        var hold=await db.Set<CouponReservation>().SingleAsync(x=>x.Id==basis.HoldId,ct);
        if(hold.State==CouponReservationState.Released)return SponsoredTestExpiryOutcome.Replayed;
        if(hold.State!=CouponReservationState.Held||now<hold.ExpiresUtc)return SponsoredTestExpiryOutcome.Waiting;
        var campaign=await db.Set<CouponCampaign>().SingleAsync(x=>x.Id==campaignId,ct);
        if(campaign.ReservedCount<=0||campaign.HeldBudgetRial<hold.DiscountRial)return SponsoredTestExpiryOutcome.Waiting;
        campaign.ReservedCount--;campaign.HeldBudgetRial-=hold.DiscountRial;
        hold.State=CouponReservationState.Released;hold.CompletedUtc=now;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return SponsoredTestExpiryOutcome.Released;
    }

    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c||
            Environment.GetEnvironmentVariable("KAFE2_TEST_SPONSORED")!="isolated")return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&Regex.IsMatch(x.InitialCatalog,@"\AKafe2_Test_Phase01_[a-f0-9]{12}\z");
    }
}