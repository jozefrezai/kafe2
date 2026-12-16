using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class ReferralProbe
{
    internal static async Task Run()
    {
        var factory=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>factory.CreateDbContext([]);
        await using var db=Open();
        var later=(await db.Database.SqlQueryRaw<Sale>("""
            SELECT TOP(1) e.Id AS EventId,e.OccurredUtc AS ClosedUtc,p.Id AS PurchaseId,d.Id AS DocumentId,
                p.PayerId AS BuyerId,l.AmountRial AS ShareRial
            FROM dbo.OutboxEvents e JOIN dbo.LedgerDocuments d ON d.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.DocumentId'))
            JOIN dbo.Purchases p ON p.Id=d.PurchaseId
            JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id AND l.Side=2
            JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind=6
            WHERE e.ContractName='order-finance-closed' AND l.AmountRial>=3
             AND NOT EXISTS(SELECT 1 FROM v2.ReferralAttributions x WHERE x.RecipientId=p.PayerId)
             AND NOT EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
            ORDER BY e.OccurredUtc,e.Id
            """).ToListAsync()).Single();
        var earlierAt=later.ClosedUtc.AddMinutes(-1);
        await using var v1=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer(db.Database.GetConnectionString()).Options);
        var original=await v1.Set<Purchase>().AsNoTracking().SingleAsync(p=>p.Id==later.PurchaseId);
        var oldBooking=await v1.Bookings.AsNoTracking().SingleAsync(b=>b.Id==original.BookingId);
        var oldLines=await v1.Set<LedgerEntry>().AsNoTracking().Where(l=>l.DocumentId==later.DocumentId).ToListAsync();
        var firstBooking=new Booking {Id=Guid.NewGuid(),CustomerId=later.BuyerId,BranchId=original.BranchId,SeatResourceId=oldBooking.SeatResourceId,
            PartySize=oldBooking.PartySize,StartsUtc=oldBooking.StartsUtc.AddDays(-1),VisitEndsUtc=oldBooking.VisitEndsUtc.AddDays(-1),
            BlocksUntilUtc=oldBooking.BlocksUntilUtc.AddDays(-1),State=BookingState.Arrived};
        var first=new Purchase {Id=Guid.NewGuid(),BookingId=firstBooking.Id,BranchId=original.BranchId,PayerId=later.BuyerId,
            OfferId=original.OfferId,CommissionScheduleId=original.CommissionScheduleId,Kind=original.Kind,
            NominalRial=original.NominalRial,PayableRial=original.PayableRial,DiscountBasisPoints=original.DiscountBasisPoints,
            PolicySnapshotJson=original.PolicySnapshotJson,PurchasedUtc=original.PurchasedUtc.AddDays(-1)};
        var invoice=new PurchaseInvoice {Id=Guid.NewGuid(),PurchaseId=first.Id,IssuedById=later.BuyerId,Revision=1,State=InvoiceState.Accepted,
            NominalRial=first.NominalRial,IssuedUtc=earlierAt.AddMinutes(-2),AutoAcceptAtUtc=earlierAt.AddHours(12),FinalizedAtUtc=earlierAt};
        var document=new LedgerDocument {Id=Guid.NewGuid(),PurchaseId=first.Id,CreatedUtc=earlierAt,EventKey=$"invoice:close:{invoice.Id:N}"};
        var earlier=new OutboxEvent {Id=Guid.NewGuid(),EventKey=$"order-finance-closed:{invoice.Id:N}",ContractName="order-finance-closed",
            ContractVersion=1,OccurredUtc=earlierAt,PayloadJson=JsonSerializer.Serialize(new{PurchaseId=first.Id,InvoiceId=invoice.Id,DocumentId=document.Id})};
        // Explicit synthetic history on the disposable clone before running the use case.
        v1.AddRange(firstBooking,first,invoice,document,earlier);
        v1.AddRange(oldLines.Select(l=>new LedgerEntry {DocumentId=document.Id,LineNumber=l.LineNumber,AccountId=l.AccountId,Side=l.Side,AmountRial=l.AmountRial}));
        await v1.SaveChangesAsync();
        var before=await v1.Set<LedgerDocument>().CountAsync();

        var inviter=await v1.Users.Where(u=>u.Id!=later.BuyerId).OrderBy(u=>u.Id).Select(x=>x.Id).FirstAsync();
        Guid AddProgram()
        {
            var id=Guid.NewGuid();
            db.Add(new RewardProgram {Id=id,Code="qa-"+id.ToString("N"),Kind=RewardProgramKind.Referral,Enabled=true});
            return id;
        }
        var canonical=AddProgram();
        var sender=AddProgram();
        var recipient=AddProgram();
        var code=new ReferralCode {Id=Guid.NewGuid(),ProgramId=canonical,ReferrerId=inviter,
            Code=Guid.NewGuid().ToString("N"),LinkTokenDigest=Guid.NewGuid().ToString("N")+Guid.NewGuid().ToString("N"),
            CreatedUtc=earlierAt.AddHours(-2)};
        db.AddRange(code,new ReferralAttribution {Id=Guid.NewGuid(),ProgramId=canonical,CodeId=code.Id,ReferrerId=inviter,
            RecipientId=later.BuyerId,Channel=ReferralChannel.Link,AttributedUtc=earlierAt.AddHours(-1)},
            new RewardPolicyVersion {Id=Guid.NewGuid(),ProgramId=sender,Revision=1,FundingSource=RewardFundingSource.Platform,
                FixedAwardRial=1,GiftLifetimeDays=10,EffectiveFromUtc=earlierAt.AddDays(-1)},
            new RewardPolicyVersion {Id=Guid.NewGuid(),ProgramId=recipient,Revision=1,FundingSource=RewardFundingSource.Platform,
                FixedAwardRial=2,GiftLifetimeDays=10,EffectiveFromUtc=earlierAt.AddDays(-1)});
        var flag=await db.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.Referrals);
        flag.Enabled=true;flag.Revision++;flag.ChangedUtc=earlierAt.AddHours(-1);flag.ChangedByUserId=inviter;
        await db.SaveChangesAsync();
        await using(var b=Open())
            Equal(SyntheticReferralOutcome.EarlierPurchase,(await new SyntheticReferralAwardWriter(b)
                .ApplyAsync(later.EventId,canonical,sender,recipient)).Outcome);
        await using var one=Open();await using var two=Open();
        var decisions=await Task.WhenAll(new SyntheticReferralAwardWriter(one).ApplyAsync(earlier.Id,canonical,sender,recipient),
            new SyntheticReferralAwardWriter(two).ApplyAsync(earlier.Id,canonical,sender,recipient));
        Equal(1,decisions.Count(x=>x.Outcome==SyntheticReferralOutcome.Granted));
        Equal(1,decisions.Count(x=>x.Outcome==SyntheticReferralOutcome.Replayed));
        Equal(1L,decisions.Single(x=>x.Outcome==SyntheticReferralOutcome.Granted).ReferrerRial);
        Equal(2L,decisions.Single(x=>x.Outcome==SyntheticReferralOutcome.Granted).RecipientRial);

        await using(var againLater=Open())
            Equal(SyntheticReferralOutcome.EarlierPurchase,(await new SyntheticReferralAwardWriter(againLater)
                .ApplyAsync(later.EventId,canonical,sender,recipient)).Outcome);

        Equal(2,await db.Set<GiftCredit>().CountAsync(x=>x.PurchaseId==first.Id));
        Equal(first.Id,(await db.Set<ReferralAttribution>().AsNoTracking().SingleAsync(x=>x.ProgramId==canonical)).FirstQualifyingPurchaseId!.Value);
        Equal(before,await v1.Set<LedgerDocument>().CountAsync());
        flag.Enabled=false;flag.Revision++;flag.ChangedUtc=later.ClosedUtc.AddMinutes(1);await db.SaveChangesAsync();
        Console.WriteLine("PASS: later purchase refused before and after attribution; concurrent replay posted one independent gift per beneficiary, from a closed synthetic sale only.");
    }

    private sealed class Sale
    {
        public Guid EventId {get;set;} public DateTimeOffset ClosedUtc {get;set;} public Guid PurchaseId {get;set;}
        public Guid DocumentId {get;set;} public Guid BuyerId {get;set;} public long ShareRial {get;set;}
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

