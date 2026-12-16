using System.Data;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum ClubGrantOutcome { Disabled, Missing, Unverified, Ineligible, InsufficientFunding, AlreadyGranted, Granted }
public sealed record ClubGrantResult(ClubGrantOutcome Outcome, long Rial=0);

/// <summary>Local acceptance worker only. Records a synthetic V2 gift; it cannot edit the V1 ledger or contact a provider.</summary>
public sealed class SyntheticGlobalClubGrantWriter(KafeGrowthDbContext growth)
{
    private sealed class ClubHistory { public int PriorCount {get;set;} public long PriorRial {get;set;} public DateTimeOffset? PreviousUtc {get;set;} }

    private sealed class ClosedSale
    {
        public Guid InvoiceId { get; set; }
        public Guid DocumentId { get; set; }
        public Guid BuyerId { get; set; }
        public Guid BranchId { get; set; }
        public Guid AttendeeId { get; set; }
        public DateTimeOffset FinalizedUtc { get; set; }
        public long BranchRial { get; set; }
        public long PlatformRial { get; set; }
    }

    public Task<ClubGrantResult> ApplyAsync(Guid outboxId,Guid programId,CancellationToken ct=default)=>
        ApplyCoreAsync(outboxId,programId,false,null,ct);
    public Task<ClubGrantResult> ApplyBranchAsync(Guid outboxId,Guid programId,CancellationToken ct=default)=>
        ApplyCoreAsync(outboxId,programId,true,null,ct);

    public Task<ClubGrantResult> ApplyBranchMilestoneAsync(Guid outboxId,Guid programId,BranchMilestoneTerms terms,CancellationToken ct=default)=>
        ApplyCoreAsync(outboxId,programId,true,terms,ct);

    private async Task<ClubGrantResult> ApplyCoreAsync(Guid outboxId,Guid programId,bool branchClub,BranchMilestoneTerms? milestone,CancellationToken ct)
    {
        if(!IsSynthetic(growth))return new(ClubGrantOutcome.Disabled);
        if(outboxId==Guid.Empty||programId==Guid.Empty)return new(ClubGrantOutcome.Missing);
        if(growth.Database.CurrentTransaction is not null||growth.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh growth context.");

        var saleId=await growth.Database.SqlQuery<Guid>($"""
            SELECT TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.PurchaseId')) AS [Value]
            FROM dbo.OutboxEvents e
            WHERE e.Id={outboxId} AND e.ContractName='order-finance-closed' AND e.ContractVersion=1
              AND ISJSON(e.PayloadJson)=1 AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.PurchaseId')) IS NOT NULL
            """).SingleOrDefaultAsync(ct);
        if(saleId==Guid.Empty)return new(ClubGrantOutcome.Missing);
        await using var tx=await growth.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        // Same lock as the V1 finance and dispute transitions; serializes grants against one source of funding.
        var locked=await growth.Database.SqlQuery<Guid>($"""
            SELECT p.Id AS [Value] FROM dbo.Purchases p WITH (UPDLOCK,HOLDLOCK) WHERE p.Id={saleId}
            """).SingleOrDefaultAsync(ct);
        if(locked!=saleId)return new(ClubGrantOutcome.Missing);
        var sale=await growth.Database.SqlQuery<ClosedSale>($"""
            SELECT i.Id AS InvoiceId, d.Id AS DocumentId, p.PayerId AS BuyerId,p.BranchId,b.CustomerId AS AttendeeId,
                   e.OccurredUtc AS FinalizedUtc,
                   CONVERT(bigint,COALESCE(SUM(CASE WHEN a.Kind=5 AND l.Side=2 THEN CONVERT(decimal(38,0),l.AmountRial) END),0)) AS BranchRial,
                   CONVERT(bigint,COALESCE(SUM(CASE WHEN a.Kind=6 AND l.Side=2 THEN CONVERT(decimal(38,0),l.AmountRial) END),0)) AS PlatformRial
            FROM dbo.OutboxEvents e
            JOIN dbo.Purchases p ON p.Id={saleId}
            JOIN dbo.Bookings b ON b.Id=p.BookingId
            JOIN dbo.PurchaseInvoices i ON i.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.InvoiceId'))
                 AND i.PurchaseId=p.Id AND i.State=2 AND i.FinalizedAtUtc IS NOT NULL
            JOIN dbo.LedgerDocuments d ON d.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.DocumentId'))
                 AND d.PurchaseId=p.Id AND d.EventKey=CONCAT('invoice:close:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
            JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId
            WHERE e.Id={outboxId} AND e.ContractName='order-finance-closed' AND e.ContractVersion=1
              AND NOT EXISTS (SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
            GROUP BY i.Id,d.Id,p.PayerId,p.BranchId,b.CustomerId,e.OccurredUtc
            """).SingleOrDefaultAsync(ct);
        if(sale is null)return new(ClubGrantOutcome.Unverified);
        var awardKind=branchClub?GrowthAwardKind.BranchClub:GrowthAwardKind.PlatformClub;
        var programKind=branchClub?RewardProgramKind.BranchClub:RewardProgramKind.GlobalClub;
        var flag=branchClub?GrowthFeature.BranchClub:GrowthFeature.GlobalRewards;
        var sponsor=branchClub?RewardFundingSource.Branch:RewardFundingSource.Platform;
        var payout=branchClub?sale.BranchRial:sale.PlatformRial;
        var beneficiary=branchClub?sale.AttendeeId:sale.BuyerId;
        Guid? branch=branchClub?sale.BranchId:null;
        var eventKey=GrowthAwardPolicy.SaleEvent(sale.DocumentId,awardKind);
        var replay=await growth.Set<GiftCredit>().AsNoTracking().SingleOrDefaultAsync(g=>
            g.ProgramId==programId&&g.BeneficiaryId==beneficiary&&g.EventKey==eventKey,ct);
        if(replay is not null)return new(ClubGrantOutcome.AlreadyGranted,replay.IssuedRial);
        var feature=await growth.FeatureActivations.AsNoTracking().SingleAsync(f=>f.Feature==flag,ct);
        var program=await growth.Set<RewardProgram>().AsNoTracking().SingleOrDefaultAsync(p=>
            p.Id==programId&&p.Kind==programKind&&p.BranchId==branch,ct);
        if(!feature.Enabled||feature.ChangedUtc is null||program?.Enabled!=true)return new(ClubGrantOutcome.Disabled);
        var policies=await growth.Set<RewardPolicyVersion>().AsNoTracking().Where(p=>
            p.ProgramId==programId&&p.FundingSource==sponsor&&p.EffectiveFromUtc<=sale.FinalizedUtc&&
            (p.EffectiveUntilUtc==null||p.EffectiveUntilUtc>sale.FinalizedUtc)).Take(2).ToListAsync(ct);
        if(policies.Count!=1)return new(ClubGrantOutcome.Ineligible);
        var policy=policies[0];

        if(milestone is not null)
        {
            if(!branchClub||milestone.VersionId!=policy.Id)return new(ClubGrantOutcome.Ineligible);
            var customerLock=await growth.Database.SqlQuery<Guid>($"""
                SELECT Id AS [Value] FROM dbo.AspNetUsers WITH (UPDLOCK,HOLDLOCK) WHERE Id={beneficiary}
                """).SingleOrDefaultAsync(ct);
            if(customerLock!=beneficiary)return new(ClubGrantOutcome.Missing);
            var history=await growth.Database.SqlQuery<ClubHistory>($"""
                SELECT COUNT(CASE WHEN closed.OccurredUtc>={milestone.PeriodFromUtc} THEN 1 END) AS PriorCount,
                       CONVERT(bigint,COALESCE(SUM(CASE WHEN closed.OccurredUtc>={milestone.PeriodFromUtc} THEN closed.NetRial ELSE 0 END),0)) AS PriorRial,
                       MAX(closed.OccurredUtc) AS PreviousUtc
                FROM (
                  SELECT e.OccurredUtc,p.Id,SUM(CONVERT(decimal(38,0),l.AmountRial)) AS NetRial
                  FROM dbo.Purchases p JOIN dbo.Bookings b ON b.Id=p.BookingId
                  JOIN dbo.PurchaseInvoices i ON i.PurchaseId=p.Id AND i.State=2 AND i.FinalizedAtUtc IS NOT NULL
                  JOIN dbo.LedgerDocuments d ON d.PurchaseId=p.Id AND d.EventKey=CONCAT('invoice:close:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
                  JOIN dbo.OutboxEvents e ON e.EventKey=CONCAT('order-finance-closed:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
                       AND e.ContractName='order-finance-closed' AND e.ContractVersion=1
                  JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id AND l.Side=2 JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind IN(5,6)
                  WHERE p.Id<>{saleId} AND p.BranchId={sale.BranchId} AND b.CustomerId={beneficiary}
                     AND (e.OccurredUtc<{sale.FinalizedUtc} OR (e.OccurredUtc={sale.FinalizedUtc} AND e.Id<{outboxId}))
                  GROUP BY e.OccurredUtc,p.Id
                ) closed
                """).SingleAsync(ct);
            var hit=BranchMilestonePolicy.Evaluate(milestone,new BranchVisitEvidence(history.PriorCount,history.PriorRial,
                checked(sale.PlatformRial+sale.BranchRial),history.PreviousUtc,sale.FinalizedUtc,true));
            if(!hit.Award||hit.StableEventKey is null)return new(ClubGrantOutcome.Ineligible);
            eventKey=hit.StableEventKey;
            var milestoneReplay=await growth.Set<GiftCredit>().AsNoTracking().SingleOrDefaultAsync(g=>
                g.ProgramId==programId&&g.BeneficiaryId==beneficiary&&g.EventKey==eventKey,ct);
            if(milestoneReplay is not null)return new(ClubGrantOutcome.AlreadyGranted,milestoneReplay.IssuedRial);
        }

        var already=sponsor==RewardFundingSource.Platform ? await SyntheticSponsorReservations.PlatformAsync(growth,saleId,ct) : await growth.Set<GiftCredit>().AsNoTracking().Where(g=>g.PurchaseId==saleId&&g.FundingSource==sponsor).Select(g=>(decimal)g.IssuedRial).SumAsync(ct);
        var budget=(long)Math.Max(0,payout-already);
        var terms=new GrowthAwardTerms(true,feature.ChangedUtc,policy.EffectiveFromUtc,policy.EffectiveUntilUtc,
            policy.FixedAwardRial,policy.AwardBasisPoints,policy.MinimumOrderRial,policy.MaximumAwardRial);
        var amount=GrowthAwardPolicy.ForSale(awardKind,terms,
            new GrowthSaleBasis(saleId,beneficiary,checked(sale.PlatformRial+sale.BranchRial),budget,sale.FinalizedUtc,true,null));
        if(amount.Outcome!=GrowthAwardOutcome.Awarded)return new(amount.Outcome==GrowthAwardOutcome.InsufficientFunding
            ?ClubGrantOutcome.InsufficientFunding:ClubGrantOutcome.Ineligible);
        var credit=new GiftCredit {Id=Guid.NewGuid(),ProgramId=programId,PolicyId=policy.Id,BeneficiaryId=beneficiary,
            PurchaseId=saleId,EventKey=eventKey,FundingSource=sponsor,IssuedRial=amount.Rial,AvailableRial=amount.Rial,
            IssuedUtc=sale.FinalizedUtc,ExpiresUtc=policy.GiftLifetimeDays is { } days ? sale.FinalizedUtc.AddDays(days) : null};
        growth.Add(credit);
        await growth.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(ClubGrantOutcome.Granted,amount.Rial);
    }

    private static bool IsSynthetic(KafeGrowthDbContext db)
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var options=new SqlConnectionStringBuilder(c.ConnectionString);
        return options.IntegratedSecurity && options.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(options.AttachDBFilename)
            && System.Text.RegularExpressions.Regex.IsMatch(options.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

