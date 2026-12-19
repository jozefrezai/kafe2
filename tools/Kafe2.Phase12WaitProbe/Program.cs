using Kafe2.Application.Finance;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;

if (args.Length is <1 or >2 || (args.Length==2 && args[1] is not ("--finance" or "--reward" or "--restore-proof")) || args[0] != Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB"))
    throw new InvalidOperationException("Run the isolated restore harness.");
await using var db = new KafeRestaurantWebDesignFactory().CreateDbContext([]);
var options = new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(db.Database.GetConnectionString()).Options;
await using var core = new KafeDbContext(options);
await db.Database.MigrateAsync();
if (args.Length==2) { if(args[1]=="--finance") await FinancialScenario.Run(db,core); else await RewardRecoveryScenario.Run(db,core,args[1]=="--restore-proof"); return; }
var restaurant = (await db.Database.SqlQueryRaw<Guid>("SELECT b.Id AS [Value] FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=2").ToListAsync()).Single();
var cafe = (await db.Database.SqlQueryRaw<Guid>("SELECT b.Id AS [Value] FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=1").ToListAsync()).Single();
var branch = (await core.Branches.FindAsync(restaurant))!;
branch.BusinessReview = branch.OwnerAcceptance = branch.MapReview = ReviewState.Accepted;
branch.Latitude=28.9m; branch.Longitude=50.8m;
var offer = await core.Set<BranchOffer>().SingleAsync(x=>x.BranchId==restaurant);
offer.OwnerApproval=offer.ManagerApproval=ReviewState.Accepted;
offer.LastLocalDate=new DateOnly(2026,12,16); offer.QuotaPerWindow=20;
var day = DayOfWeek.Tuesday;
if (!await core.Set<OperatingHours>().AnyAsync(x=>x.BranchId==restaurant && x.Weekday==day))
    core.Add(new OperatingHours{Id=Guid.NewGuid(), BranchId=restaurant, Weekday=day, OpensAt=new(8,0), ClosesAt=new(22,0)});
var small = await core.SeatResources.SingleAsync(s=>s.BranchId==restaurant);
small.Seats=small.OnlineSeats=2;
var large = new SeatResource { Id=Guid.NewGuid(),BranchId=restaurant,Label="P12 table 4",Seats=4,OnlineSeats=4,
    DefaultVisitMinutes=small.DefaultVisitMinutes,CleanupMinutes=small.CleanupMinutes,MinimumKind=small.MinimumKind,MinimumRial=small.MinimumRial };
core.Add(large);
var ids = Enumerable.Range(0,4).Select(_=>Guid.NewGuid()).ToArray();
core.AddRange(ids.Select(id=>new KafeUser {Id=id,UserName="phase12-"+id.ToString("N")}));
core.Add(new LedgerAccount{Id=Guid.NewGuid(),CustomerId=ids[1],Kind=LedgerAccountKind.CustomerWallet});
await core.SaveChangesAsync();

var clock = new Frozen(DateTimeOffset.Parse("2026-12-15T07:01:00Z"));
var after = new Frozen(clock.GetUtcNow().AddMinutes(6));
var slot = DateTimeOffset.Parse("2026-12-15T14:00:00Z");
var queue = new RestaurantWaitRegistrationWriter(db,clock,new(10,7,180));
var entry = new WaitRegistration(Guid.NewGuid(),slot,slot.AddHours(1),4);
Check(await queue.JoinAsync(ids[0],cafe,entry)==WaitRegistrationStatus.NotAvailable,"same queue request refused for cafe");
for (var i=0;i<3;i++)
    Check(await queue.JoinAsync(ids[i],restaurant,entry with { RequestKey=Guid.NewGuid(),PartySize=(short)(i==0?4:2) })==WaitRegistrationStatus.Joined,
        "queue joins in order "+(i+1));
for(var i=0;i<3;i++)
    Check(await queue.FindWaitingPositionAsync(ids[i],restaurant)==i+1,"queue rank "+(i+1));

async Task<WaitInvitationOffer> Dispatch(Guid seat,TimeProvider time)
{
    await using var cx=new KafeDbContext(options);
    return await new RestaurantWaitInvitationWriter(cx,time,5).TryOfferAsync(restaurant,seat,slot);
}
async Task<Booking> BookingOf(Guid id)
    => await core.Bookings.AsNoTracking().SingleAsync(b=>b.Id==id);

var before=await core.Set<PurchasePayment>().CountAsync();
var firstRound=await Task.WhenAll(Dispatch(small.Id,clock),Dispatch(small.Id,clock));
var smallInvite=firstRound.Single(x=>x.Result==WaitInvitationResult.Offered);
Check(firstRound.Count(x=>x.Result==WaitInvitationResult.TableUnavailable)==1 &&
    (await BookingOf(smallInvite.BookingHoldId!.Value)).CustomerId==ids[1],
    "parallel dispatch of the two-seat table skips the older party of four and issues exactly one invitation");
var largeInvite=await Dispatch(large.Id,clock);
Check(largeInvite.Result==WaitInvitationResult.Offered &&
    (await BookingOf(largeInvite.BookingHoldId!.Value)).CustomerId==ids[0],
    "four-seat table goes to original first-ranked party");
Check(await queue.FindWaitingPositionAsync(ids[2],restaurant)==1 &&
    await core.Bookings.AsNoTracking().CountAsync(b=>b.BranchId==restaurant && b.StartsUtc==slot && b.State==BookingState.Held)==2 &&
    await core.Set<PurchasePayment>().CountAsync()==before,"third party waits; exactly two active holds and no automatic payment");
Console.WriteLine("CHECKPOINT: P12 step 11 verified");

CheckoutStartRequest Request(Guid seat, int party) =>
    new(Guid.NewGuid(),restaurant,offer.Id,seat,slot,party,PurchaseKind.PrepaidCredit,8_000_000,null,0);
await using var begin=new KafeDbContext(options);
var checkout=await new CheckoutStarter(begin,clock).StartWaitInvitationAsync(ids[1],smallInvite.InvitationId!.Value,Request(small.Id,2));
Check(checkout.Outcome==CheckoutStartOutcome.Started,"invited payer uses original table");
var gateway=new CheckoutSandboxFlow(new CoreFactory(options),clock);
var receipt=await gateway.BeginAsync(ids[1],checkout.PaymentId!.Value);
Check(receipt.Outcome==SandboxCheckoutOutcome.Ready &&
    (await gateway.RespondAsync(ids[1],receipt.AttemptId!.Value,BankReplyKind.Pending)).Outcome==SandboxCheckoutOutcome.Awaiting,
    "synthetic bank leaves payment unresolved");
await using var unpaid=new KafeDbContext(options);
Check(await new RestaurantWaitInvitationExpiryWriter(unpaid,after).TryExpireAsync(largeInvite.InvitationId!.Value)==WaitInvitationExpiry.Closed,
    "unpaid invitation closes and frees the larger table at timeout");
await using var pending=new KafeDbContext(options);
Check(await new RestaurantWaitInvitationExpiryWriter(pending,after).TryExpireAsync(smallInvite.InvitationId!.Value)==WaitInvitationExpiry.AwaitPayment,
    "unresolved synthetic bank response prevents reallocation");
await using var refused=new KafeDbContext(options);
var refusedCheckout=await new CheckoutStarter(refused,after).StartAsync(ids[3],Request(small.Id,2));
Check(refusedCheckout.Outcome==CheckoutStartOutcome.CapacityUnavailable &&
    (await Dispatch(small.Id,after)).Result==WaitInvitationResult.TableUnavailable,"neither direct checkout nor the next queued party can take pending-payment table");
await using var direct=new KafeDbContext(options);
var other=await new CheckoutStarter(direct,after).StartAsync(ids[3],Request(large.Id,4));
Check(other.Outcome==CheckoutStartOutcome.Started && other.SeatId==large.Id,"direct checkout can take the released four-seat table");
var delayed=new CheckoutSandboxFlow(new CoreFactory(options),after);
var attemptId=receipt.AttemptId ?? throw new InvalidOperationException("Missing synthetic receipt.");
var accepted=await delayed.RespondAsync(ids[1],attemptId,BankReplyKind.Received);
var replay=await delayed.RespondAsync(ids[1],attemptId,BankReplyKind.Received);
await using var close=new KafeDbContext(options);
var invitationResult=await new RestaurantWaitInvitationExpiryWriter(close,after).TryExpireAsync(smallInvite.InvitationId.Value);
Console.WriteLine($"RESULT: delayed receipt={accepted.Reconciliation}, duplicate={replay.Reconciliation}, invitation expiration={invitationResult}");
Check(accepted.Reconciliation==CheckoutReconciliationOutcome.RefundedAfterRelease &&
      replay.Reconciliation==CheckoutReconciliationOutcome.Replayed &&
      invitationResult==WaitInvitationExpiry.Closed,
      "a receipt after the invitation deadline credits the wallet instead of confirming the table");
var refunds=await core.Set<PaymentRefund>().Where(x=>x.PaymentId==checkout.PaymentId).ToListAsync();
Check(refunds.Count==1 && refunds[0].AmountRial==checkout.GatewayRial &&
    await core.Set<LedgerDocument>().CountAsync(l=>l.EventKey==("checkout:initial:"+checkout.PaymentId.Value.ToString("N")))==1,
    "retry does not duplicate wallet credit or ledger document");
var third=await Dispatch(small.Id,after);
Check(third.Result==WaitInvitationResult.Offered && (await BookingOf(third.BookingHoldId!.Value)).CustomerId==ids[2],
    "third queued guest gets the small table only after definitive reconciliation");
var paidDirect=await delayed.BeginAsync(ids[3],other.PaymentId!.Value);
var paidDirectReceipt=await delayed.RespondAsync(ids[3],paidDirect.AttemptId!.Value,BankReplyKind.Received);
Check(paidDirectReceipt.Reconciliation==CheckoutReconciliationOutcome.Confirmed &&
    await core.Bookings.AsNoTracking().CountAsync(b=>b.BranchId==restaurant && b.StartsUtc==slot && b.State==BookingState.Confirmed)==1 &&
    (await BookingOf(other.BookingId!.Value)).SeatResourceId==large.Id,
    "ordinary purchase still confirms only once for the other seat");
Console.WriteLine("CHECKPOINT: P12 waitlist full probe done");
static void Check(bool ok,string name)
{
    if(!ok) throw new InvalidOperationException("FAIL: "+name);
    Console.WriteLine("PASS: "+name);
}
sealed class CoreFactory(DbContextOptions<KafeDbContext> options):IDbContextFactory<KafeDbContext>
{
    public KafeDbContext CreateDbContext()=>new(options);
}
sealed class Frozen(DateTimeOffset now):TimeProvider
{
    public override DateTimeOffset GetUtcNow()=>now;
}

