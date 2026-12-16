using System.Numerics;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class GiftCorrectionProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>f.CreateDbContext([]);
        await using var target=Open();
        KafeDbContext V1()=>new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        await using var seed=V1();
        var basis=(await target.Database.SqlQueryRaw<Basis>("""
            SELECT TOP(1) g.Id AS GiftId,g.PurchaseId,g.BeneficiaryId,g.IssuedRial,d.Id AS ClosingId,l.AmountRial AS TotalRial,
                pay.Id AS PaymentId,pay.GatewayRial,d.CreatedUtc
            FROM v2.GiftCredits g JOIN dbo.LedgerDocuments d ON d.PurchaseId=g.PurchaseId AND d.EventKey LIKE 'invoice:close:%'
            JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id AND l.Side=1
            JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind=8
            JOIN dbo.PurchasePayments pay ON pay.PurchaseId=g.PurchaseId AND pay.GatewayRial>0 AND pay.State=3
            WHERE g.AvailableRial=g.IssuedRial AND g.IssuedRial>=2 AND l.AmountRial>=4 AND
                pay.GatewayRial>=l.AmountRial/2 AND NOT EXISTS(SELECT 1 FROM dbo.LedgerDocuments x WHERE x.AdjustsDocumentId=d.Id)
            ORDER BY g.IssuedUtc,g.Id
            """).ToListAsync()).Single();
        var refundRial=basis.TotalRial/2;
        var now=basis.CreatedUtc.AddHours(1);
        var expense=await seed.Set<LedgerAccount>().SingleOrDefaultAsync(x=>x.Kind==LedgerAccountKind.RefundExpense);
        if(expense is null)seed.Add(expense=new LedgerAccount {Id=Guid.NewGuid(),Kind=LedgerAccountKind.RefundExpense});
        var wallet=await seed.Set<LedgerAccount>().SingleOrDefaultAsync(x=>x.Kind==LedgerAccountKind.CustomerWallet&&x.CustomerId==basis.BeneficiaryId);
        if(wallet is null)seed.Add(wallet=new LedgerAccount {Id=Guid.NewGuid(),Kind=LedgerAccountKind.CustomerWallet,CustomerId=basis.BeneficiaryId});
        var actual=new LedgerDocument {Id=Guid.NewGuid(),PurchaseId=basis.PurchaseId,AdjustsDocumentId=basis.ClosingId,
            EventKey="fixture:v2:refund:"+Guid.NewGuid().ToString("N"),CreatedUtc=now};
        seed.AddRange(actual,new LedgerEntry{DocumentId=actual.Id,LineNumber=1,AccountId=expense.Id,Side=EntrySide.Debit,AmountRial=refundRial},
            new LedgerEntry{DocumentId=actual.Id,LineNumber=2,AccountId=wallet.Id,Side=EntrySide.Credit,AmountRial=refundRial},
            new PaymentRefund {Id=Guid.NewGuid(),PaymentId=basis.PaymentId,DocumentId=actual.Id,Source=FundingSource.Gateway,
                BeneficiaryWalletId=wallet.Id,EventKey=actual.EventKey,AmountRial=refundRial});
        await seed.SaveChangesAsync();

        decimal before=(await new CustomerWalletReader(seed).ReadAsync(basis.BeneficiaryId))!.BalanceRial;
        var count=await seed.Set<LedgerDocument>().CountAsync();
        var clock=new Clock(now);
        await using(var b=Open())
            Equal(SyntheticGiftCorrectionOutcome.Unverified,(await new SyntheticGiftAwardCorrectionWriter(b,clock)
                .ReconcileAsync(basis.GiftId,Guid.NewGuid())).Outcome);
        await using var a=Open();await using var two=Open();
        var x=await Task.WhenAll(new SyntheticGiftAwardCorrectionWriter(a,clock).ReconcileAsync(basis.GiftId,actual.Id),
            new SyntheticGiftAwardCorrectionWriter(two,clock).ReconcileAsync(basis.GiftId,actual.Id));
        Equal(1,x.Count(e=>e.Outcome==SyntheticGiftCorrectionOutcome.Corrected));
        Equal(1,x.Count(e=>e.Outcome==SyntheticGiftCorrectionOutcome.Replayed));
        var adjusted=(await target.Set<GiftCredit>().AsNoTracking().SingleAsync(g=>g.Id==basis.GiftId));
        var expected=(long)(((BigInteger)basis.IssuedRial*refundRial+basis.TotalRial/2)/basis.TotalRial);
        Equal(basis.IssuedRial-expected,adjusted.AvailableRial);
        Equal(basis.IssuedRial,adjusted.IssuedRial);
        Equal(1,await target.Set<GiftCreditMovement>().CountAsync(m=>m.CreditId==basis.GiftId&&m.Kind==GiftMovementKind.Revoke));
        await using var after=V1();
        Equal(before,(await new CustomerWalletReader(after).ReadAsync(basis.BeneficiaryId))!.BalanceRial);
        Equal(count,await after.Set<LedgerDocument>().CountAsync());
        Console.WriteLine("PASS: verified post-sale refund corrected only the remaining gift, proportional amount, one compensating record under replay, existing paid wallet unchanged.");
    }
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private sealed class Basis
    {
        public Guid GiftId {get;set;} public Guid PurchaseId {get;set;} public Guid BeneficiaryId {get;set;}
        public long IssuedRial {get;set;} public Guid ClosingId {get;set;} public long TotalRial {get;set;}
        public Guid PaymentId {get;set;} public long GatewayRial {get;set;} public DateTimeOffset CreatedUtc {get;set;}
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

