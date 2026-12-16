using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static class MarketerRecruitProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>f.CreateDbContext([]);
        await using var target=Open();
        var sale=(await target.Database.SqlQueryRaw<Sale>("""
            SELECT TOP(1) e.Id AS EventId,e.OccurredUtc AS ClosedUtc,p.Id AS PurchaseId,p.BranchId,p.PayerId AS BuyerId
            FROM dbo.OutboxEvents e JOIN dbo.LedgerDocuments d ON d.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.DocumentId'))
            JOIN dbo.Purchases p ON p.Id=d.PurchaseId JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id AND l.Side=2
            JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind=6
            WHERE e.ContractName='order-finance-closed' AND l.AmountRial>=10
                AND NOT EXISTS(SELECT 1 FROM v2.ReferralAttributions r WHERE r.RecipientId=p.PayerId)
                AND NOT EXISTS(SELECT 1 FROM v2.GiftCredits g WHERE g.PurchaseId=p.Id AND g.FundingSource=1)
                AND NOT EXISTS(SELECT 1 FROM v2.MarketerRewardEvents m WHERE m.PurchaseId=p.Id)
                AND NOT EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
            ORDER BY e.OccurredUtc,e.Id
            """).ToListAsync()).Single();
        var marketer=(await target.Database.SqlQuery<Guid>($"""
            SELECT TOP(1) Id AS [Value] FROM dbo.AspNetUsers WHERE Id<>{sale.BuyerId} ORDER BY Id
            """).ToListAsync()).Single();
        var program=new RewardProgram {Id=Guid.NewGuid(),Code="qa-"+Guid.NewGuid().ToString("N"),Kind=RewardProgramKind.Marketer,Enabled=true};
        var period=new MarketerRewardPeriod {Id=Guid.NewGuid(),ProgramId=program.Id,BranchId=sale.BranchId,MarketerId=marketer,Revision=1,
            EffectiveFromUtc=sale.ClosedUtc.AddMinutes(-60),EffectiveUntilUtc=sale.ClosedUtc.AddDays(1)};
        var policy=new RewardPolicyVersion {Id=Guid.NewGuid(),ProgramId=program.Id,Revision=1,FundingSource=RewardFundingSource.Platform,
            FixedAwardRial=3,EffectiveFromUtc=sale.ClosedUtc.AddDays(-1)};
        var code=new ReferralCode {Id=Guid.NewGuid(),ProgramId=program.Id,ReferrerId=marketer,Code=Guid.NewGuid().ToString("N"),
            LinkTokenDigest=Guid.NewGuid().ToString("N")+Guid.NewGuid().ToString("N"),
            QrTokenDigest=Guid.NewGuid().ToString("N")+Guid.NewGuid().ToString("N"),CreatedUtc=sale.ClosedUtc.AddMinutes(-30)};
        var attribution=new ReferralAttribution {Id=Guid.NewGuid(),ProgramId=program.Id,CodeId=code.Id,ReferrerId=marketer,
            RecipientId=sale.BuyerId,Channel=ReferralChannel.Qr,AttributedUtc=sale.ClosedUtc.AddMinutes(-15)};
        target.AddRange(program,period,policy,code,attribution);
        var flag=await target.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.MarketerRewards);
        flag.Enabled=true;flag.Revision++;flag.ChangedUtc=sale.ClosedUtc.AddMinutes(-20);flag.ChangedByUserId=marketer;
        await target.SaveChangesAsync();

        await using var a=Open();await using var b=Open();
        var results=await Task.WhenAll(new SyntheticMarketerAwardWriter(a).ApplyRecruitedCustomerAsync(sale.EventId,period.Id,attribution.Id),
            new SyntheticMarketerAwardWriter(b).ApplyRecruitedCustomerAsync(sale.EventId,period.Id,attribution.Id));
        Equal(1,results.Count(x=>x.Outcome==SyntheticMarketerOutcome.Granted));
        Equal(1,results.Count(x=>x.Outcome==SyntheticMarketerOutcome.Replayed));
        var paid=await target.Set<MarketerRewardEvent>().AsNoTracking().SingleAsync(x=>x.PeriodId==period.Id);
        Equal(MarketerAwardKind.RecruitedCustomer,paid.AwardKind);
        Equal(3L,paid.GrantedRial);
        Equal(sale.PurchaseId,(await target.Set<ReferralAttribution>().AsNoTracking().SingleAsync(x=>x.Id==attribution.Id)).FirstQualifyingPurchaseId!.Value);
        flag.Enabled=false;flag.Revision++;flag.ChangedUtc=sale.ClosedUtc.AddMinutes(1);await target.SaveChangesAsync();
        Console.WriteLine("PASS: verified first customer sale attributed to a marketer QR generated its own distinct reward only once.");
    }
    private sealed class Sale
    {
        public Guid EventId {get;set;} public DateTimeOffset ClosedUtc {get;set;} public Guid PurchaseId {get;set;}
        public Guid BranchId {get;set;} public Guid BuyerId {get;set;}
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

