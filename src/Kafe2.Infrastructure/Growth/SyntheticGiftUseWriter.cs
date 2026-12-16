using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticGiftUseOutcome { Disabled, Missing, Forbidden, Ineligible, InsufficientGift, AwaitPaymentStatus, Used, Restored, Replayed }
public sealed record SyntheticGiftUseResult(SyntheticGiftUseOutcome Outcome,Guid? MovementId=null,long Rial=0);

/// <summary>Local-only spending of promo credit. Paid wallet and gateway values are never written here.</summary>
public sealed class SyntheticGiftUseWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    private sealed class Checkout
    {
        public Guid BuyerId { get; set; }
        public Guid BranchId { get; set; }
        public int State { get; set; }
        public DateTimeOffset? HoldExpiresUtc { get; set; }
        public long PayableRial { get; set; }
    }

    public async Task<SyntheticGiftUseResult> UseAsync(Guid authenticatedCustomer,Guid purchaseId,Guid giftId,Guid requestId,
        long requestedRial,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticGiftUseOutcome.Disabled);
        if(new[]{authenticatedCustomer,purchaseId,giftId,requestId}.Any(g=>g==Guid.Empty)||requestedRial<=0)
            return new(SyntheticGiftUseOutcome.Ineligible);
        EnsureFresh();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var order=await db.Database.SqlQuery<Checkout>($"""
            SELECT p.PayerId AS BuyerId,p.BranchId,b.State,b.HoldExpiresUtc,p.PayableRial FROM dbo.Purchases p WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.Bookings b ON b.Id=p.BookingId WHERE p.Id={purchaseId}
            """).SingleOrDefaultAsync(ct);
        if(order is null||!await LockGift(giftId,ct))return new(SyntheticGiftUseOutcome.Missing);
        var gift=await db.Set<GiftCredit>().SingleAsync(x=>x.Id==giftId,ct);
        if(order.BuyerId!=authenticatedCustomer||gift.BeneficiaryId!=authenticatedCustomer)return new(SyntheticGiftUseOutcome.Forbidden);
        var program=await db.Set<RewardProgram>().AsNoTracking().SingleAsync(p=>p.Id==gift.ProgramId,ct);
        if(program.BranchId is { } branch&&branch!=order.BranchId)return new(SyntheticGiftUseOutcome.Forbidden);
        var key=$"growth:v1:gift-use:{requestId:N}";
        var former=await db.Set<GiftCreditMovement>().AsNoTracking().SingleOrDefaultAsync(m=>m.CreditId==giftId&&m.EventKey==key,ct);
        if(former is not null)return former.PurchaseId==purchaseId&&former.AmountRial==requestedRial
            ?new(SyntheticGiftUseOutcome.Replayed,former.Id,former.AmountRial):new(SyntheticGiftUseOutcome.Ineligible);
        var now=clock.GetUtcNow();
        if(order.State!=(int)BookingState.Held||order.HoldExpiresUtc is not { } expiration||expiration<=now||
           gift.ExpiresUtc is { } expires&&expires<=now||gift.IssuedUtc>now||requestedRial>order.PayableRial)
            return new(SyntheticGiftUseOutcome.Ineligible);
        var intake=await db.Set<GiftCreditMovement>().AsNoTracking().Where(m=>m.PurchaseId==purchaseId&&
            (m.Kind==GiftMovementKind.Use||m.Kind==GiftMovementKind.Restore))
            .Select(m=>m.Kind==GiftMovementKind.Use?(decimal)m.AmountRial:-(decimal)m.AmountRial).SumAsync(ct);
        if(intake+requestedRial>order.PayableRial)return new(SyntheticGiftUseOutcome.Ineligible);
        if(gift.AvailableRial<requestedRial)return new(SyntheticGiftUseOutcome.InsufficientGift);
        gift.AvailableRial-=requestedRial;
        var movement=new GiftCreditMovement {Id=Guid.NewGuid(),CreditId=giftId,PurchaseId=purchaseId,
            EventKey=key,Kind=GiftMovementKind.Use,AmountRial=requestedRial,RecordedUtc=now};
        db.Add(movement);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SyntheticGiftUseOutcome.Used,movement.Id,movement.AmountRial);
    }

    public async Task<SyntheticGiftUseResult> RestoreDeclinedAsync(Guid usedMovementId,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticGiftUseOutcome.Disabled);
        if(usedMovementId==Guid.Empty)return new(SyntheticGiftUseOutcome.Missing);
        EnsureFresh();
        var use=await db.Set<GiftCreditMovement>().AsNoTracking().SingleOrDefaultAsync(m=>m.Id==usedMovementId&&m.Kind==GiftMovementKind.Use,ct);
        if(use?.PurchaseId is not { } purchaseId)return new(SyntheticGiftUseOutcome.Missing);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var p=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Purchases WITH (UPDLOCK,HOLDLOCK) WHERE Id={purchaseId}
            """).SingleOrDefaultAsync(ct);
        if(p!=purchaseId||!await LockGift(use.CreditId,ct))return new(SyntheticGiftUseOutcome.Missing);
        var seen=await db.Set<GiftCreditMovement>().AsNoTracking().SingleOrDefaultAsync(m=>m.CreditId==use.CreditId&&m.ReversesId==usedMovementId,ct);
        if(seen is not null)return new(SyntheticGiftUseOutcome.Replayed,seen.Id,seen.AmountRial);
        var declined=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.PurchasePayments f WHERE f.PurchaseId={purchaseId})
              AND NOT EXISTS(SELECT 1 FROM dbo.PurchasePayments f WHERE f.PurchaseId={purchaseId} AND f.State<>{(int)PaymentState.Declined})
              AND NOT EXISTS(SELECT 1 FROM dbo.GatewayAttempts a JOIN dbo.PurchasePayments f ON f.Id=a.PaymentId
                  WHERE f.PurchaseId={purchaseId} AND a.State<>{(int)PaymentState.Declined}) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);
        if(declined!=1)return new(SyntheticGiftUseOutcome.AwaitPaymentStatus);
        var gift=await db.Set<GiftCredit>().SingleAsync(g=>g.Id==use.CreditId,ct);
        var now=clock.GetUtcNow();
        if(gift.ExpiresUtc is { } expires&&expires<=now||gift.AvailableRial>gift.IssuedRial-use.AmountRial)
            return new(SyntheticGiftUseOutcome.Ineligible);
        gift.AvailableRial=checked(gift.AvailableRial+use.AmountRial);
        var m=new GiftCreditMovement {Id=Guid.NewGuid(),CreditId=gift.Id,PurchaseId=purchaseId,ReversesId=usedMovementId,
            EventKey=$"growth:v1:gift-use-reversed:{usedMovementId:N}",Kind=GiftMovementKind.Restore,AmountRial=use.AmountRial,RecordedUtc=now};
        db.Add(m);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SyntheticGiftUseOutcome.Restored,m.Id,m.AmountRial);
    }

    private async Task<bool> LockGift(Guid gift,CancellationToken ct)=>
        (await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.GiftCredits WITH (UPDLOCK,HOLDLOCK) WHERE Id={gift}
            """).SingleOrDefaultAsync(ct))==gift;
    private void EnsureFresh()
    {
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
    }
    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

