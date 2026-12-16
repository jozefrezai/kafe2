using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static class GiftExpiryProbe
{
    internal static async Task Run()
    {
        var factory=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>factory.CreateDbContext([]);
        await using var test=Open();
        var gift=await test.Set<GiftCredit>().AsNoTracking().Where(g=>g.AvailableRial>0&&g.ExpiresUtc!=null&&g.PurchaseId!=null)
            .OrderBy(x=>x.IssuedUtc).ThenBy(x=>x.Id).FirstAsync();
        var cutoff=gift.ExpiresUtc!.Value;
        await using(var first=Open())
            Equal(SyntheticGiftExpiryOutcome.NotDue,(await new SyntheticGiftExpiryWriter(first,new Clock(cutoff.AddTicks(-1))).ExpireAsync(gift.Id)).Outcome);
        await using var a=Open();await using var b=Open();
        var decisions=await Task.WhenAll(new SyntheticGiftExpiryWriter(a,new Clock(cutoff)).ExpireAsync(gift.Id),
            new SyntheticGiftExpiryWriter(b,new Clock(cutoff)).ExpireAsync(gift.Id));
        Equal(1,decisions.Count(x=>x.Outcome==SyntheticGiftExpiryOutcome.Expired));
        Equal(1,decisions.Count(x=>x.Outcome==SyntheticGiftExpiryOutcome.AlreadyExpired));
        Equal(gift.AvailableRial,decisions.Single(x=>x.Outcome==SyntheticGiftExpiryOutcome.Expired).Rial);
        var after=await test.Set<GiftCredit>().AsNoTracking().SingleAsync(g=>g.Id==gift.Id);
        Equal(0L,after.AvailableRial);
        Equal(gift.IssuedRial,after.IssuedRial);
        Equal(1,await test.Set<GiftCreditMovement>().CountAsync(m=>m.CreditId==gift.Id&&m.Kind==GiftMovementKind.Expire));
        Console.WriteLine("PASS: exact gift expiry boundary applied once under concurrent retries, original gift amount preserved.");
    }
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

