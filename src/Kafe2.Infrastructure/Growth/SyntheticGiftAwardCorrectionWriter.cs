using System.Data;
using System.Numerics;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticGiftCorrectionOutcome { Disabled, Missing, Unverified, Replayed, NotRequired, NeedsReview, Corrected }
public sealed record SyntheticGiftCorrectionResult(SyntheticGiftCorrectionOutcome Outcome, long ReversedRial=0,long UncoveredRial=0);

/// <summary>Local-only reversal of issued promotional credit. A verified V1 compensation is a source fact, never modified here.</summary>
public sealed class SyntheticGiftAwardCorrectionWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    private sealed class RefundBasis { public long OriginalRial {get;set;} public long RefundThroughRial {get;set;} }

    public async Task<SyntheticGiftCorrectionResult> ReconcileAsync(Guid giftId,Guid verifiedRefundDocument,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticGiftCorrectionOutcome.Disabled);
        if(giftId==Guid.Empty||verifiedRefundDocument==Guid.Empty)return new(SyntheticGiftCorrectionOutcome.Missing);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        var owner=await db.Set<GiftCredit>().AsNoTracking().Where(g=>g.Id==giftId).Select(g=>g.PurchaseId).SingleOrDefaultAsync(ct);
        if(owner is not { } purchase)return new(SyntheticGiftCorrectionOutcome.Missing);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Purchases WITH (UPDLOCK,HOLDLOCK) WHERE Id={purchase}
            """).SingleOrDefaultAsync(ct);
        var creditLock=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.GiftCredits WITH (UPDLOCK,HOLDLOCK) WHERE Id={giftId}
            """).SingleOrDefaultAsync(ct);
        if(locked!=purchase||creditLock!=giftId)return new(SyntheticGiftCorrectionOutcome.Missing);
        var credit=await db.Set<GiftCredit>().SingleAsync(g=>g.Id==giftId,ct);
        var key=$"growth:v1:gift-award-correction:{verifiedRefundDocument:N}";
        var former=await db.Set<GiftCreditMovement>().AsNoTracking().SingleOrDefaultAsync(m=>m.CreditId==giftId&&m.EventKey==key,ct);
        if(former is not null)return new(SyntheticGiftCorrectionOutcome.Replayed,former.AmountRial);
        var basis=await db.Database.SqlQuery<RefundBasis>($"""
            SELECT original.OriginalRial, cumulative.RefundThroughRial
            FROM dbo.LedgerDocuments currentRefund JOIN dbo.LedgerDocuments closeDoc ON closeDoc.Id=currentRefund.AdjustsDocumentId
            CROSS APPLY (
              SELECT CONVERT(bigint,COALESCE(SUM(CONVERT(decimal(38,0),l.AmountRial)),0)) AS OriginalRial
              FROM dbo.LedgerEntries l JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId
              WHERE l.DocumentId=closeDoc.Id AND l.Side=1 AND a.Kind=8
            ) original
            CROSS APPLY (
              SELECT CONVERT(bigint,COALESCE(SUM(CONVERT(decimal(38,0),r.AmountRial)),0)) AS RefundThroughRial
              FROM dbo.PaymentRefunds r JOIN dbo.LedgerDocuments d ON d.Id=r.DocumentId
              JOIN dbo.PurchasePayments f ON f.Id=r.PaymentId AND f.PurchaseId={purchase}
              WHERE d.AdjustsDocumentId=closeDoc.Id AND d.PurchaseId={purchase}
                  AND (d.CreatedUtc<currentRefund.CreatedUtc OR (d.CreatedUtc=currentRefund.CreatedUtc AND d.Id<=currentRefund.Id))
            ) cumulative
            WHERE currentRefund.Id={verifiedRefundDocument} AND currentRefund.PurchaseId={purchase} AND closeDoc.PurchaseId={purchase}
                AND closeDoc.EventKey LIKE 'invoice:close:%'
                AND EXISTS (SELECT 1 FROM dbo.PaymentRefunds r JOIN dbo.PurchasePayments f ON f.Id=r.PaymentId
                   WHERE r.DocumentId=currentRefund.Id AND f.PurchaseId={purchase} AND r.AmountRial>0)
            """).SingleOrDefaultAsync(ct);
        if(basis is null||basis.OriginalRial<=0||basis.RefundThroughRial<=0)
            return new(SyntheticGiftCorrectionOutcome.Unverified);
        var target=(long)(((BigInteger)credit.IssuedRial*Math.Min(basis.OriginalRial,basis.RefundThroughRial)+basis.OriginalRial/2)/basis.OriginalRial);
        var past=await db.Set<GiftCreditMovement>().AsNoTracking().Where(m=>m.CreditId==giftId&&m.Kind==GiftMovementKind.Revoke)
            .Select(m=>(decimal)m.AmountRial).SumAsync(ct);
        var remaining=(long)Math.Max(0,target-past);
        if(remaining==0)return new(SyntheticGiftCorrectionOutcome.NotRequired);
        var deduction=Math.Min(credit.AvailableRial,remaining);
        if(deduction==0)return new(SyntheticGiftCorrectionOutcome.NeedsReview,0,remaining);
        db.Add(new GiftCreditMovement {Id=Guid.NewGuid(),CreditId=giftId,PurchaseId=purchase,EventKey=key,Kind=GiftMovementKind.Revoke,
            AmountRial=deduction,RecordedUtc=clock.GetUtcNow()});
        credit.AvailableRial-=deduction;
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return new(deduction==remaining?SyntheticGiftCorrectionOutcome.Corrected:SyntheticGiftCorrectionOutcome.NeedsReview,deduction,remaining-deduction);
    }
    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

