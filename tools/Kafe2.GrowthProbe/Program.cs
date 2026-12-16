using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

if(args.Length==1&&args[0]=="--verify-coupon"){await CouponProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-report"){await ReportProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-expiry"){await GiftExpiryProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-ads"){await AdvertisingProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-branch"){await BranchClubProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-notice"){await NoticeProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-referral"){await ReferralProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-content"){await ContentProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-service"){await VenueServiceProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-festival"){await FestivalProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-marketer"){await MarketerProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-gift-use"){await GiftUseProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-birthday"){await BirthdayProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-support"){await SupportProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-exports"){await ExportProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-risk"){await RiskProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-scheduled-report"){await ScheduledReportProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-cpa"){await AttributedAdsProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-coupon-capture"){await CouponCaptureProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-city"){await CityDiscoveryProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-gift-correction"){await GiftCorrectionProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-marketer-recruit"){await MarketerRecruitProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-milestone"){await BranchClubProbe.Run(true);return;}
if(args.Length==1&&args[0]=="--verify-help-media"){await PublishedHelpProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-owner-club"){await OwnerClubProbe.Run();return;}
if(args.Length==1&&args[0]=="--verify-audience"){await AudienceProbe.Run();return;}
if(args.Length!=1||args[0]!="--verify-global")throw new InvalidOperationException("Run the isolated global club acceptance probe.");
var factory=new KafeGrowthDesignFactory();
KafeGrowthDbContext Open()=>factory.CreateDbContext([]);
await using var setup=Open();
var choice=await setup.Database.SqlQueryRaw<SelectedSale>("""
    SELECT TOP(1) e.Id AS EventId, e.OccurredUtc AS ClosedUtc, p.Id AS PurchaseId, p.PayerId AS BuyerId,
           l.AmountRial AS ShareRial
    FROM dbo.OutboxEvents e
    JOIN dbo.LedgerDocuments d ON d.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.DocumentId'))
    JOIN dbo.Purchases p ON p.Id=d.PurchaseId
    JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id AND l.Side=2
    JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind=6
    WHERE e.ContractName='order-finance-closed' AND e.ContractVersion=1 AND l.AmountRial>0
    AND NOT EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
    AND NOT EXISTS(SELECT 1 FROM v2.GiftCredits g WHERE g.PurchaseId=p.Id)
    ORDER BY e.OccurredUtc, e.Id
    """).ToListAsync();
var sale=choice.Single();
var program=Guid.NewGuid();
var other=Guid.NewGuid();
setup.AddRange(Program(program),Program(other),Policy(program,sale.ShareRial),Policy(other,1));
await setup.SaveChangesAsync();

await using(var before=Open())
    Equal(ClubGrantOutcome.Disabled,(await new SyntheticGlobalClubGrantWriter(before).ApplyAsync(sale.EventId,program)).Outcome);
await SetFlag(true,sale.ClosedUtc.AddMinutes(1));
await using(var old=Open())
    Equal(ClubGrantOutcome.Ineligible,(await new SyntheticGlobalClubGrantWriter(old).ApplyAsync(sale.EventId,program)).Outcome);
if(await setup.Set<GiftCredit>().AnyAsync(g=>g.PurchaseId==sale.PurchaseId))throw new InvalidOperationException("Ineligible event granted a gift.");
await SetFlag(true,sale.ClosedUtc);
await using var one=Open();
await using var two=Open();
var outputs=await Task.WhenAll(new SyntheticGlobalClubGrantWriter(one).ApplyAsync(sale.EventId,program),
    new SyntheticGlobalClubGrantWriter(two).ApplyAsync(sale.EventId,program));
Equal(1,outputs.Count(r=>r.Outcome==ClubGrantOutcome.Granted));
Equal(1,outputs.Count(r=>r.Outcome==ClubGrantOutcome.AlreadyGranted));
var gift=await setup.Set<GiftCredit>().AsNoTracking().SingleAsync(g=>g.PurchaseId==sale.PurchaseId);
Equal(sale.BuyerId,gift.BeneficiaryId);
Equal(sale.ShareRial,gift.IssuedRial);
Equal(gift.IssuedRial,gift.AvailableRial);
Equal(sale.ClosedUtc.AddDays(10),gift.ExpiresUtc!.Value);
await using(var capped=Open())
    Equal(ClubGrantOutcome.InsufficientFunding,(await new SyntheticGlobalClubGrantWriter(capped).ApplyAsync(sale.EventId,other)).Outcome);
await SetFlag(false,sale.ClosedUtc.AddMinutes(2));
await using(var preserved=Open())
    Equal(ClubGrantOutcome.AlreadyGranted,(await new SyntheticGlobalClubGrantWriter(preserved).ApplyAsync(sale.EventId,program)).Outcome);
Console.WriteLine("PASS: confirmed local sale grant posted once, replay retained it; no retroactive or unfunded gift, and disabled programs are inert.");

RewardProgram Program(Guid id)=>new() {Id=id,Code="qa-"+id.ToString("N"),Kind=RewardProgramKind.GlobalClub,Enabled=true};
RewardPolicyVersion Policy(Guid id,long amount)=>new()
{
    Id=Guid.NewGuid(),ProgramId=id,Revision=1,FundingSource=RewardFundingSource.Platform,
    FixedAwardRial=amount,MinimumOrderRial=0,GiftLifetimeDays=10,EffectiveFromUtc=sale.ClosedUtc.AddDays(-1)
};
async Task SetFlag(bool enabled,DateTimeOffset time)
{
    await using var db=Open();
    var flag=await db.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.GlobalRewards);
    flag.Enabled=enabled;
    flag.Revision++;
    flag.ChangedUtc=time;
    flag.ChangedByUserId=sale.BuyerId; // disposable fixture only; the worker never grants administration permissions
    await db.SaveChangesAsync();
}
static void Equal<T>(T expected,T actual)
{
    if(!EqualityComparer<T>.Default.Equals(expected,actual))
        throw new InvalidOperationException($"Assertion expected {expected} but got {actual}.");
}

internal sealed class SelectedSale
{
    public Guid EventId {get;set;}
    public DateTimeOffset ClosedUtc {get;set;}
    public Guid PurchaseId {get;set;}
    public Guid BuyerId {get;set;}
    public long ShareRial {get;set;}
}

