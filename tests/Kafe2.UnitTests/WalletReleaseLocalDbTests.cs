using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class WalletReleaseLocalDbTests
{
    [LocalDbFact]
    public async Task ExpiryFreesWalletCapacityWithoutCreatingMoneyMovement()
    {
        await using var seed=Phase02SqlFixture.Context();
        var data=await Phase02SqlFixture.AddOrderAsync(seed);
        var now=Phase02SqlFixture.Noon;
        var booking=(await seed.Bookings.FindAsync(data.Booking))!;
        booking.State=BookingState.Held;
        booking.HoldExpiresUtc=now.AddMinutes(-1);
        var payment=new PurchasePayment {Id=Guid.NewGuid(),PurchaseId=data.Purchase,RequestedById=data.Customer,
            RequestKey=Guid.NewGuid(),NominalRial=100_000,DiscountBasisPoints=1000,TotalRial=90_000,WalletRial=90_000,
            State=PaymentState.Created};
        var wallet=new LedgerAccount {Id=Guid.NewGuid(),CustomerId=data.Customer,Kind=LedgerAccountKind.CustomerWallet};
        var hold=new WalletHold {Id=Guid.NewGuid(),PaymentId=payment.Id,WalletAccountId=wallet.Id,
            AmountRial=90_000,ExpiresUtc=now.AddMinutes(-1)};
        seed.AddRange(wallet,payment,hold);
        await seed.SaveChangesAsync();

        var clock=new Phase02SqlFixture.FixedClock(now);
        await using var expire=Phase02SqlFixture.Context();
        Assert.Equal(HoldExpiryOutcome.Expired,await new HoldExpiryWriter(expire,clock).TryExpireAsync(data.Booking));
        await using var again=Phase02SqlFixture.Context();
        Assert.Equal(HoldExpiryOutcome.AlreadyExpired,await new HoldExpiryWriter(again,clock).TryExpireAsync(data.Booking));
        await using var read=Phase02SqlFixture.Context();
        var released=await read.Set<WalletHold>().SingleAsync(x=>x.Id==hold.Id);
        Assert.Equal(now,released.ReleasedUtc);
        Assert.Null(released.ResolutionDocumentId);
        Assert.False(await read.Set<LedgerDocument>().AnyAsync(x=>x.PurchaseId==data.Purchase));
        Assert.False(await read.Set<PaymentRefund>().AnyAsync(x=>x.PaymentId==payment.Id));
        Assert.Equal(PaymentState.Declined,(await read.Set<PurchasePayment>().FindAsync(payment.Id))!.State);
    }
}
