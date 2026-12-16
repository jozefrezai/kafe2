using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class GiftUseProbe
{
    internal static async Task Run()
    {
        var factory=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>factory.CreateDbContext([]);
        await using var target=Open();
        var purchase=(await target.Database.SqlQueryRaw<Order>("""
            SELECT TOP(1) p.Id AS PurchaseId,p.PayerId AS CustomerId,b.Id AS BookingId,b.HoldExpiresUtc AS ExpiresUtc
            FROM dbo.Purchases p JOIN dbo.Bookings b ON b.Id=p.BookingId
            WHERE b.State=1 AND b.HoldExpiresUtc IS NOT NULL AND p.PayableRial>=1000
                AND EXISTS (SELECT 1 FROM dbo.PurchasePayments f WHERE f.PurchaseId=p.Id AND f.State=1)
                AND NOT EXISTS (SELECT 1 FROM dbo.PurchasePayments f WHERE f.PurchaseId=p.Id AND f.State<>1)
                AND NOT EXISTS (SELECT 1 FROM dbo.GatewayAttempts a JOIN dbo.PurchasePayments f ON f.Id=a.PaymentId WHERE f.PurchaseId=p.Id)
            ORDER BY b.HoldExpiresUtc,p.Id
            """).ToListAsync()).Single();
        var stamp=purchase.ExpiresUtc.AddMinutes(-3);
        var clock=new Clock(stamp);
        var program=new RewardProgram {Id=Guid.NewGuid(),Code="qa-"+Guid.NewGuid().ToString("N"),Kind=RewardProgramKind.GlobalClub};
        var price=new RewardPolicyVersion {Id=Guid.NewGuid(),ProgramId=program.Id,Revision=1,FundingSource=RewardFundingSource.Platform,
            FixedAwardRial=1000,GiftLifetimeDays=10,EffectiveFromUtc=stamp.AddDays(-1)};
        var gift=new GiftCredit {Id=Guid.NewGuid(),ProgramId=program.Id,PolicyId=price.Id,BeneficiaryId=purchase.CustomerId,
            EventKey="fixture:"+Guid.NewGuid().ToString("N"),FundingSource=RewardFundingSource.Platform,IssuedRial=1000,AvailableRial=1000,
            IssuedUtc=stamp.AddDays(-1),ExpiresUtc=stamp.AddDays(9)};
        target.AddRange(program,price,gift);await target.SaveChangesAsync();

        KafeDbContext V1()=>new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        await using var before=V1();
        decimal principal=(await new CustomerWalletReader(before).ReadAsync(purchase.CustomerId))!.BalanceRial;
        var requests=new[]{Guid.NewGuid(),Guid.NewGuid()};
        await using var a=Open();await using var b=Open();
        var results=await Task.WhenAll(new SyntheticGiftUseWriter(a,clock).UseAsync(purchase.CustomerId,purchase.PurchaseId,gift.Id,requests[0],800),
            new SyntheticGiftUseWriter(b,clock).UseAsync(purchase.CustomerId,purchase.PurchaseId,gift.Id,requests[1],800));
        Equal(1,results.Count(x=>x.Outcome==SyntheticGiftUseOutcome.Used));
        Equal(1,results.Count(x=>x.Outcome==SyntheticGiftUseOutcome.InsufficientGift));
        var index=Array.FindIndex(results,x=>x.Outcome==SyntheticGiftUseOutcome.Used);
        var used=results[index].MovementId!.Value;
        await using(var again=Open())
            Equal(SyntheticGiftUseOutcome.Replayed,(await new SyntheticGiftUseWriter(again,clock)
                .UseAsync(purchase.CustomerId,purchase.PurchaseId,gift.Id,requests[index],800)).Outcome);
        await using(var pending=Open())
            Equal(SyntheticGiftUseOutcome.AwaitPaymentStatus,(await new SyntheticGiftUseWriter(pending,clock).RestoreDeclinedAsync(used)).Outcome);
        var deadline=new Clock(purchase.ExpiresUtc);
        await using(var old=V1())Equal(HoldExpiryOutcome.Expired,await new HoldExpiryWriter(old,deadline).TryExpireAsync(purchase.BookingId));
        await using var refund1=Open();await using var refund2=Open();
        var returns=await Task.WhenAll(new SyntheticGiftUseWriter(refund1,deadline).RestoreDeclinedAsync(used),
            new SyntheticGiftUseWriter(refund2,deadline).RestoreDeclinedAsync(used));
        Equal(1,returns.Count(x=>x.Outcome==SyntheticGiftUseOutcome.Restored));
        Equal(1,returns.Count(x=>x.Outcome==SyntheticGiftUseOutcome.Replayed));
        Equal(1000L,(await target.Set<GiftCredit>().AsNoTracking().SingleAsync(g=>g.Id==gift.Id)).AvailableRial);
        await using var after=V1();
        Equal(principal,(await new CustomerWalletReader(after).ReadAsync(purchase.CustomerId))!.BalanceRial);
        Console.WriteLine("PASS: simultaneous gift attempts spent only the available balance; one compensating record restored a definitively declined gift debit, paid wallet unchanged.");
    }
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private sealed class Order
    {
        public Guid PurchaseId {get;set;} public Guid CustomerId {get;set;} public Guid BookingId {get;set;}
        public DateTimeOffset ExpiresUtc {get;set;}
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

