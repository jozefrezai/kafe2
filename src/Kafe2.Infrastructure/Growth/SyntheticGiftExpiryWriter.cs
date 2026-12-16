using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticGiftExpiryOutcome { Disabled, Missing, NotDue, NoAvailableGift, AlreadyExpired, Expired }
public sealed record SyntheticGiftExpiryResult(SyntheticGiftExpiryOutcome Outcome,long Rial=0);

/// <summary>Expiration of separately funded gifts in an isolated V2 database. Never reads or edits the paid wallet.</summary>
public sealed class SyntheticGiftExpiryWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    public async Task<SyntheticGiftExpiryResult> ExpireAsync(Guid creditId,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticGiftExpiryOutcome.Disabled);
        if(creditId==Guid.Empty)return new(SyntheticGiftExpiryOutcome.Missing);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh growth context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.GiftCredits WITH (UPDLOCK,HOLDLOCK) WHERE Id={creditId}
            """).SingleOrDefaultAsync(ct);
        if(locked!=creditId)return new(SyntheticGiftExpiryOutcome.Missing);
        var gift=await db.Set<GiftCredit>().SingleAsync(g=>g.Id==creditId,ct);
        var now=clock.GetUtcNow();
        if(gift.ExpiresUtc is not { } expires || now<expires)return new(SyntheticGiftExpiryOutcome.NotDue);
        var key=$"growth:v1:gift-expired:{creditId:N}";
        var former=await db.Set<GiftCreditMovement>().AsNoTracking().SingleOrDefaultAsync(e=>e.CreditId==creditId&&e.EventKey==key,ct);
        if(former is not null)return new(SyntheticGiftExpiryOutcome.AlreadyExpired,former.AmountRial);
        if(gift.AvailableRial<=0)return new(SyntheticGiftExpiryOutcome.NoAvailableGift);
        var remove=gift.AvailableRial;
        gift.AvailableRial=0;
        db.Add(new GiftCreditMovement {Id=Guid.NewGuid(),CreditId=creditId,EventKey=key,Kind=GiftMovementKind.Expire,
            AmountRial=remove,RecordedUtc=now});
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SyntheticGiftExpiryOutcome.Expired,remove);
    }

    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

