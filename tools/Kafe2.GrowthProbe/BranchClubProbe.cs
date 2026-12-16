using Kafe2.Infrastructure.Growth;
using Kafe2.Application.Growth;
using Microsoft.EntityFrameworkCore;

internal static class BranchClubProbe
{
    internal static async Task Run(bool milestone=false)
    {
        var factory=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>factory.CreateDbContext([]);
        await using var db=Open();
        var rows=await db.Database.SqlQueryRaw<Sale>("""
            SELECT TOP(1) e.Id AS EventId,e.OccurredUtc AS ClosedUtc,p.Id AS PurchaseId,p.BranchId,b.CustomerId,l.AmountRial AS ShareRial
            FROM dbo.OutboxEvents e JOIN dbo.LedgerDocuments d ON d.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.DocumentId'))
            JOIN dbo.Purchases p ON p.Id=d.PurchaseId JOIN dbo.Bookings b ON b.Id=p.BookingId
            JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id AND l.Side=2
            JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind=5 AND a.BranchId=p.BranchId
            WHERE e.ContractName='order-finance-closed' AND l.AmountRial>0
                AND NOT EXISTS(SELECT 1 FROM v2.GiftCredits g WHERE g.PurchaseId=p.Id AND g.FundingSource=2)
                AND NOT EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
            ORDER BY e.OccurredUtc,e.Id
            """).ToListAsync();
        var sale=rows.Single();
        var other=(await db.Database.SqlQuery<Guid>($"""
            SELECT TOP(1) Id AS [Value] FROM dbo.Branches WHERE Id<>{sale.BranchId} ORDER BY Id
            """).ToListAsync()).Single();
        var right=Add(sale.BranchId);
        var wrong=Add(other);
        var enabled=await db.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.BranchClub);
        enabled.Enabled=true;enabled.Revision++;enabled.ChangedUtc=sale.ClosedUtc;enabled.ChangedByUserId=sale.CustomerId;
        await db.SaveChangesAsync();
        var version=await db.Set<RewardPolicyVersion>().SingleAsync(p=>p.ProgramId==right.Id);
        var terms=new BranchMilestoneTerms(version.Id,BranchMilestoneKind.VisitCount,1,0,0,sale.ClosedUtc,sale.ClosedUtc.AddDays(1));
        Task<ClubGrantResult> Apply(KafeGrowthDbContext context)=>milestone
            ?new SyntheticGlobalClubGrantWriter(context).ApplyBranchMilestoneAsync(sale.EventId,right.Id,terms)
            :new SyntheticGlobalClubGrantWriter(context).ApplyBranchAsync(sale.EventId,right.Id);

        await using(var outOfScope=Open())
            Equal(ClubGrantOutcome.Disabled,(await new SyntheticGlobalClubGrantWriter(outOfScope).ApplyBranchAsync(sale.EventId,wrong.Id)).Outcome);
        await using(var apply=Open())
            Equal(ClubGrantOutcome.Granted,(await Apply(apply)).Outcome);
        await using(var replay=Open())
            Equal(ClubGrantOutcome.AlreadyGranted,(await Apply(replay)).Outcome);
        var credit=await db.Set<GiftCredit>().AsNoTracking().SingleAsync(g=>g.ProgramId==right.Id);
        Equal(sale.CustomerId,credit.BeneficiaryId);
        Equal(sale.ShareRial,credit.IssuedRial);
        Equal(RewardFundingSource.Branch,credit.FundingSource);
        if(milestone&&!credit.EventKey.StartsWith("growth:v1:club-milestone:",StringComparison.Ordinal))throw new InvalidOperationException("Milestone key was not frozen.");
        enabled.Enabled=false;enabled.Revision++;enabled.ChangedUtc=sale.ClosedUtc.AddMinutes(1);await db.SaveChangesAsync();
        Console.WriteLine("PASS: verified branch visit can award only that branch's funded share, credited to the attendee once, never a foreign branch.");

        RewardProgram Add(Guid scope)
        {
            var id=Guid.NewGuid();
            var program=new RewardProgram {Id=id,Code="qa-"+id.ToString("N"),Kind=RewardProgramKind.BranchClub,BranchId=scope,Enabled=true};
            db.AddRange(program,new RewardPolicyVersion {Id=Guid.NewGuid(),ProgramId=id,Revision=1,FundingSource=RewardFundingSource.Branch,
                FixedAwardRial=sale.ShareRial,GiftLifetimeDays=10,EffectiveFromUtc=sale.ClosedUtc.AddDays(-1)});
            return program;
        }
    }
    private sealed class Sale
    {
        public Guid EventId {get;set;} public DateTimeOffset ClosedUtc {get;set;} public Guid PurchaseId {get;set;}
        public Guid BranchId {get;set;} public Guid CustomerId {get;set;} public long ShareRial {get;set;}
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

