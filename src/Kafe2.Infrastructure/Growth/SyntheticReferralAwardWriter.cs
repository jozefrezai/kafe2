using System.Data;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticReferralOutcome { Disabled, Missing, Unverified, Ineligible, EarlierPurchase, Budget, Replayed, Granted }
public sealed record SyntheticReferralResult(SyntheticReferralOutcome Outcome,long ReferrerRial=0,long RecipientRial=0);

/// <summary>Local-only referral proof. Authenticity derives from the persisted closing event and invoice, not client amounts.</summary>
public sealed class SyntheticReferralAwardWriter(KafeGrowthDbContext db)
{
    private sealed class Sale
    {
        public Guid PurchaseId { get; set; }
        public Guid BuyerId { get; set; }
        public Guid DocumentId { get; set; }
        public DateTimeOffset EventUtc { get; set; }
        public long NetRial { get; set; }
        public long PlatformRial { get; set; }
    }

    public async Task<SyntheticReferralResult> ApplyAsync(Guid outboxId,Guid attributionProgram,
        Guid referrerProgram,Guid recipientProgram,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticReferralOutcome.Disabled);
        if(new[]{outboxId,attributionProgram,referrerProgram,recipientProgram}.Any(g=>g==Guid.Empty)||
            referrerProgram==recipientProgram)return new(SyntheticReferralOutcome.Missing);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        var sale=await Read(outboxId,ct);
        if(sale is null)return new(SyntheticReferralOutcome.Unverified);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Purchases WITH (UPDLOCK,HOLDLOCK) WHERE Id={sale.PurchaseId}
            """).SingleOrDefaultAsync(ct);
        if(locked!=sale.PurchaseId)return new(SyntheticReferralOutcome.Missing);
        sale=await Read(outboxId,ct);
        if(sale is null)return new(SyntheticReferralOutcome.Unverified);
        var attributeId=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.ReferralAttributions WITH (UPDLOCK,HOLDLOCK)
            WHERE ProgramId={attributionProgram} AND RecipientId={sale.BuyerId}
            """).SingleOrDefaultAsync(ct);
        if(attributeId==Guid.Empty)return new(SyntheticReferralOutcome.Ineligible);
        var a=await db.Set<ReferralAttribution>().SingleAsync(x=>x.Id==attributeId,ct);
        if(a.ReferrerId==a.RecipientId||a.AttributedUtc>sale.EventUtc)return new(SyntheticReferralOutcome.Ineligible);
        var code=await db.Set<ReferralCode>().AsNoTracking().SingleAsync(x=>x.Id==a.CodeId,ct);
        if(a.AttributedUtc<code.CreatedUtc||code.ExpiresUtc is { } expire&&a.AttributedUtc>=expire||
            code.RevokedUtc is { } revoke&&a.AttributedUtc>=revoke)return new(SyntheticReferralOutcome.Ineligible);
        var senderKey=GrowthAwardPolicy.SaleEvent(sale.DocumentId,GrowthAwardKind.ReferralSender);
        var recipientKey=GrowthAwardPolicy.SaleEvent(sale.DocumentId,GrowthAwardKind.ReferralRecipient);
        if(a.FirstQualifyingPurchaseId is { } prior)
        {
            if(prior!=sale.PurchaseId)return new(SyntheticReferralOutcome.EarlierPurchase);
            var paid=await db.Set<GiftCredit>().AsNoTracking().Where(g=>g.PurchaseId==sale.PurchaseId&&
                ((g.ProgramId==referrerProgram&&g.BeneficiaryId==a.ReferrerId&&g.EventKey==senderKey)||
                 (g.ProgramId==recipientProgram&&g.BeneficiaryId==a.RecipientId&&g.EventKey==recipientKey))).ToListAsync(ct);
            return new(SyntheticReferralOutcome.Replayed,paid.Where(g=>g.EventKey==senderKey).Sum(g=>g.IssuedRial),
                paid.Where(g=>g.EventKey==recipientKey).Sum(g=>g.IssuedRial));
        }
        var feature=await db.FeatureActivations.AsNoTracking().SingleAsync(f=>f.Feature==GrowthFeature.Referrals,ct);
        var keys=new[]{attributionProgram,referrerProgram,recipientProgram}.Distinct().ToArray();
        if(!feature.Enabled||feature.ChangedUtc is null||
            await db.Set<RewardProgram>().CountAsync(p=>keys.Contains(p.Id)&&p.Kind==RewardProgramKind.Referral&&p.Enabled&&p.BranchId==null,ct)!=keys.Length)
            return new(SyntheticReferralOutcome.Disabled);
        if(sale.EventUtc<feature.ChangedUtc.Value)return new(SyntheticReferralOutcome.Ineligible);

        var terms=await db.Set<RewardPolicyVersion>().AsNoTracking().Where(p=>
            (p.ProgramId==referrerProgram||p.ProgramId==recipientProgram)&&p.FundingSource==RewardFundingSource.Platform&&
            p.EffectiveFromUtc<=sale.EventUtc&&(p.EffectiveUntilUtc==null||p.EffectiveUntilUtc>sale.EventUtc)).ToListAsync(ct);
        var s=terms.Where(x=>x.ProgramId==referrerProgram).Take(2).ToArray();
        var r=terms.Where(x=>x.ProgramId==recipientProgram).Take(2).ToArray();
        if(s.Length!=1||r.Length!=1)return new(SyntheticReferralOutcome.Ineligible);
        var threshold=Math.Max(1,Math.Min(s[0].MinimumOrderRial,r[0].MinimumOrderRial));
        var earliest=new[]{a.AttributedUtc,feature.ChangedUtc.Value,s[0].EffectiveFromUtc<r[0].EffectiveFromUtc?s[0].EffectiveFromUtc:r[0].EffectiveFromUtc}.Max();
        var hasEarlier=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS (
               SELECT p.Id FROM dbo.Purchases p JOIN dbo.PurchaseInvoices i ON i.PurchaseId=p.Id AND i.State=2 AND i.FinalizedAtUtc IS NOT NULL
               JOIN dbo.LedgerDocuments d ON d.PurchaseId=p.Id AND d.EventKey=CONCAT('invoice:close:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
               JOIN dbo.OutboxEvents e ON e.EventKey=CONCAT('order-finance-closed:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
                  AND e.ContractName='order-finance-closed' AND e.ContractVersion=1
               JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id AND l.Side=2 JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind IN(5,6)
               WHERE p.PayerId={a.RecipientId} AND p.Id<>{sale.PurchaseId} AND e.OccurredUtc>={earliest}
                 AND (e.OccurredUtc<{sale.EventUtc} OR (e.OccurredUtc={sale.EventUtc} AND e.Id<{outboxId}))
                 AND NOT EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
               GROUP BY p.Id HAVING SUM(CONVERT(decimal(38,0),l.AmountRial))>={threshold}
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);
        if(hasEarlier!=0)return new(SyntheticReferralOutcome.EarlierPurchase);
        if(await db.Set<MarketerRewardEvent>().AnyAsync(x=>x.PurchaseId==sale.PurchaseId,ct)) return new(SyntheticReferralOutcome.Ineligible);
        var already=await SyntheticSponsorReservations.PlatformAsync(db,sale.PurchaseId,ct);
        var budget=(long)Math.Max(0,sale.PlatformRial-already);
        GrowthAwardResult Quote(RewardPolicyVersion rule,GrowthAwardKind kind)=>
            GrowthAwardPolicy.ForSale(kind,new GrowthAwardTerms(true,feature.ChangedUtc,rule.EffectiveFromUtc,rule.EffectiveUntilUtc,
                rule.FixedAwardRial,rule.AwardBasisPoints,rule.MinimumOrderRial,rule.MaximumAwardRial),
                new GrowthSaleBasis(sale.PurchaseId,sale.BuyerId,sale.NetRial,budget,sale.EventUtc,true,sale.PurchaseId));
        var sq=Quote(s[0],GrowthAwardKind.ReferralSender);
        var rq=Quote(r[0],GrowthAwardKind.ReferralRecipient);
        if(sq.Outcome==GrowthAwardOutcome.InsufficientFunding||rq.Outcome==GrowthAwardOutcome.InsufficientFunding||
            (decimal)sq.Rial+rq.Rial>budget)return new(SyntheticReferralOutcome.Budget);
        if(sq.Rial==0&&rq.Rial==0)return new(SyntheticReferralOutcome.Ineligible);
        if(sq.Rial>0)db.Add(Credit(s[0],a.ReferrerId,senderKey,sq.Rial));
        if(rq.Rial>0)db.Add(Credit(r[0],a.RecipientId,recipientKey,rq.Rial));
        a.FirstQualifyingPurchaseId=sale.PurchaseId;a.QualifiedUtc=sale.EventUtc;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SyntheticReferralOutcome.Granted,sq.Rial,rq.Rial);

        GiftCredit Credit(RewardPolicyVersion p,Guid recipient,string key,long amount)=>new()
        {
            Id=Guid.NewGuid(),ProgramId=p.ProgramId,PolicyId=p.Id,BeneficiaryId=recipient,PurchaseId=sale.PurchaseId,
            EventKey=key,FundingSource=RewardFundingSource.Platform,IssuedRial=amount,AvailableRial=amount,IssuedUtc=sale.EventUtc,
            ExpiresUtc=p.GiftLifetimeDays is { } days?sale.EventUtc.AddDays(days):null
        };
    }

    private Task<Sale?> Read(Guid id,CancellationToken ct)=>db.Database.SqlQuery<Sale>($"""
        SELECT p.Id AS PurchaseId,p.PayerId AS BuyerId,d.Id AS DocumentId,e.OccurredUtc AS EventUtc,
               CONVERT(bigint,COALESCE(SUM(CASE WHEN l.Side=2 AND a.Kind IN(5,6) THEN CONVERT(decimal(38,0),l.AmountRial) END),0)) AS NetRial,
               CONVERT(bigint,COALESCE(SUM(CASE WHEN l.Side=2 AND a.Kind=6 THEN CONVERT(decimal(38,0),l.AmountRial) END),0)) AS PlatformRial
        FROM dbo.OutboxEvents e JOIN dbo.Purchases p ON p.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.PurchaseId'))
        JOIN dbo.PurchaseInvoices i ON i.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.InvoiceId'))
             AND i.PurchaseId=p.Id AND i.State=2 AND i.FinalizedAtUtc IS NOT NULL
        JOIN dbo.LedgerDocuments d ON d.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.DocumentId'))
             AND d.PurchaseId=p.Id AND d.EventKey=CONCAT('invoice:close:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
        JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId
        WHERE e.Id={id} AND e.ContractName='order-finance-closed' AND e.ContractVersion=1
              AND NOT EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
        GROUP BY p.Id,p.PayerId,d.Id,e.OccurredUtc
        """).SingleOrDefaultAsync(ct);

    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

