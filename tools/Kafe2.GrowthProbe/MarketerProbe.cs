using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static class MarketerProbe
{
    internal static async Task Run()
    {
        var factory=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>factory.CreateDbContext([]);
        await using var target=Open();
        var sale=(await target.Database.SqlQueryRaw<Sale>("""
            SELECT TOP(1) e.Id AS EventId,e.OccurredUtc AS ClosedUtc,p.Id AS PurchaseId,p.BranchId,p.PayerId AS BuyerId,l.AmountRial AS ShareRial
            FROM dbo.OutboxEvents e JOIN dbo.LedgerDocuments d ON d.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.DocumentId'))
            JOIN dbo.Purchases p ON p.Id=d.PurchaseId JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id AND l.Side=2
            JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind=6
            WHERE e.ContractName='order-finance-closed' AND l.AmountRial>=10
                AND NOT EXISTS(SELECT 1 FROM v2.ReferralAttributions r WHERE r.RecipientId=p.PayerId)
                AND NOT EXISTS(SELECT 1 FROM v2.GiftCredits g WHERE g.PurchaseId=p.Id AND g.FundingSource=1)
                AND NOT EXISTS(SELECT 1 FROM v2.MarketerRewardEvents m WHERE m.PurchaseId=p.Id)
                AND NOT EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
                AND NOT EXISTS(
                 SELECT 1 FROM dbo.Purchases prior JOIN dbo.OutboxEvents earlier
                   ON prior.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(earlier.PayloadJson,'$.PurchaseId'))
                 WHERE prior.BranchId=p.BranchId AND prior.Id<>p.Id AND earlier.ContractName='order-finance-closed'
                   AND (earlier.OccurredUtc<e.OccurredUtc OR (earlier.OccurredUtc=e.OccurredUtc AND earlier.Id<e.Id)))
            ORDER BY e.OccurredUtc,e.Id
            """).ToListAsync()).Single();
        var marketer=(await target.Database.SqlQuery<Guid>($"""
            SELECT TOP(1) Id AS [Value] FROM dbo.AspNetUsers WHERE Id<>{sale.BuyerId} ORDER BY Id
            """).ToListAsync()).Single();
        var program=new RewardProgram {Id=Guid.NewGuid(),Code="qa-"+Guid.NewGuid().ToString("N"),Kind=RewardProgramKind.Marketer,Enabled=true};
        var period=new MarketerRewardPeriod {Id=Guid.NewGuid(),ProgramId=program.Id,BranchId=sale.BranchId,
            MarketerId=marketer,Revision=1,FirstSaleAwardRial=1,CommissionShareBasisPoints=1000,
            EffectiveFromUtc=sale.ClosedUtc.AddMinutes(-60),EffectiveUntilUtc=sale.ClosedUtc.AddDays(1)};
        target.AddRange(program,period);
        await target.SaveChangesAsync();
        await using(var off=Open())
            Equal(SyntheticMarketerOutcome.Disabled,(await new SyntheticMarketerAwardWriter(off).ApplyAsync(sale.EventId,period.Id)).Outcome);
        var flag=await target.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.MarketerRewards);
        flag.Enabled=true;flag.Revision++;flag.ChangedUtc=sale.ClosedUtc;flag.ChangedByUserId=marketer;
        await target.SaveChangesAsync();
        await using var a=Open();await using var b=Open();
        var results=await Task.WhenAll(new SyntheticMarketerAwardWriter(a).ApplyAsync(sale.EventId,period.Id),
            new SyntheticMarketerAwardWriter(b).ApplyAsync(sale.EventId,period.Id));
        Equal(1,results.Count(x=>x.Outcome==SyntheticMarketerOutcome.Granted));
        Equal(1,results.Count(x=>x.Outcome==SyntheticMarketerOutcome.Replayed));
        var paid=results.Single(x=>x.Outcome==SyntheticMarketerOutcome.Granted);
        Equal(1L,paid.FirstSaleRial);
        Equal((sale.ShareRial+5)/10,paid.ContinuingRial);
        var events=await target.Set<MarketerRewardEvent>().AsNoTracking().Where(x=>x.PeriodId==period.Id).ToListAsync();
        Equal(2,events.Count);
        Equal(marketer,events[0].BeneficiaryId);
        Equal(2,events.Select(x=>x.EventKey).Distinct().Count());
        flag.Enabled=false;flag.Revision++;flag.ChangedUtc=sale.ClosedUtc.AddMinutes(1);await target.SaveChangesAsync();
        Console.WriteLine("PASS: verified first branch sale and continuing commission recorded as two distinct obligations exactly once; no real charge.");
    }

    private sealed class Sale
    {
        public Guid EventId {get;set;} public DateTimeOffset ClosedUtc {get;set;} public Guid PurchaseId {get;set;}
        public Guid BranchId {get;set;} public Guid BuyerId {get;set;} public long ShareRial {get;set;}
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

