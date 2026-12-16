using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

internal static class Phase08ExactRewardsProbe
{
    internal static async Task Run(Guid marketer, Guid cancelledBooking, Guid[] invoices)
    {
        if(marketer==Guid.Empty||invoices.Length!=3||invoices.Distinct().Count()!=3)
            throw new InvalidOperationException("Three distinct fixture invoices required.");
        var factory=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Growth()=>factory.CreateDbContext([]);
        await using var target=Growth();
        KafeDbContext Core()=>new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        var sales=new List<Sale>();
        foreach(var invoice in invoices)
        {
            await using var v1=Core();
            var settled=await v1.Set<PurchaseInvoice>().AsNoTracking().SingleAsync(i=>i.Id==invoice);
            if(settled.FinalizedAtUtc==null)throw new InvalidOperationException("Fixture invoice was not accepted.");
            var close=await new OrderFinalizationWriter(v1,new Clock(settled.FinalizedAtUtc.Value.AddMinutes(2))).PostFinalInvoiceAsync(invoice);
            Equal(OrderClosingOutcome.Posted,close.Outcome);
            var document=close.DocumentId??throw new InvalidOperationException("Missing document");
            var eventKey=$"order-finance-closed:{invoice:N}";
            var evt=await v1.Set<OutboxEvent>().AsNoTracking().SingleAsync(e=>e.EventKey==eventKey);
            var purchase=await v1.Set<Purchase>().AsNoTracking().SingleAsync(p=>p.Id==settled.PurchaseId);
            var lines=await (from line in v1.Set<LedgerEntry>().AsNoTracking()
                             join account in v1.Set<LedgerAccount>() on line.AccountId equals account.Id
                             where line.DocumentId==document
                             select new {line.AmountRial,line.Side,account.Kind}).ToListAsync();
            Equal(lines.Where(x=>x.Side==EntrySide.Debit).Sum(x=>x.AmountRial),lines.Where(x=>x.Side==EntrySide.Credit).Sum(x=>x.AmountRial));
            sales.Add(new(evt.Id,document,purchase.Id,purchase.BranchId,purchase.PayerId,evt.OccurredUtc,
                lines.Where(x=>x.Side==EntrySide.Credit&&x.Kind==LedgerAccountKind.PlatformRevenue).Sum(x=>x.AmountRial),
                lines.Where(x=>x.Side==EntrySide.Credit&&x.Kind is LedgerAccountKind.PlatformRevenue or LedgerAccountKind.BranchPayable).Sum(x=>x.AmountRial)));
        }
        var a=sales[0];var b=sales[1];var c=sales[2];
        Equal(640_000L,a.Site); Equal(640_000L,b.Site); Equal(10_000_000L,c.Net);
        Equal(a.Branch,b.Branch); Equal(a.Branch,c.Branch);
        if(a.At>=b.At||b.At>=c.At||sales.Any(x=>x.Buyer==marketer))
            throw new InvalidOperationException("Fixture dates or actors invalid.");
        var mp=Program(RewardProgramKind.Marketer);
        var gp=Program(RewardProgramKind.GlobalClub);
        var period=new MarketerRewardPeriod {Id=Guid.NewGuid(),ProgramId=mp.Id,BranchId=a.Branch,MarketerId=marketer,Revision=1,
            FirstSaleAwardRial=1,CommissionShareBasisPoints=1000,EffectiveFromUtc=a.At.AddMinutes(-1),EffectiveUntilUtc=c.At};
        var terms=new RewardPolicyVersion {Id=Guid.NewGuid(),ProgramId=gp.Id,Revision=1,FundingSource=RewardFundingSource.Platform,
            AwardBasisPoints=200,MinimumOrderRial=10_000_000,GiftLifetimeDays=10,EffectiveFromUtc=a.At.AddMinutes(-1)};
        target.AddRange(mp,gp,period,terms);
        await target.SaveChangesAsync();

        Equal(SyntheticMarketerOutcome.Disabled,(await Mark(a.Event)).Outcome);
        Equal(ClubGrantOutcome.Disabled,(await Gift(c.Event)).Outcome);
        foreach(var feature in new[]{GrowthFeature.MarketerRewards,GrowthFeature.GlobalRewards})
        {
            var flag=await target.FeatureActivations.SingleAsync(x=>x.Feature==feature);
            flag.Enabled=true; flag.Revision++; flag.ChangedUtc=a.At.AddMinutes(-1); flag.ChangedByUserId=marketer;
        }
        await target.SaveChangesAsync();
        var race=await Task.WhenAll(Mark(a.Event),Mark(a.Event));
        Equal(1,race.Count(x=>x.Outcome==SyntheticMarketerOutcome.Granted && x.FirstSaleRial==1 && x.ContinuingRial==64_000));
        Equal(1,race.Count(x=>x.Outcome==SyntheticMarketerOutcome.Replayed && x.ContinuingRial==64_000));
        var repeat=await Mark(b.Event);
        Equal(new SyntheticMarketerResult(SyntheticMarketerOutcome.Granted,0,64_000),repeat);
        Equal(SyntheticMarketerOutcome.Ineligible,(await Mark(c.Event)).Outcome);
        var events=await target.Set<MarketerRewardEvent>().AsNoTracking().Where(x=>x.PeriodId==period.Id).ToListAsync();
        Equal(3,events.Count);
        Equal(2,events.Count(x=>x.AwardKind==MarketerAwardKind.CommissionShare&&x.GrantedRial==64_000&&(x.PurchaseId==a.Purchase||x.PurchaseId==b.Purchase)));
        Equal(1,events.Count(x=>x.AwardKind==MarketerAwardKind.FirstSale&&x.PurchaseId==a.Purchase));
        Equal(0,events.Count(x=>x.PurchaseId==c.Purchase));

        Equal(ClubGrantOutcome.Ineligible,(await Gift(b.Event)).Outcome);
        var awards=await Task.WhenAll(Gift(c.Event),Gift(c.Event));
        Equal(1,awards.Count(x=>x.Outcome==ClubGrantOutcome.Granted && x.Rial==200_000));
        Equal(1,awards.Count(x=>x.Outcome==ClubGrantOutcome.AlreadyGranted && x.Rial==200_000));
        var gift=await target.Set<GiftCredit>().AsNoTracking().SingleAsync(x=>x.ProgramId==gp.Id);
        Equal(c.Purchase,gift.PurchaseId??Guid.Empty); Equal(c.Buyer,gift.BeneficiaryId);
        Equal(RewardFundingSource.Platform,gift.FundingSource); Equal(200_000L,gift.IssuedRial);
        await Phase08RefundAndCpaProbe.Correct(gift,c.Document,c.At.AddHours(1));
        var expiry=gift.ExpiresUtc??throw new InvalidOperationException("Expiry missing");
        Equal(SyntheticGiftExpiryOutcome.NotDue,(await Expire(expiry.AddTicks(-1))).Outcome);
        var exp=await Task.WhenAll(Expire(expiry),Expire(expiry));
        Equal(1,exp.Count(x=>x.Outcome==SyntheticGiftExpiryOutcome.Expired&&x.Rial==100_000));
        Equal(1,exp.Count(x=>x.Outcome==SyntheticGiftExpiryOutcome.AlreadyExpired));
        var after=await target.Set<GiftCredit>().AsNoTracking().SingleAsync(x=>x.Id==gift.Id);
        Equal(200_000L,after.IssuedRial); Equal(0L,after.AvailableRial);
        Equal(1,await target.Set<GiftCreditMovement>().CountAsync(x=>x.CreditId==gift.Id&&x.Kind==GiftMovementKind.Expire));

        await using var v1after=Core();
        var ids=sales.Select(s=>s.Document).ToArray();
        Equal(3,await v1after.Set<LedgerDocument>().CountAsync(x=>ids.Contains(x.Id)));
        Console.WriteLine("PASS: core accepted invoices closed to balanced documents; every 640000 rial original site share produced exactly one 64000 rial recurring marketer award. No duplicate acquisition award and no reward exactly at cutoff.");
        Console.WriteLine("PASS: qualifying 10000000 rial net sale granted 200000 rial once from platform funding, expired once, and preserved the original issued amount.");
        await Phase08RefundAndCpaProbe.Advertise(cancelledBooking,a.Event,a.Purchase,a.Branch,a.At,marketer);
        RewardProgram Program(RewardProgramKind kind)=>new(){Id=Guid.NewGuid(),Code="p08-"+Guid.NewGuid().ToString("N"),Kind=kind,Enabled=true};
        async Task<SyntheticMarketerResult> Mark(Guid e){await using var w=Growth();return await new SyntheticMarketerAwardWriter(w).ApplyAsync(e,period.Id);}
        async Task<ClubGrantResult> Gift(Guid e){await using var w=Growth();return await new SyntheticGlobalClubGrantWriter(w).ApplyAsync(e,gp.Id);}
        async Task<SyntheticGiftExpiryResult> Expire(DateTimeOffset t){await using var w=Growth();return await new SyntheticGiftExpiryWriter(w,new Clock(t)).ExpireAsync(gift.Id);}
    }
    private sealed record Sale(Guid Event,Guid Document,Guid Purchase,Guid Branch,Guid Buyer,DateTimeOffset At,long Site,long Net);
    private sealed class Clock(DateTimeOffset t):TimeProvider {public override DateTimeOffset GetUtcNow()=>t;}
    private static void Equal<T>(T was,T actual){if(!EqualityComparer<T>.Default.Equals(was,actual))throw new InvalidOperationException($"Expected {was}; got {actual}");}
}
