using System.Data;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

/// <summary>Local-only coupon capture proof. An existing paid journal must match all frozen quote components.</summary>
public sealed class SyntheticCouponCaptureWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    private sealed class TrustedPayment
    {
        public long PayableRial { get; set; }
        public int DiscountBasisPoints { get; set; }
        public long FundedRial { get; set; }
        public DateTimeOffset ConfirmedUtc { get; set; }
    }

    public async Task<SyntheticCouponResult> CaptureAsync(Guid holdId,Guid internalVerifiedAttemptId,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticCouponOutcome.Disabled);
        if(holdId==Guid.Empty||internalVerifiedAttemptId==Guid.Empty)return new(SyntheticCouponOutcome.Missing);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        var ids=await db.Set<CouponReservation>().AsNoTracking().Where(r=>r.Id==holdId).Select(r=>new{r.CouponId,r.PurchaseId}).SingleOrDefaultAsync(ct);
        if(ids?.PurchaseId is not { } purchase)return new(SyntheticCouponOutcome.Missing);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var p=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Purchases WITH (UPDLOCK,HOLDLOCK) WHERE Id={purchase}
            """).SingleOrDefaultAsync(ct);
        var c=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.CouponCampaigns WITH (UPDLOCK,HOLDLOCK) WHERE Id={ids.CouponId}
            """).SingleOrDefaultAsync(ct);
        if(p!=purchase||c!=ids.CouponId)return new(SyntheticCouponOutcome.Missing);
        var hold=await db.Set<CouponReservation>().SingleAsync(r=>r.Id==holdId,ct);
        if(hold.State==CouponReservationState.Used)return new(SyntheticCouponOutcome.Replayed,hold.Id);
        if(hold.State!=CouponReservationState.Held)return new(SyntheticCouponOutcome.Ineligible,hold.Id);
        var paid=await db.Database.SqlQuery<TrustedPayment>($"""
            SELECT p.PayableRial,p.DiscountBasisPoints,f.TotalRial AS FundedRial,g.FundsReceivedUtc AS ConfirmedUtc
            FROM dbo.Purchases p JOIN dbo.PurchasePayments f ON f.PurchaseId=p.Id AND f.IsOnsiteIncrease=0
            JOIN dbo.GatewayAttempts g ON g.PaymentId=f.Id
            JOIN dbo.LedgerDocuments d ON d.PurchaseId=p.Id AND d.EventKey=CONCAT('checkout:initial:',LOWER(REPLACE(CONVERT(varchar(36),f.Id),'-','')))
            WHERE p.Id={purchase} AND p.PayerId={hold.CustomerId} AND f.RequestedById={hold.CustomerId} AND
                g.Id={internalVerifiedAttemptId} AND g.State={(int)PaymentState.Received} AND f.State={(int)PaymentState.Received}
                AND g.FundsReceivedUtc IS NOT NULL AND g.ProviderReference IS NOT NULL
                AND EXISTS(SELECT 1 FROM dbo.LedgerEntries l JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId
                    WHERE l.DocumentId=d.Id AND l.Side=2 AND a.Kind=8 AND l.AmountRial=f.TotalRial)
                AND (SELECT SUM(CONVERT(decimal(38,0),l.AmountRial)) FROM dbo.LedgerEntries l WHERE l.DocumentId=d.Id AND l.Side=1)=f.TotalRial
            """).SingleOrDefaultAsync(ct);
        if(paid is null)return new(SyntheticCouponOutcome.AwaitPaymentStatus,hold.Id);
        var now=clock.GetUtcNow();
        if(paid.ConfirmedUtc<hold.HeldUtc||paid.ConfirmedUtc>=hold.ExpiresUtc||paid.ConfirmedUtc>now)
            return new(SyntheticCouponOutcome.Ineligible,hold.Id);
        var services=await db.Set<OptionalServiceSelection>().AsNoTracking().Where(s=>s.PurchaseId==purchase&&
            s.CustomerId==hold.CustomerId&&s.AcceptedUtc<=hold.HeldUtc).ToListAsync(ct);
        long gross;
        try
        {
            gross=checked(paid.PayableRial+PriceAndRefundPolicy.ApplyDiscount(services.Sum(x=>checked(x.UnitPriceRial*x.Quantity)),paid.DiscountBasisPoints));
            if(gross<=hold.DiscountRial||paid.FundedRial!=checked(gross-hold.DiscountRial)||
                checked(hold.PlatformFundingRial+hold.BranchFundingRial)!=hold.DiscountRial)return new(SyntheticCouponOutcome.Ineligible,hold.Id);
        }
        catch(OverflowException){return new(SyntheticCouponOutcome.Ineligible,hold.Id);}
        var campaign=await db.Set<CouponCampaign>().SingleAsync(x=>x.Id==hold.CouponId,ct);
        if(campaign.ReservedCount<=0||campaign.HeldBudgetRial<hold.DiscountRial)return new(SyntheticCouponOutcome.Ineligible,hold.Id);
        campaign.ReservedCount--;campaign.UsedCount++;
        campaign.HeldBudgetRial-=hold.DiscountRial;campaign.SpentRial=checked(campaign.SpentRial+hold.DiscountRial);
        hold.State=CouponReservationState.Used;hold.CompletedUtc=now;
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return new(SyntheticCouponOutcome.Captured,hold.Id);
    }

    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

