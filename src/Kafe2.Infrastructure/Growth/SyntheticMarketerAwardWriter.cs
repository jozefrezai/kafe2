using System.Data;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

internal static class SyntheticSponsorReservations
{
    internal static async Task<decimal> PlatformAsync(KafeGrowthDbContext db,Guid purchaseId,CancellationToken ct)
    {
        var gifts=await db.Set<GiftCredit>().AsNoTracking().Where(g=>g.PurchaseId==purchaseId&&g.FundingSource==RewardFundingSource.Platform)
            .Select(g=>(decimal)g.IssuedRial).SumAsync(ct);
        var fees=await db.Set<MarketerRewardEvent>().AsNoTracking().Where(g=>g.PurchaseId==purchaseId)
            .Select(g=>(decimal)g.GrantedRial).SumAsync(ct);
        return gifts+fees;
    }
}

public enum SyntheticMarketerOutcome { Disabled, Missing, Unverified, Ineligible, AttributionOverlap, Budget, Replayed, Granted }
public sealed record SyntheticMarketerResult(SyntheticMarketerOutcome Outcome,long FirstSaleRial=0,long ContinuingRial=0);

/// <summary>Local-only reward proof. Both reward types are separately identifiable and funded only by the order's site share.</summary>
public sealed class SyntheticMarketerAwardWriter(KafeGrowthDbContext db)
{
    private sealed class ClosedSale
    {
        public Guid PurchaseId { get; set; }
        public Guid BranchId { get; set; }
        public Guid BuyerId { get; set; }
        public Guid DocumentId { get; set; }
        public DateTimeOffset EventUtc { get; set; }
        public long SiteShareRial { get; set; }
        public long NetRial { get; set; }
    }

    public async Task<SyntheticMarketerResult> ApplyAsync(Guid outboxId, Guid periodId,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticMarketerOutcome.Disabled);
        if(outboxId==Guid.Empty||periodId==Guid.Empty)return new(SyntheticMarketerOutcome.Missing);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        var sale=await Read(outboxId,ct);
        if(sale is null)return new(SyntheticMarketerOutcome.Unverified);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var isLocked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Purchases WITH (UPDLOCK,HOLDLOCK) WHERE Id={sale.PurchaseId}
            """).SingleOrDefaultAsync(ct);
        if(isLocked!=sale.PurchaseId)return new(SyntheticMarketerOutcome.Missing);
        sale=await Read(outboxId,ct);
        if(sale is null)return new(SyntheticMarketerOutcome.Unverified);
        var period=await db.Set<MarketerRewardPeriod>().AsNoTracking().SingleOrDefaultAsync(p=>p.Id==periodId,ct);
        if(period==null||period.BranchId!=sale.BranchId)return new(SyntheticMarketerOutcome.Ineligible);
        string Key(MarketerAwardKind kind)=>$"growth:v1:marketer:{sale.DocumentId:N}:{(int)kind}";
        var firstKey=Key(MarketerAwardKind.FirstSale);
        var shareKey=Key(MarketerAwardKind.CommissionShare);
        var existing=await db.Set<MarketerRewardEvent>().AsNoTracking().Where(x=>x.ProgramId==period.ProgramId&&x.BeneficiaryId==period.MarketerId&&
            (x.EventKey==firstKey||x.EventKey==shareKey)).ToListAsync(ct);
        if(existing.Count>0)return new(SyntheticMarketerOutcome.Replayed,
            existing.Where(x=>x.AwardKind==MarketerAwardKind.FirstSale).Sum(x=>x.GrantedRial),
            existing.Where(x=>x.AwardKind==MarketerAwardKind.CommissionShare).Sum(x=>x.GrantedRial));
        var active=await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.MarketerRewards&&f.Enabled&&f.ChangedUtc<=sale.EventUtc,ct);
        if(!active||!await db.Set<RewardProgram>().AsNoTracking().AnyAsync(p=>p.Id==period.ProgramId&&p.Kind==RewardProgramKind.Marketer&&p.Enabled,ct))
            return new(SyntheticMarketerOutcome.Disabled);
        var hasReferral=await (from x in db.Set<ReferralAttribution>().AsNoTracking() join p in db.Set<RewardProgram>() on x.ProgramId equals p.Id where x.RecipientId==sale.BuyerId&&x.AttributedUtc<=sale.EventUtc&&p.Kind==RewardProgramKind.Referral select x.Id).AnyAsync(ct);
        var overlap=hasReferral||period.MarketerId==sale.BuyerId;
        if(overlap)return new(SyntheticMarketerOutcome.AttributionOverlap);
        var earlier=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.Purchases p JOIN dbo.PurchaseInvoices i ON i.PurchaseId=p.Id AND i.State=2
              JOIN dbo.LedgerDocuments d ON d.PurchaseId=p.Id AND d.EventKey=CONCAT('invoice:close:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
              JOIN dbo.OutboxEvents e ON e.EventKey=CONCAT('order-finance-closed:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
              WHERE p.BranchId={sale.BranchId} AND p.Id<>{sale.PurchaseId} AND e.ContractName='order-finance-closed'
               AND (e.OccurredUtc<{sale.EventUtc} OR (e.OccurredUtc={sale.EventUtc} AND e.Id<{outboxId}))
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);
        var budget=(long)Math.Max(0,sale.SiteShareRial-await SyntheticSponsorReservations.PlatformAsync(db,sale.PurchaseId,ct));
        var quote=MarketerRewardPolicy.Quote(new MarketerAwardInput(true,period.EffectiveFromUtc,period.EffectiveUntilUtc,
            sale.EventUtc,true,earlier==0,sale.SiteShareRial,period.FirstSaleAwardRial,period.CommissionShareBasisPoints,budget));
        if(quote.Status!=MarketerAwardStatus.Accepted)return new(quote.Status==MarketerAwardStatus.NoFunding
            ?SyntheticMarketerOutcome.Budget:SyntheticMarketerOutcome.Ineligible);
        if(quote.FirstSaleRial>0)db.Add(Create(MarketerAwardKind.FirstSale,quote.FirstSaleRial));
        if(quote.ContinuingRial>0)db.Add(Create(MarketerAwardKind.CommissionShare,quote.ContinuingRial));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SyntheticMarketerOutcome.Granted,quote.FirstSaleRial,quote.ContinuingRial);

        MarketerRewardEvent Create(MarketerAwardKind kind,long amount)=>new()
        {
            Id=Guid.NewGuid(),ProgramId=period.ProgramId,PeriodId=periodId,BeneficiaryId=period.MarketerId,PurchaseId=sale.PurchaseId,
            EventKey=Key(kind),AwardKind=kind,GrantedRial=amount,RecordedUtc=sale.EventUtc
        };
    }


    public async Task<SyntheticMarketerResult> ApplyRecruitedCustomerAsync(Guid outboxId, Guid periodId,Guid attributionId,
        CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticMarketerOutcome.Disabled);
        if(new[]{outboxId,periodId,attributionId}.Any(g=>g==Guid.Empty))return new(SyntheticMarketerOutcome.Missing);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        var selected=await Read(outboxId,ct);
        if(selected is null)return new(SyntheticMarketerOutcome.Unverified);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Purchases WITH (UPDLOCK,HOLDLOCK) WHERE Id={selected.PurchaseId}
            """).SingleOrDefaultAsync(ct);
        if(locked!=selected.PurchaseId)return new(SyntheticMarketerOutcome.Missing);
        var sale=await Read(outboxId,ct);
        if(sale is null)return new(SyntheticMarketerOutcome.Unverified);
        var attribution=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.ReferralAttributions WITH (UPDLOCK,HOLDLOCK) WHERE Id={attributionId}
            """).SingleOrDefaultAsync(ct);
        if(attribution!=attributionId)return new(SyntheticMarketerOutcome.Missing);
        var a=await db.Set<ReferralAttribution>().SingleAsync(x=>x.Id==attributionId,ct);
        var period=await db.Set<MarketerRewardPeriod>().AsNoTracking().SingleOrDefaultAsync(x=>x.Id==periodId,ct);
        if(period is null||period.BranchId!=sale.BranchId||a.ProgramId!=period.ProgramId||a.ReferrerId!=period.MarketerId||
            a.RecipientId!=sale.BuyerId||a.ReferrerId==sale.BuyerId||a.AttributedUtc>sale.EventUtc)
            return new(SyntheticMarketerOutcome.Ineligible);
        var code=await db.Set<ReferralCode>().AsNoTracking().SingleAsync(x=>x.Id==a.CodeId,ct);
        if(a.AttributedUtc<code.CreatedUtc||code.ExpiresUtc is { } expire&&a.AttributedUtc>=expire||
            code.RevokedUtc is { } revoke&&a.AttributedUtc>=revoke)return new(SyntheticMarketerOutcome.Ineligible);
        var key=$"growth:v1:marketer-recruit:{sale.DocumentId:N}";
        var former=await db.Set<MarketerRewardEvent>().AsNoTracking().SingleOrDefaultAsync(x=>x.ProgramId==period.ProgramId&&
            x.BeneficiaryId==period.MarketerId&&x.EventKey==key,ct);
        if(former is not null)return new(SyntheticMarketerOutcome.Replayed,ContinuingRial:former.GrantedRial);
        if(a.FirstQualifyingPurchaseId.HasValue||sale.EventUtc<period.EffectiveFromUtc||sale.EventUtc>=period.EffectiveUntilUtc)
            return new(SyntheticMarketerOutcome.Ineligible);
        var feature=await db.FeatureActivations.AsNoTracking().SingleAsync(x=>x.Feature==GrowthFeature.MarketerRewards,ct);
        if(!feature.Enabled||feature.ChangedUtc is null||sale.EventUtc<feature.ChangedUtc||
            !await db.Set<RewardProgram>().AnyAsync(p=>p.Id==period.ProgramId&&p.Kind==RewardProgramKind.Marketer&&p.Enabled,ct))
            return new(SyntheticMarketerOutcome.Disabled);
        if(await (from r in db.Set<ReferralAttribution>() join p in db.Set<RewardProgram>() on r.ProgramId equals p.Id
                  where r.RecipientId==sale.BuyerId&&r.AttributedUtc<=sale.EventUtc&&p.Kind==RewardProgramKind.Referral select r.Id).AnyAsync(ct))
            return new(SyntheticMarketerOutcome.AttributionOverlap);
        var policies=await db.Set<RewardPolicyVersion>().AsNoTracking().Where(p=>p.ProgramId==period.ProgramId&&
            p.FundingSource==RewardFundingSource.Platform&&p.FixedAwardRial>0&&p.EffectiveFromUtc<=sale.EventUtc&&
            (p.EffectiveUntilUtc==null||p.EffectiveUntilUtc>sale.EventUtc)).Take(2).ToListAsync(ct);
        if(policies.Count!=1)return new(SyntheticMarketerOutcome.Ineligible);
        var policy=policies[0];
        var after=new[]{a.AttributedUtc,period.EffectiveFromUtc,feature.ChangedUtc.Value,policy.EffectiveFromUtc}.Max();
        var minimum=Math.Max(1L,policy.MinimumOrderRial);
        var earlier=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.Purchases p JOIN dbo.PurchaseInvoices i ON i.PurchaseId=p.Id AND i.State=2
              JOIN dbo.LedgerDocuments d ON d.PurchaseId=p.Id AND d.EventKey=CONCAT('invoice:close:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
              JOIN dbo.OutboxEvents o ON o.EventKey=CONCAT('order-finance-closed:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
                  AND o.ContractName='order-finance-closed'
              JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id AND l.Side=2 JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind IN(5,6)
              WHERE p.PayerId={sale.BuyerId} AND p.BranchId={sale.BranchId} AND p.Id<>{sale.PurchaseId} AND o.OccurredUtc>={after}
                 AND (o.OccurredUtc<{sale.EventUtc} OR (o.OccurredUtc={sale.EventUtc} AND o.Id<{outboxId}))
              GROUP BY p.Id HAVING SUM(CONVERT(decimal(38,0),l.AmountRial))>={minimum}
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);
        if(earlier!=0||sale.NetRial<minimum)return new(SyntheticMarketerOutcome.Ineligible);
        var amount=Math.Min(policy.FixedAwardRial!.Value,policy.MaximumAwardRial??long.MaxValue);
        if(amount>sale.SiteShareRial-await SyntheticSponsorReservations.PlatformAsync(db,sale.PurchaseId,ct))
            return new(SyntheticMarketerOutcome.Budget);
        db.Add(new MarketerRewardEvent {Id=Guid.NewGuid(),ProgramId=period.ProgramId,PeriodId=periodId,BeneficiaryId=period.MarketerId,
            PurchaseId=sale.PurchaseId,EventKey=key,AwardKind=MarketerAwardKind.RecruitedCustomer,GrantedRial=amount,RecordedUtc=sale.EventUtc});
        a.FirstQualifyingPurchaseId=sale.PurchaseId;a.QualifiedUtc=sale.EventUtc;
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return new(SyntheticMarketerOutcome.Granted,ContinuingRial:amount);
    }

    private Task<ClosedSale?> Read(Guid id,CancellationToken ct)=>db.Database.SqlQuery<ClosedSale>($"""
        SELECT p.Id AS PurchaseId,p.BranchId,p.PayerId AS BuyerId,d.Id AS DocumentId,e.OccurredUtc AS EventUtc,
               CONVERT(bigint,COALESCE(SUM(CASE WHEN l.Side=2 AND a.Kind IN(5,6) THEN CONVERT(decimal(38,0),l.AmountRial) END),0)) AS NetRial,
               CONVERT(bigint,COALESCE(SUM(CASE WHEN l.Side=2 AND a.Kind=6 THEN CONVERT(decimal(38,0),l.AmountRial) END),0)) AS SiteShareRial
        FROM dbo.OutboxEvents e JOIN dbo.Purchases p ON p.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.PurchaseId'))
        JOIN dbo.PurchaseInvoices i ON i.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.InvoiceId'))
             AND i.PurchaseId=p.Id AND i.State=2 AND i.FinalizedAtUtc IS NOT NULL
        JOIN dbo.LedgerDocuments d ON d.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.DocumentId'))
             AND d.PurchaseId=p.Id AND d.EventKey=CONCAT('invoice:close:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
        JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId
        WHERE e.Id={id} AND e.ContractName='order-finance-closed' AND e.ContractVersion=1
              AND NOT EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
        GROUP BY p.Id,p.BranchId,p.PayerId,d.Id,e.OccurredUtc
        """).SingleOrDefaultAsync(ct);

    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

