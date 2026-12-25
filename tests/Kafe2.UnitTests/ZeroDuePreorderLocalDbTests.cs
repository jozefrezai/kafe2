using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class ZeroDuePreorderLocalDbTests
{
    [LocalDbFact]
    public async Task FreePreordersAllocateFrozenBundleStockAtomicallyAndNeverDoubleAllocateReplay()
    {
        if(!OperatingSystem.IsWindows())throw new InvalidOperationException("Requires disposable Windows LocalDB.");
        var name="Kafe2_Test_Phase01_"+Guid.NewGuid().ToString("N")[..12];
        var connection=$@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;Connect Timeout=10";
        KafeDbContext Context()=>new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options);
        await using var seed=Context();Assert.False(await seed.Database.CanConnectAsync());
        try{
            await seed.Database.MigrateAsync();
            var data=await Phase02SqlFixture.AddOrderAsync(seed);
            var now=Phase02SqlFixture.Noon;var clock=new Phase02SqlFixture.FixedClock(now);
            var branch=(await seed.Branches.FindAsync(data.Branch))!;
            branch.BusinessReview=branch.OwnerAcceptance=branch.MapReview=ReviewState.Accepted;
            branch.Latitude=28.9m;branch.Longitude=50.8m;
            // Direct fixture approval is deliberate; normal manager publication remains gated.
            var offer=await seed.Set<BranchOffer>().SingleAsync(x=>x.BranchId==branch.Id);
            offer.OwnerApproval=offer.ManagerApproval=ReviewState.Accepted;offer.DiscountBasisPoints=10_000;offer.QuotaPerWindow=10;
            var seat=await seed.SeatResources.SingleAsync(x=>x.BranchId==branch.Id);
            var category=new MenuCategory{Id=Guid.NewGuid(),BranchId=branch.Id,Name="Synthetic preorder"};
            var main=new MenuItem{Id=Guid.NewGuid(),BranchId=branch.Id,CategoryId=category.Id,Kind=MenuItemKind.Bundle,Name="Bundle",IsActive=true};
            var part=new MenuItem{Id=Guid.NewGuid(),BranchId=branch.Id,CategoryId=category.Id,Kind=MenuItemKind.Product,Name="Component",IsActive=true};
            var bundle=new MenuVariant{Id=Guid.NewGuid(),BranchId=branch.Id,ItemId=main.Id,SizeName="Regular",StockOnHand=2};
            var component=new MenuVariant{Id=Guid.NewGuid(),BranchId=branch.Id,ItemId=part.Id,SizeName="Regular",StockOnHand=4};
            seed.AddRange(category,main,part,bundle,component,
                new MenuBundlePart{BranchId=branch.Id,BundleItemId=main.Id,VariantId=component.Id,Quantity=2},
                new MenuVariantPrice{Id=Guid.NewGuid(),VariantId=bundle.Id,PriceRial=100_000,EffectiveFromUtc=now.AddDays(-1)},
                new MenuVariantPrice{Id=Guid.NewGuid(),VariantId=component.Id,PriceRial=20_000,EffectiveFromUtc=now.AddDays(-1)},
                new OperatingHours{Id=Guid.NewGuid(),BranchId=branch.Id,Weekday=now.DayOfWeek,OpensAt=new(8,0),ClosesAt=new(23,0)});
            await seed.SaveChangesAsync();
            var bad=new CheckoutStartRequest(Guid.NewGuid(),branch.Id,offer.Id,seat.Id,now.AddHours(2),2,PurchaseKind.Preorder,
                0,[new CheckoutItem(bundle.Id,2),new CheckoutItem(component.Id,1)],0);
            await using var rejected=Context();
            Assert.Equal(CheckoutStartOutcome.CapacityUnavailable,(await new CheckoutStarter(rejected,clock)
                .ClaimZeroDuePreorderAsync(data.Other,bad)).Outcome);
            await using var afterBad=Context();
            Assert.Equal(4,(await afterBad.Set<MenuVariant>().AsNoTracking().SingleAsync(v=>v.Id==component.Id)).StockOnHand);
            Assert.Equal(2,(await afterBad.Set<MenuVariant>().AsNoTracking().SingleAsync(v=>v.Id==bundle.Id)).StockOnHand);
            Assert.False(await afterBad.Set<PurchasePayment>().AnyAsync(p=>p.RequestKey==bad.RequestKey));
            var req=bad with{RequestKey=Guid.NewGuid(),Items=[new CheckoutItem(bundle.Id,1),new CheckoutItem(component.Id,1)]};
            await using var paid=Context();
            Assert.Equal(CheckoutStartOutcome.OfferUnavailable,(await new CheckoutStarter(paid,clock).StartAsync(data.Other,req)).Outcome);
            await using var first=Context();var created=await new CheckoutStarter(first,clock).ClaimZeroDuePreorderAsync(data.Other,req);
            Assert.Equal(CheckoutStartOutcome.Started,created.Outcome);Assert.Equal(0,created.TotalRial);Assert.Equal(0,created.GatewayRial);
            await using var replay=Context();var repeated=await new CheckoutStarter(replay,clock).ClaimZeroDuePreorderAsync(data.Other,req);
            Assert.Equal(CheckoutStartOutcome.Replayed,repeated.Outcome);Assert.Equal(created.BookingId,repeated.BookingId);
            await using var verify=Context();
            Assert.Equal(1,(await verify.Set<MenuVariant>().AsNoTracking().SingleAsync(v=>v.Id==component.Id)).StockOnHand);
            Assert.Equal(1,(await verify.Set<MenuVariant>().AsNoTracking().SingleAsync(v=>v.Id==bundle.Id)).StockOnHand);
            var booking=await verify.Bookings.AsNoTracking().SingleAsync(b=>b.Id==created.BookingId);
            Assert.Equal(BookingState.Confirmed,booking.State);Assert.Null(booking.HoldExpiresUtc);
            var purchase=await verify.Set<Purchase>().AsNoTracking().SingleAsync(p=>p.BookingId==booking.Id);
            var payment=await verify.Set<PurchasePayment>().AsNoTracking().SingleAsync(p=>p.PurchaseId==purchase.Id);
            Assert.Equal(2,await verify.Set<PurchaseLine>().CountAsync(l=>l.PurchaseId==purchase.Id));
            Assert.True(await InitialCheckoutEvidence.IsConfirmedAsync(verify,purchase,payment));
            Assert.False(await verify.Set<LedgerDocument>().AnyAsync(d=>d.PurchaseId==purchase.Id));
            Assert.False(await verify.Set<WalletHold>().AnyAsync(h=>h.PaymentId==payment.Id));
            Assert.False(await verify.Set<GatewayAttempt>().AnyAsync(g=>g.PaymentId==payment.Id));
            var move=new RescheduleRequest(Guid.NewGuid(),booking.Id,booking.StartsUtc,now.AddHours(3),seat.Id);
            await using var moveDb=Context();var moved=await new BookingRescheduleWriter(moveDb,clock).MoveAsync(data.Other,move);
            Assert.Equal(RescheduleOutcome.Moved,moved.Outcome);Assert.Equal(0,moved.DifferenceRial);
            await using var movedAgain=Context();
            Assert.Equal(RescheduleOutcome.Replayed,(await new BookingRescheduleWriter(movedAgain,clock).MoveAsync(data.Other,move)).Outcome);
            await using var afterMove=Context();
            Assert.Equal(move.NewStartUtc,(await afterMove.Bookings.AsNoTracking().SingleAsync(b=>b.Id==booking.Id)).StartsUtc);
            Assert.Equal(1,(await afterMove.Set<MenuVariant>().AsNoTracking().SingleAsync(v=>v.Id==component.Id)).StockOnHand);
            Assert.Equal(1,await afterMove.Set<PurchasePayment>().CountAsync(p=>p.PurchaseId==purchase.Id));
            Assert.False(await afterMove.Set<LedgerDocument>().AnyAsync(d=>d.PurchaseId==purchase.Id));
            Assert.Equal(0,await afterMove.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM dbo.RescheduleFinancialQuotes WHERE PurchaseId={purchase.Id}
                """).SingleAsync());

        }
        finally{await seed.Database.EnsureDeletedAsync();}
    }
}
