using Kafe2.Application.Growth;
using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static class OwnerClubProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>f.CreateDbContext([]);
        await using var target=Open();
        var sale=(await target.Database.SqlQueryRaw<Sale>("""
            SELECT TOP(1) e.Id AS EventId,e.OccurredUtc AS ClosedUtc,p.Id AS PurchaseId,p.BranchId,o.OwnerId,
                b.CustomerId,l.AmountRial AS ShareRial
            FROM dbo.OutboxEvents e JOIN dbo.LedgerDocuments d ON d.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.DocumentId'))
            JOIN dbo.Purchases p ON p.Id=d.PurchaseId JOIN dbo.Bookings b ON b.Id=p.BookingId
            JOIN dbo.Branches s ON s.Id=p.BranchId JOIN dbo.Businesses o ON o.Id=s.BusinessId
            JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id AND l.Side=2 JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind=5 AND a.BranchId=p.BranchId
            WHERE e.ContractName='order-finance-closed' AND l.AmountRial>=2
                AND NOT EXISTS(SELECT 1 FROM v2.GiftCredits g WHERE g.PurchaseId=p.Id AND g.FundingSource=2)
                AND NOT EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
            ORDER BY e.OccurredUtc,e.Id
            """).ToListAsync()).Single();
        var clock=new Clock(sale.ClosedUtc.AddMinutes(-2));
        var request=Guid.NewGuid();
        var flag=await target.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.BranchClub);
        flag.Enabled=true;flag.Revision++;flag.ChangedUtc=sale.ClosedUtc;flag.ChangedByUserId=sale.OwnerId;
        await target.SaveChangesAsync();

        await using(var invalid=Open())
            Equal(SyntheticBranchClubPlanOutcome.Forbidden,(await new SyntheticBranchClubPlanWriter(invalid,clock).CreateAsync(Guid.NewGuid(),
                sale.BranchId,request,BranchMilestoneKind.VisitCount,1,0,0,2,10,sale.ClosedUtc,sale.ClosedUtc.AddDays(1))).Outcome);
        await using(var plan=Open())
        {
            var create=await new SyntheticBranchClubPlanWriter(plan,clock).CreateAsync(sale.OwnerId,sale.BranchId,request,
                BranchMilestoneKind.VisitCount,1,0,0,2,10,sale.ClosedUtc,sale.ClosedUtc.AddDays(1));
            Equal(SyntheticBranchClubPlanOutcome.Created,create.Outcome);
            await using var replay=Open();
            Equal(SyntheticBranchClubPlanOutcome.Replayed,(await new SyntheticBranchClubPlanWriter(replay,clock).CreateAsync(sale.OwnerId,sale.BranchId,request,
                BranchMilestoneKind.VisitCount,1,0,0,2,10,sale.ClosedUtc,sale.ClosedUtc.AddDays(1))).Outcome);
            await using var a=Open();await using var b=Open();
            var payout=await Task.WhenAll(new SyntheticBranchClubPlanWriter(a,clock).ApplyConfiguredSaleAsync(sale.EventId,create.ProgramId!.Value),
                new SyntheticBranchClubPlanWriter(b,clock).ApplyConfiguredSaleAsync(sale.EventId,create.ProgramId!.Value));
            Equal(1,payout.Count(x=>x.Outcome==ClubGrantOutcome.Granted));
            Equal(1,payout.Count(x=>x.Outcome==ClubGrantOutcome.AlreadyGranted));
            var gift=await target.Set<GiftCredit>().AsNoTracking().SingleAsync(g=>g.ProgramId==create.ProgramId.Value);
            Equal(2L,gift.IssuedRial);Equal(sale.CustomerId,gift.BeneficiaryId);
            Equal(true,gift.EventKey.StartsWith("growth:v1:club-milestone:",StringComparison.Ordinal));
        }
        flag.Enabled=false;flag.Revision++;flag.ChangedUtc=sale.ClosedUtc.AddMinutes(1);await target.SaveChangesAsync();
        Console.WriteLine("PASS: owner-only stored branch club plan, idempotent configuration, and one award from the saved visit threshold.");
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private sealed class Sale
    {
        public Guid EventId {get;set;} public DateTimeOffset ClosedUtc {get;set;} public Guid PurchaseId {get;set;}
        public Guid BranchId {get;set;} public Guid OwnerId {get;set;} public Guid CustomerId {get;set;} public long ShareRial {get;set;}
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

