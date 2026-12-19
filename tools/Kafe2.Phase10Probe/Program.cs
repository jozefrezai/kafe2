using Kafe2.Application.RestaurantWeb;
using Kafe2.Application.Finance;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;

if(args.FirstOrDefault()=="--authorized-client-receipt")
{
    await AuthorizedClientPaymentAcceptance.RecordTrustedSyntheticReceipt(args);
    return;
}

var factory = new KafeRestaurantWebDesignFactory();
await using var db = factory.CreateDbContext([]);
await db.Database.MigrateAsync();
var fixture = (await db.Database.SqlQueryRaw<Fixture>("""
    SELECT TOP(1) b.Id AS BranchId,z.OwnerId,s.Id AS SeatId,
        (SELECT TOP(1)b2.Id FROM dbo.Branches b2 JOIN dbo.Businesses z2 ON z2.Id=b2.BusinessId WHERE z2.Type=1) AS CafeId,
        (SELECT TOP(1)z2.OwnerId FROM dbo.Branches b2 JOIN dbo.Businesses z2 ON z2.Id=b2.BusinessId WHERE z2.Type=1) AS CafeOwnerId
    FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId
    JOIN dbo.SeatResources s ON s.BranchId=b.Id
    JOIN dbo.Bookings q ON q.SeatResourceId=s.Id AND q.BranchId=b.Id
    WHERE z.Type=2
    """).ToListAsync()).Single();
var (b, owner, seat, cafe, cafeOwner) = fixture;
var h=Guid.NewGuid();var f=Guid.NewGuid();var a=Guid.NewGuid();
var j=Guid.NewGuid();var k=Guid.NewGuid();var empty=Guid.NewGuid();
var start=DateTimeOffset.Parse("2026-12-15T07:00:00Z");
var clock=new FakeClock(start.AddMinutes(1));
async Task<string> Snapshot() => (await db.Database.SqlQuery<string>($"""
    SELECT CONCAT(
      (SELECT COUNT(*) FROM dbo.SeatResources WHERE BranchId={b}), '|',
      (SELECT COUNT(*) FROM dbo.Purchases), '|',
      (SELECT COUNT(*) FROM dbo.LedgerEntries), '|',
      (SELECT STRING_AGG(CONVERT(nvarchar(max), CONCAT(Id,':',State,':',SeatResourceId)),',')
       WITHIN GROUP (ORDER BY Id) FROM dbo.Bookings WHERE BranchId={b})) AS [Value]
    """).ToListAsync()).Single();
var prior=await Snapshot();
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT v3.RestaurantHalls VALUES({h},{b},CONCAT(N'Phase 10 ',{h}));
    INSERT v3.RestaurantFloors VALUES({f},{h},0,N'Ground');
    INSERT v3.RestaurantPlanVersions(Id,BranchId,HallId,Revision,State,CreatedUtc,ReplacesVersionId)
        VALUES({a},{b},{h},1,1,{start},NULL),({j},{b},{h},2,1,{start},{a}),
            ({k},{b},{h},3,1,{start},{a}),({empty},{b},{h},4,1,{start},NULL);
    INSERT v3.RestaurantPlanFloors VALUES({b},{h},{a},{f},9000,6000),({b},{h},{j},{f},9000,6000),({b},{h},{k},{f},9000,6000);
    INSERT v3.RestaurantSeatPlacements VALUES({b},{a},{f},{seat},1100,1000,0),({b},{j},{f},{seat},2100,1800,90),({b},{k},{f},{seat},2100,2000,90);
    """);
var writer=new RestaurantLayoutPublicationWriter(db,clock);
void Check(bool ok,string name)
{
    if(!ok) throw new Exception(name);
    Console.WriteLine("PASS: "+name);
}
Check(await writer.ChangeAsync(Guid.NewGuid(),b,h,a,null)==RestaurantPlanChange.NotOwner,"non-owner cannot publish");
Check(await writer.ChangeAsync(cafeOwner,cafe,h,a,null)==RestaurantPlanChange.NotRestaurant,"cafe cannot publish");
Check(await writer.ChangeAsync(owner,b,Guid.NewGuid(),a,null)==RestaurantPlanChange.PlanUnavailable,"unrelated hall rejected");
Check(await writer.ChangeAsync(owner,b,h,empty,null)==RestaurantPlanChange.InvalidPlan,"empty layout rejected");
Check(await writer.ChangeAsync(owner,b,h,a,null)==RestaurantPlanChange.Applied,"owner publishes first draft");
Check(await writer.ChangeAsync(owner,b,h,a,null)==RestaurantPlanChange.Unchanged,"repeat publication has no effect");
async Task<RestaurantPlanChange> WithNewContext(Guid next)
{
    await using var racing=factory.CreateDbContext([]);
    return await new RestaurantLayoutPublicationWriter(racing,clock).ChangeAsync(owner,b,h,next,a);
}
var result=await Task.WhenAll(WithNewContext(j),WithNewContext(k));
Check(result.Count(x=>x==RestaurantPlanChange.Applied)==1 && result.Count(x=>x==RestaurantPlanChange.VersionConflict)==1,
    "simultaneous publish from the same existing revision has one winner");
var winner=result[0]==RestaurantPlanChange.Applied?j:k;
var published=(await db.Database.SqlQuery<DateTimeOffset>($"SELECT PublishedUtc AS [Value] FROM v3.RestaurantPlanVersions WHERE Id={a}").ToListAsync()).Single();
Check(await writer.ChangeAsync(owner,b,h,a,winner,restoreArchived:true)==RestaurantPlanChange.Applied,"archived revision can be restored");
var restored=(await db.Database.SqlQuery<DateTimeOffset>($"SELECT PublishedUtc AS [Value] FROM v3.RestaurantPlanVersions WHERE Id={a} AND State=2").ToListAsync()).Single();
Check(published==restored && restored==clock.GetUtcNow(),"restoration preserves historical publication timestamp");
Check(prior==await Snapshot(),"original booked seat, seats, purchases and ledger unchanged");


// The same V1 checkout handles a graphical and a normal request against the last table.
var options=new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(db.Database.GetConnectionString()).Options;
await using var core=new KafeDbContext(options);
var branch=(await core.Branches.FindAsync(b))!;
branch.BusinessReview=branch.OwnerAcceptance=branch.MapReview=ReviewState.Accepted;
branch.Latitude=28.9m; branch.Longitude=50.8m;
var offer=await core.Set<BranchOffer>().SingleAsync(x=>x.BranchId==b);
offer.OwnerApproval=offer.ManagerApproval=ReviewState.Accepted;
offer.LastLocalDate=new DateOnly(2026,12,16); offer.QuotaPerWindow=20;
var day=DayOfWeek.Tuesday;
if(!await core.Set<OperatingHours>().AnyAsync(x=>x.BranchId==b&&x.Weekday==day))
    core.Add(new OperatingHours{Id=Guid.NewGuid(),BranchId=b,Weekday=day,OpensAt=new(8,0),ClosesAt=new(22,0)});
await core.SaveChangesAsync();
var customers=new[]{Guid.NewGuid(),Guid.NewGuid()};
core.AddRange(customers.Select(x=>new KafeUser{Id=x,UserName="phase10-"+x.ToString("N"),NormalizedUserName=("phase10-"+x.ToString("N")).ToUpperInvariant()}));
await core.SaveChangesAsync();
var offerRequest=new CheckoutStartRequest(Guid.NewGuid(),b,offer.Id,seat,start.AddHours(3),2,
    PurchaseKind.PrepaidCredit,8_000_000,null,0);
await using var left=new KafeDbContext(options);
await using var right=new KafeDbContext(options);
var graphic=new RestaurantGraphicCheckout(db,new CheckoutStarter(left,clock));
Check((await graphic.StartAsync(customers[0],winner,offerRequest)).Outcome==CheckoutStartOutcome.OfferUnavailable,
    "archived graphic plan cannot start another checkout");
Check((await graphic.StartAsync(customers[0],a,offerRequest with {SelectedSeatId=Guid.NewGuid()})).Outcome==CheckoutStartOutcome.OfferUnavailable,
    "table not on the active plan cannot be selected");
var race=await Task.WhenAll(graphic.StartAsync(customers[0],a,offerRequest),
    new CheckoutStarter(right,clock).StartAsync(customers[1],offerRequest with {RequestKey=Guid.NewGuid()}));
Check(race.Count(x=>x.Outcome==CheckoutStartOutcome.Started && x.SeatId==seat && x.TotalRial==6_400_000)==1 &&
    race.Count(x=>x.Outcome==CheckoutStartOutcome.CapacityUnavailable)==1,
    "graphic and ordinary checkout share one last table and server pricing: "+string.Join(",",race.Select(x=>x.Outcome)));


// A waiting entry does not create a V1 booking, purchase, or initial payment.
var fundsBefore=await Snapshot();
var paymentCount=await core.Set<PurchasePayment>().CountAsync();
var wait=new RestaurantWaitRegistrationWriter(db,clock,new(2,7,180));
var entry=new WaitRegistration(Guid.NewGuid(),start.AddHours(4),start.AddHours(6),2);
Check(await wait.JoinAsync(customers[0],cafe,entry)==WaitRegistrationStatus.NotAvailable,"cafe cannot admit to waitlist");
Check(await wait.JoinAsync(customers[0],b,entry)==WaitRegistrationStatus.Joined,"first customer enters waitlist");
Check(await wait.JoinAsync(customers[0],b,entry)==WaitRegistrationStatus.Replayed,"retry does not duplicate waitlist");
Check(await wait.JoinAsync(customers[0],b,entry with {PartySize=1})==WaitRegistrationStatus.ChangedRequest,"request key rejects a different party");
Check(await wait.JoinAsync(customers[0],b,entry with {RequestKey=Guid.NewGuid()})==WaitRegistrationStatus.AlreadyWaiting,"one open entry per customer");
Check(await wait.JoinAsync(customers[1],b,entry with {RequestKey=Guid.NewGuid()})==WaitRegistrationStatus.Joined,"second customer enters");
Check(await wait.FindWaitingPositionAsync(customers[0],b)==1 && await wait.FindWaitingPositionAsync(customers[1],b)==2,"equal time uses deterministic queue priority");
var overflow=new RestaurantWaitRegistrationWriter(db,clock,new(1,7,180));
var newcomer=Guid.NewGuid();
core.Add(new KafeUser{Id=newcomer,UserName="phase10-"+newcomer.ToString("N")});
await core.SaveChangesAsync();
Check(await overflow.JoinAsync(newcomer,b,entry with {RequestKey=Guid.NewGuid()})==WaitRegistrationStatus.Full,"under manager-configured capacity limit, queue rejects new entry");
var entryId=(await db.Database.SqlQuery<Guid>($"SELECT Id AS [Value] FROM v3.RestaurantWaitEntries WHERE BranchId={b} AND CustomerId={customers[0]} AND RequestKey={entry.RequestKey}").ToListAsync()).Single();
Check(!await wait.WithdrawWaitingAsync(customers[1],b,entryId),"another customer cannot withdraw someone else's entry");
Check(await wait.WithdrawWaitingAsync(customers[0],b,entryId) && await wait.FindWaitingPositionAsync(customers[1],b)==1,"withdrawal promotes next queue position");
var past=new RestaurantWaitRegistrationWriter(db,new FakeClock(start.AddHours(7)),new(2,7,180));
Check(await past.FindWaitingPositionAsync(customers[1],b)==null,"expired waiting window is no longer ranked");
Check(await Snapshot()==fundsBefore && await core.Set<PurchasePayment>().CountAsync()==paymentCount,"waitlist admission and withdrawal do not create or alter payments");


var financePeriod=Guid.NewGuid();
var monthFrom=DateTimeOffset.Parse("2026-11-21T20:30:00Z");
var monthEnd=DateTimeOffset.Parse("2026-12-21T20:30:00Z");
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT v3.FinancePeriods(Id,PersianYear,PersianMonth,StartsUtc,EndsUtc) VALUES({financePeriod},1405,9,{monthFrom},{monthEnd})
    """);
var report=new RestaurantFinancePeriodReader(db);
var statement=await report.ReadEstablishedMonthAsync(financePeriod);
Check(statement is not null && statement.IncomeRial==2_080_000 && statement.ExpenseRial==5_000_000 &&
    statement.WalletLiabilityRial==6_200_000 && statement.BranchLiabilityRial==23_920_000 &&
    statement.ProfitRial==-2_920_000 && statement.OrderPrepaymentLiabilityRial==3_750_000 && statement.BankNetRial==0,
    "financial monthly report matches original ledger and excludes customer/branch liabilities");
Check(await report.ReadEstablishedMonthAsync(Guid.NewGuid())==null,"missing finance period is not a zero statement");
Check(RestaurantBreakEven.RevenueRial(500,1000,600)==1250 &&
    RestaurantBreakEven.RevenueRial(500,1000,1000)==null &&
    RestaurantBreakEven.RevenueRial(500,1000,1100)==null &&
    RestaurantBreakEven.RevenueRial(500,1000,null)==null,"break-even absent for missing, zero, or negative contribution margin");


var consent=new WebLocationConsentWriter(db,clock,2);
var grant=Guid.NewGuid();
Check(!(await consent.ReadAsync(customers[0])).IsAllowed,"geolocation is off without explicit consent");
Check(await consent.RecordAsync(customers[0],grant,0,1,true)==LocationConsentChange.Invalid,"old client policy cannot grant location consent");
Check(await consent.RecordAsync(customers[0],grant,0,2,true)==LocationConsentChange.Recorded &&
    await consent.RecordAsync(customers[0],grant,0,2,true)==LocationConsentChange.Replayed &&
    (await consent.ReadAsync(customers[0])).IsAllowed,"explicit consent persists exactly once");
Check(!(await consent.ReadAsync(customers[1])).IsAllowed,"consent never transfers between accounts");
Check(!(await new WebLocationConsentWriter(db,clock,3).ReadAsync(customers[0])).IsAllowed,"old grant is invalid on policy upgrade");
Check(await consent.RecordAsync(customers[0],Guid.NewGuid(),0,1,false)==LocationConsentChange.Recorded &&
    !(await consent.ReadAsync(customers[0])).IsAllowed,"revocation works even from an out-of-date view");
Check(await consent.RecordAsync(customers[0],Guid.NewGuid(),1,2,true)==LocationConsentChange.Conflict &&
    !(await consent.ReadAsync(customers[0])).IsAllowed,"stale grant after revocation cannot override it");


var q1=Guid.NewGuid();var q2=Guid.NewGuid();var walkIn=Guid.NewGuid();
core.AddRange(new[]{q1,q2,walkIn}.Select(id=>new KafeUser{Id=id,UserName="phase10-"+id.ToString("N")}));
await core.SaveChangesAsync();
var late=new WaitRegistration(Guid.NewGuid(),start.AddHours(7),start.AddHours(8),2);
var admissions=new RestaurantWaitRegistrationWriter(db,clock,new(10,7,180));
Check(await admissions.JoinAsync(q1,b,late)==WaitRegistrationStatus.Joined &&
    await admissions.JoinAsync(q2,b,late with {RequestKey=Guid.NewGuid()})==WaitRegistrationStatus.Joined,"two eligible waiting customers");
var beforeInvites=await core.Set<PurchasePayment>().CountAsync();
await using var dispatch1=new KafeDbContext(options);
await using var dispatch2=new KafeDbContext(options);
await using var directTie=new KafeDbContext(options);
var signal=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
async Task<WaitInvitationOffer> CompetingInvite(KafeDbContext context)
{
    await signal.Task;
    return await new RestaurantWaitInvitationWriter(context,clock,5).TryOfferAsync(b,seat,late.FromUtc);
}
async Task<DirectHoldResult> CompetingDirect()
{
    await signal.Task;
    return await new CentralDirectHold(directTie,clock).HoldAsync(walkIn,Guid.NewGuid(),b,offer.Id,late.FromUtc,2,default);
}
var contender1=CompetingInvite(dispatch1);var contender2=CompetingInvite(dispatch2);var directContender=CompetingDirect();
signal.SetResult();
await Task.WhenAll(contender1,contender2,directContender);
var invites=new[]{await contender1,await contender2};
var directWin=await directContender;
Check(invites.Count(x=>x.Result==WaitInvitationResult.Offered)+(directWin.Status==DirectHoldStatus.Held?1:0)==1 &&
    await core.Bookings.AsNoTracking().CountAsync(x=>x.SeatResourceId==seat && x.StartsUtc==late.FromUtc&&x.State==BookingState.Held)==1 &&
    beforeInvites==await core.Set<PurchasePayment>().CountAsync(),
    "simultaneous wait invitations and central direct hold serialize on the same last table with no payment");
if(directWin.Status==DirectHoldStatus.Held)
{
    await using var release=new KafeDbContext(options);
    Check(directWin.Id is { } held && await new CentralDirectHold(release,clock).CancelAsync(walkIn,held,default)==DirectHoldStatus.Held,
        "an unfunded direct winner can release the fixture table");
    await using var retry1=new KafeDbContext(options);
    await using var retry2=new KafeDbContext(options);
    invites=await Task.WhenAll(new RestaurantWaitInvitationWriter(retry1,clock,5).TryOfferAsync(b,seat,late.FromUtc),
        new RestaurantWaitInvitationWriter(retry2,clock,5).TryOfferAsync(b,seat,late.FromUtc));
}

Check(invites.Count(x=>x.Result==WaitInvitationResult.Offered)==1 &&
    invites.Count(x=>x.Result==WaitInvitationResult.TableUnavailable)==1,"one temporary invitation from two simultaneous dispatches");
var invited=invites.Single(x=>x.Result==WaitInvitationResult.Offered);
var hold=await core.Bookings.AsNoTracking().SingleAsync(b=>b.Id==invited.BookingHoldId);
Check(hold.CustomerId==q1 && hold.State==BookingState.Held && hold.SeatResourceId==seat &&
    hold.HoldExpiresUtc==clock.GetUtcNow().AddMinutes(5),"first eligible waiting customer holds only the real seat for five minutes");
await using var competing=new KafeDbContext(options);
Check((await new CheckoutStarter(competing,clock).StartAsync(walkIn,offerRequest with
    {RequestKey=Guid.NewGuid(),StartsUtc=late.FromUtc})).Outcome==CheckoutStartOutcome.CapacityUnavailable &&
    beforeInvites==await core.Set<PurchasePayment>().CountAsync(),"ordinary checkout respects the invitation hold; no purchase payment created");


var inviteId=invited.InvitationId!.Value;
await using var freshExpiry=new KafeDbContext(options);
Check(await new RestaurantWaitInvitationExpiryWriter(freshExpiry,clock).TryExpireAsync(inviteId)==WaitInvitationExpiry.NotDue,
    "invite cannot expire before its deadline");
var expireClock=new FakeClock(clock.GetUtcNow().AddMinutes(5));
// Simulate a crash after the core hold was released but before the invitation was marked closed.
await using var interrupted=new KafeDbContext(options);
Check(await new HoldExpiryWriter(interrupted,expireClock).TryExpireAsync(hold.Id)==HoldExpiryOutcome.Expired,
    "synthetic job interruption after releasing the core hold");
await using var recovered=new KafeDbContext(options);
await using var replayed=new KafeDbContext(options);
Check(await new RestaurantWaitInvitationExpiryWriter(recovered,expireClock).TryExpireAsync(inviteId)==WaitInvitationExpiry.Closed &&
    await new RestaurantWaitInvitationExpiryWriter(replayed,expireClock).TryExpireAsync(inviteId)==WaitInvitationExpiry.AlreadyClosed,
    "retry completes invitation expiry idempotently after interrupted job");
await using var dispatchAfterExpiry=new KafeDbContext(options);
var second=await new RestaurantWaitInvitationWriter(dispatchAfterExpiry,expireClock,5).TryOfferAsync(b,seat,late.FromUtc);
Check(second.Result==WaitInvitationResult.Offered && (await core.Bookings.AsNoTracking().SingleAsync(b=>b.Id==second.BookingHoldId)).CustomerId==q2,
    "after expiry the next eligible waiting customer gets the same real table");


var fundedHold=second.BookingHoldId!.Value;
var acceptId=second.InvitationId!.Value;
var acceptInput=offerRequest with {RequestKey=Guid.NewGuid(),StartsUtc=late.FromUtc};
var countBeforeCheckout=await core.Bookings.CountAsync();
var lateClock=new FakeClock(expireClock.GetUtcNow().AddMinutes(5));
await using var invalidLate=new KafeDbContext(options);
Check((await new CheckoutStarter(invalidLate,lateClock).StartWaitInvitationAsync(q2,acceptId,acceptInput)).Outcome
    ==CheckoutStartOutcome.CapacityUnavailable,"unclaimed invitation cannot start checkout at expiry");
await using var wrongOwner=new KafeDbContext(options);
Check((await new CheckoutStarter(wrongOwner,expireClock).StartWaitInvitationAsync(walkIn,acceptId,acceptInput)).Outcome
    ==CheckoutStartOutcome.CapacityUnavailable,"invitation cannot be accepted by another customer");
await using var wrongTime=new KafeDbContext(options);
Check((await new CheckoutStarter(wrongTime,expireClock).StartWaitInvitationAsync(q2,acceptId,acceptInput with {StartsUtc=late.FromUtc.AddMinutes(1)})).Outcome
    ==CheckoutStartOutcome.CapacityUnavailable,"invitation checkout cannot alter held slot");
await using var purchaseLeft=new KafeDbContext(options);
await using var purchaseRight=new KafeDbContext(options);
var purchases=await Task.WhenAll(new CheckoutStarter(purchaseLeft,expireClock).StartWaitInvitationAsync(q2,acceptId,acceptInput),
    new CheckoutStarter(purchaseRight,expireClock).StartWaitInvitationAsync(q2,acceptId,acceptInput));
var started=purchases.Single(x=>x.Outcome==CheckoutStartOutcome.Started);
Check(purchases.Single(x=>x.Outcome==CheckoutStartOutcome.Replayed).PaymentId==started.PaymentId &&
    started.BookingId==fundedHold && started.TotalRial==6_400_000 &&
    await core.Bookings.CountAsync()==countBeforeCheckout &&
    await core.Set<Purchase>().CountAsync(x=>x.BookingId==fundedHold)==1,
    "accepting twice creates one order/payment on the original held table at the server price");
await using var differentKey=new KafeDbContext(options);
Check((await new CheckoutStarter(differentKey,expireClock).StartWaitInvitationAsync(q2,acceptId,acceptInput with {RequestKey=Guid.NewGuid()})).Outcome
    ==CheckoutStartOutcome.CapacityUnavailable,"different key cannot create a second order on the same hold");
await using var standardReplay=new KafeDbContext(options);
Check((await new CheckoutStarter(standardReplay,expireClock).StartAsync(q2,acceptInput)).Outcome
    ==CheckoutStartOutcome.ChangedRequest,"invitation request cannot replay through ordinary checkout");
var uncertainPayment=await core.Set<PurchasePayment>().SingleAsync(p=>p.Id==started.PaymentId);
uncertainPayment.State=PaymentState.Uncertain;
var attempt=new GatewayAttempt{Id=Guid.NewGuid(),PaymentId=uncertainPayment.Id,ProviderCode="synthetic-probe",
    RequestReference=Guid.NewGuid().ToString("N"),StartedUtc=expireClock.GetUtcNow(),State=PaymentState.Uncertain};
core.Add(attempt);
await core.SaveChangesAsync();

await using var unknownExpiry=new KafeDbContext(options);
Check(await new RestaurantWaitInvitationExpiryWriter(unknownExpiry,lateClock).TryExpireAsync(second.InvitationId!.Value)==WaitInvitationExpiry.AwaitPayment &&
    (await core.Bookings.AsNoTracking().SingleAsync(b=>b.Id==fundedHold)).State==BookingState.Held,
    "uncertain payment preserves invitation and does not give the table away");
attempt.State=PaymentState.Declined;
uncertainPayment.State=PaymentState.Declined;
await core.SaveChangesAsync();
await using var settledExpiry=new KafeDbContext(options);
Check(await new RestaurantWaitInvitationExpiryWriter(settledExpiry,lateClock).TryExpireAsync(second.InvitationId!.Value)==WaitInvitationExpiry.Closed,
    "definitive decline releases table once");


var successEntry=late with {RequestKey=Guid.NewGuid()};
var laterWait=new RestaurantWaitRegistrationWriter(db,lateClock,new(10,7,180));
Check(await laterWait.JoinAsync(newcomer,b,successEntry)==WaitRegistrationStatus.Joined,"replacement payer joins after declined invitation");
await using var issuePaid=new KafeDbContext(options);
var paidInvite=await new RestaurantWaitInvitationWriter(issuePaid,lateClock,5).TryOfferAsync(b,seat,late.FromUtc);
Check(paidInvite.Result==WaitInvitationResult.Offered,"replacement customer gets an invitation");
await using var preparePaid=new KafeDbContext(options);
var accepted=await new CheckoutStarter(preparePaid,lateClock).StartWaitInvitationAsync(newcomer,paidInvite.InvitationId!.Value,
    offerRequest with {RequestKey=Guid.NewGuid(),StartsUtc=late.FromUtc});
Check(accepted.Outcome==CheckoutStartOutcome.Started,"replacement checkout attaches to its invitation");
await using var noPayment=new KafeDbContext(options);
Check(await new RestaurantWaitInvitationConfirmationWriter(noPayment).ConfirmPaidAsync(paidInvite.InvitationId.Value)
    ==WaitInvitationConfirmation.NotSettled,"unpaid reservation cannot mark the invitation accepted");
var sandbox=new CheckoutSandboxFlow(new ProbeCoreFactory(options),lateClock);
var opened=await sandbox.BeginAsync(newcomer,accepted.PaymentId!.Value);
Check(opened.Outcome==SandboxCheckoutOutcome.Ready,"test-only checkout can begin receipt");
var paid=await sandbox.RespondAsync(newcomer,opened.AttemptId!.Value,BankReplyKind.Received);
Check(paid.Reconciliation==CheckoutReconciliationOutcome.Confirmed,"test-only receipt confirms original reservation");
await using var finish1=new KafeDbContext(options);
await using var finish2=new KafeDbContext(options);
var confirmed=await Task.WhenAll(new RestaurantWaitInvitationConfirmationWriter(finish1).ConfirmPaidAsync(paidInvite.InvitationId.Value),
    new RestaurantWaitInvitationConfirmationWriter(finish2).ConfirmPaidAsync(paidInvite.InvitationId.Value));
Check(confirmed.Count(x=>x==WaitInvitationConfirmation.Confirmed)==1 && confirmed.Count(x=>x==WaitInvitationConfirmation.Replayed)==1 &&
    (await core.Bookings.AsNoTracking().SingleAsync(b=>b.Id==paidInvite.BookingHoldId)).State==BookingState.Confirmed &&
    await core.Set<LedgerDocument>().CountAsync(l=>l.EventKey==("checkout:initial:"+accepted.PaymentId.Value.ToString("N")))==1,
    "worker retries close paid invitation exactly once using the existing booking and verified ledger document");


var alerts=new RestaurantWaitInvitationInbox(db,lateClock);
Check((await alerts.ReadAvailableAsync(newcomer)).Count==0 && (await alerts.ReadAvailableAsync(walkIn)).Count==0,
    "confirmed or foreign invitations are not visible in active inbox");
var workerA=Guid.NewGuid();var workerB=Guid.NewGuid();
core.AddRange(new[]{workerA,workerB}.Select(id=>new KafeUser{Id=id,UserName="phase10-"+id.ToString("N")}));
await core.SaveChangesAsync();
var durableWindow=new WaitRegistration(Guid.NewGuid(),start.AddHours(9),start.AddHours(10),2);
Check(await laterWait.JoinAsync(workerA,b,durableWindow)==WaitRegistrationStatus.Joined &&
    await laterWait.JoinAsync(workerB,b,durableWindow with {RequestKey=Guid.NewGuid()})==WaitRegistrationStatus.Joined,
    "two customers wait for scheduler recovery fixture");
await using var createDurable=new KafeDbContext(options);
var durable=await new RestaurantWaitInvitationWriter(createDurable,lateClock,5).TryOfferAsync(b,seat,durableWindow.FromUtc);
Check(durable.Result==WaitInvitationResult.Offered &&
    (await alerts.ReadAvailableAsync(workerA)).Single().InvitationId==durable.InvitationId &&
    (await alerts.ReadAvailableAsync(workerB)).Count==0,
    "active invite visible exclusively to its assigned customer");
var jobClock=new FakeClock(lateClock.GetUtcNow().AddMinutes(5));
var durableTarget=await core.Set<ScheduledJob>().SingleAsync(x=>x.TargetId==durable.InvitationId && x.Kind=="restaurant-wait-expiry");
Check(durableTarget.State==JobState.Pending && durableTarget.NextAttemptUtc==jobClock.GetUtcNow(),
    "expiring invitation and durable job were saved together");
durableTarget.State=JobState.Leased;
durableTarget.Attempts=1;
durableTarget.LeaseToken=Guid.NewGuid();
durableTarget.LeaseExpiresUtc=jobClock.GetUtcNow().AddSeconds(-1);
await core.SaveChangesAsync();
var worker=new RestaurantWaitInvitationJob(new ProbeCoreFactory(options),jobClock,5);
for(var i=0;i<6;i++) if(await worker.RunOneAsync()==WaitInvitationJobResult.NoDueJob) break;
var afterRecovery=await core.Set<ScheduledJob>().AsNoTracking().SingleAsync(x=>x.Id==durableTarget.Id);
var successor=await new RestaurantWaitInvitationInbox(db,jobClock).ReadAvailableAsync(workerB);
Check(afterRecovery.State==JobState.Completed && afterRecovery.Attempts==2 && successor.Count==1 &&
    successor[0].StartsUtc==durableWindow.FromUtc &&
    (await new RestaurantWaitInvitationInbox(db,jobClock).ReadAvailableAsync(workerA)).Count==0,
    "expired worker lease is reclaimed, next customer alone sees the replacement invitation");


offer.EndsAtLocal=new TimeOnly(22,0);
await core.SaveChangesAsync();
if(Environment.GetEnvironmentVariable("KAFE2_CUSTOMER_V3_DEMO")=="1")
{
    await CustomerV3Demo.Run(db.Database.GetConnectionString()!,jobClock,workerB,offer.Id);
    return;
}

var operationalDraftOnly=args.Contains("--operational-draft-acceptance",StringComparer.Ordinal);
await PrivateHttpProbe.Run(db.Database.GetConnectionString()!,jobClock,workerB,successor[0].InvitationId,offer.Id,operationalDraftOnly);
if(operationalDraftOnly)return;

var targetDate=new DateOnly(2026,12,15);
var localSlot=new TimeOnly(15,0);
var slotTarget=new QuietSlotTarget(targetDate,localSlot,false,WeatherBand.Rain);
var samples=Enumerable.Range(1,5).Select(i=>new QuietSlotSample(b,targetDate.AddDays(-7*i),localSlot,false,
    600,120,4,700_000,2,i<5?WeatherBand.Rain:WeatherBand.Dry)).ToArray();
var candidateAdvice=RestaurantQuietSlotAdvisor.Evaluate(b,slotTarget,samples);
Check(candidateAdvice.Decision==QuietSlotDecision.Candidate && candidateAdvice.SampleCount==4 &&
    candidateAdvice.WeatherUsed && candidateAdvice.OccupancyRate==0.2m && candidateAdvice.MedianSalesRial==700_000 &&
    candidateAdvice.PriorOfferOrders==2,"quiet advisor explains matching day/hour, demand, sales, prior offer, and authorized weather");
Check(RestaurantQuietSlotAdvisor.Evaluate(b,slotTarget with {AuthorizedWeather=null},samples).SampleCount==5 &&
    !RestaurantQuietSlotAdvisor.Evaluate(b,slotTarget with {AuthorizedWeather=null},samples).WeatherUsed,"no weather assumptions without authorized input");
Check(RestaurantQuietSlotAdvisor.Evaluate(cafe,slotTarget,samples).Decision==QuietSlotDecision.InsufficientHistory &&
    RestaurantQuietSlotAdvisor.Evaluate(b,slotTarget with {IsHoliday=true},samples).Decision==QuietSlotDecision.InsufficientHistory &&
    RestaurantQuietSlotAdvisor.Evaluate(b,slotTarget,samples.Take(3)).Decision==QuietSlotDecision.InsufficientHistory,
    "sparse history, foreign branch, and unobserved holidays do not produce a discount hint");
Check(RestaurantQuietSlotAdvisor.Evaluate(b,slotTarget,samples.Select(x=>x with {OccupiedSeatMinutes=500})).Decision==QuietSlotDecision.LikelyBusy &&
    RestaurantQuietSlotAdvisor.Evaluate(b,slotTarget,samples.Select(x=>x with {SearchRequests=0, NetSalesRial=0, PriorOfferOrders=0})).Decision
        ==QuietSlotDecision.NoDemand,"busy service and no demand distinguished from useful quiet slots");


var comparison=new RestaurantFinanceComparisonReader(db,TimeZoneInfo.FindSystemTimeZoneById("Iran Standard Time"));
var dayToCompare=new DateOnly(2026,12,15);
var cityId=(await core.Branches.AsNoTracking().SingleAsync(x=>x.Id==b)).CityId;
var platformScope=new FinanceScope(FinanceScopeKind.Platform);
var cityScope=new FinanceScope(FinanceScopeKind.City,cityId);
var branchScope=new FinanceScope(FinanceScopeKind.Branch,b);
var foreignScope=new FinanceScope(FinanceScopeKind.Branch,Guid.NewGuid());
var day0=await comparison.CompareDayAsync(dayToCompare,platformScope);
var city0=await comparison.CompareDayAsync(dayToCompare,cityScope);
var branch0=await comparison.CompareDayAsync(dayToCompare,branchScope);
var year0=await comparison.ComparePersianYearAsync(1405,platformScope);
Check(day0.StartsUtc==DateTimeOffset.Parse("2026-12-14T20:30:00Z") &&
    year0.StartsUtc==DateTimeOffset.Parse("2026-03-20T20:30:00Z") &&
    year0.EndsUtc==DateTimeOffset.Parse("2027-03-20T20:30:00Z"),
    "daily and leap-calendar year use Tehran midnight boundaries");
var fixedPurchase=(await core.Set<Purchase>().AsNoTracking()
    .Where(x=>x.BranchId==b).OrderBy(x=>x.Id).FirstAsync()).Id;
var month0=await comparison.ComparePersianMonthAsync(1405,9,branchScope);
var pastEsfand=await comparison.ComparePersianMonthAsync(1403,12,platformScope);
var nowruz=await comparison.ComparePersianMonthAsync(1404,1,platformScope);
Check(pastEsfand.EndsUtc-pastEsfand.StartsUtc==TimeSpan.FromDays(30) &&
    pastEsfand.EndsUtc==nowruz.StartsUtc && nowruz.PriorStartsUtc==pastEsfand.StartsUtc &&
    nowruz.Previous==pastEsfand.Current,"leap Esfand and Nowruz have contiguous non-overlapping month windows");
var timeAt=day0.StartsUtc;
var timePrior=timeAt.AddTicks(-1);
var timeNext=day0.EndsUtc;
var center=Guid.NewGuid();var revCategory=Guid.NewGuid();var expenseCategory=Guid.NewGuid();var manualRev=Guid.NewGuid();
var p1=Guid.NewGuid();var dPrev=Guid.NewGuid();var dNext=Guid.NewGuid();
await db.Database.ExecuteSqlInterpolatedAsync($"""
    DECLARE @bank uniqueidentifier=(SELECT Id FROM dbo.LedgerAccounts WHERE Kind=2 AND BranchId IS NULL AND CustomerId IS NULL);
    IF @bank IS NULL BEGIN SET @bank=NEWID(); INSERT dbo.LedgerAccounts(Id,Kind) VALUES(@bank,2); END;
    DECLARE @revenue uniqueidentifier=(SELECT Id FROM dbo.LedgerAccounts WHERE Kind=6 AND BranchId IS NULL AND CustomerId IS NULL);
    INSERT dbo.LedgerDocuments(Id,PurchaseId,EventKey,CreatedUtc)
      VALUES({p1},{fixedPurchase},CONCAT('phase10:period:',{p1}),{timeAt}),
            ({dPrev},{fixedPurchase},CONCAT('phase10:period:',{dPrev}),{timePrior}),
            ({dNext},{fixedPurchase},CONCAT('phase10:period:',{dNext}),{timeNext});
    INSERT dbo.LedgerEntries(DocumentId,LineNumber,AccountId,Side,AmountRial)
      VALUES({p1},1,@bank,1,120000),({p1},2,@revenue,2,120000),
            ({dPrev},1,@bank,1,30000),({dPrev},2,@revenue,2,30000),
            ({dNext},1,@bank,2,5000),({dNext},2,@revenue,1,5000);
    INSERT v3.FinanceCategories VALUES({revCategory},'test-range-income',N'Synthetic income',1),
          ({expenseCategory},'test-range-expense',N'Synthetic expense',2);
    INSERT v3.FinanceCostCenters VALUES({center},{b},'test-range-branch',N'Synthetic branch');
    INSERT v3.FinanceManualItems(Id,RequestId,PeriodId,CategoryId,CategoryKind,CostCenterId,RecordedBy,ApprovedBy,OccurredUtc,AmountRial,State)
      VALUES({manualRev},NEWID(),{financePeriod},{revCategory},1,{center},{customers[0]},{customers[1]},{timeAt},120000,2),
            (NEWID(),NEWID(),{financePeriod},{expenseCategory},2,{center},{customers[0]},{customers[1]},{timeAt},10000,2),
            (NEWID(),NEWID(),{financePeriod},{expenseCategory},2,{center},{customers[0]},NULL,{timeAt},50000,1);
    INSERT v3.FinanceLedgerClassifications VALUES({p1},2,{revCategory},1,{center},{manualRev},{customers[0]},{timeAt});
    """);
var day1=await comparison.CompareDayAsync(dayToCompare,platformScope);
var city1=await comparison.CompareDayAsync(dayToCompare,cityScope);
var branch1=await comparison.CompareDayAsync(dayToCompare,branchScope);
var foreign=await comparison.CompareDayAsync(dayToCompare,foreignScope);
var year1=await comparison.ComparePersianYearAsync(1405,platformScope);
Check(day1.Current.IncomeRial-day0.Current.IncomeRial==120_000 && day1.Current.ExpenseRial-day0.Current.ExpenseRial==10_000 &&
    day1.Current.BankInRial-day0.Current.BankInRial==120_000 && day1.Current.BankOutRial==day0.Current.BankOutRial &&
    day1.Previous.IncomeRial-day0.Previous.IncomeRial==30_000,
    "daily range is half-open, matched manual revenue is not duplicated and unapproved costs are excluded");
Check(city1.Current.ProfitRial-city0.Current.ProfitRial==110_000 && branch1.Current.ProfitRial-branch0.Current.ProfitRial==110_000 &&
    branch1.Current.WalletLiabilityRial==null && city1.Current.WalletLiabilityRial==null &&
    foreign.Current.IncomeRial==0 && foreign.Current.ExpenseRial==0 && foreign.Current.WalletLiabilityRial==null,
    "city and branch reports do not disclose foreign movements or platform wallet liability");
Check(year1.Current.IncomeRial-year0.Current.IncomeRial==145_000 && year1.Current.ExpenseRial-year0.Current.ExpenseRial==10_000 &&
    year1.Current.BankNetRial-year0.Current.BankNetRial==145_000 &&
    year1.Previous==year0.Previous && year1.Current.WalletLiabilityRial==year0.Current.WalletLiabilityRial,
    "year comparison uses signed refunds and bank cash, keeps liabilities separate, and leaves previous year unchanged");


var month1=await comparison.ComparePersianMonthAsync(1405,9,branchScope);
Check(month1.Current.IncomeRial-month0.Current.IncomeRial==145_000 &&
    month1.Current.ExpenseRial-month0.Current.ExpenseRial==10_000 &&
    month1.Current.BankNetRial-month0.Current.BankNetRial==145_000 &&
    month1.Current.WalletLiabilityRial==null && month1.Previous==month0.Previous,
    "monthly branch comparison reconciles income, refund and cash without including wallet liabilities");

var finReader=new RestaurantFinanceCategoryReader(db,clock);
var financeRole=Guid.NewGuid();var branchReporter=Guid.NewGuid();var cityReporter=Guid.NewGuid();var globalReporter=Guid.NewGuid();
core.Users.AddRange(new[]{branchReporter,cityReporter,globalReporter}.Select(id=>new KafeUser
    {Id=id,UserName="phase10-finance-"+id.ToString("N"),TwoFactorEnabled=true}));
await core.SaveChangesAsync();
core.Add(new Microsoft.AspNetCore.Identity.IdentityRole<Guid>{Id=financeRole,Name="Synthetic reporting permission"});
core.Add(new RolePermission{RoleId=financeRole,PermissionKey="Reports.Branch"});
core.AddRange(new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=branchReporter,RoleId=financeRole,BranchId=b},
    new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=cityReporter,RoleId=financeRole,CityId=cityId},
    new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=globalReporter,RoleId=financeRole});
await core.SaveChangesAsync();
var finExpires=clock.GetUtcNow().AddHours(1);
var reporter=new OrganizationSessionPrincipal(branchReporter,finExpires);
var parts=await finReader.ReadAsync(reporter,day1.StartsUtc,day1.EndsUtc,branchScope);
Check(parts.Status==FinanceCategoryReadStatus.Allowed &&
    parts.Categories.Single(x=>x.CategoryId==revCategory).AmountRial==120_000 &&
    parts.Categories.Single(x=>x.CategoryId==expenseCategory).AmountRial==10_000 &&
    parts.Categories.Where(x=>x.Kind==1).Sum(x=>x.AmountRial)==branch1.Current.IncomeRial &&
    parts.Categories.Where(x=>x.Kind==2).Sum(x=>x.AmountRial)==branch1.Current.ExpenseRial,
    "scoped category report reconciles actual ledger and approved manual expenses without duplicate amounts");
var restricted=await finReader.ReadAsync(reporter,day1.StartsUtc,day1.EndsUtc,platformScope);
var otherCategoryReport=await finReader.ReadAsync(reporter,day1.StartsUtc,day1.EndsUtc,foreignScope);
var expiredReport=await finReader.ReadAsync(reporter with {ExpiresUtc=clock.GetUtcNow()},day1.StartsUtc,day1.EndsUtc,branchScope);
Check(restricted is {Status:FinanceCategoryReadStatus.Forbidden,Categories.Count:0} &&
    otherCategoryReport is {Status:FinanceCategoryReadStatus.Forbidden,Categories.Count:0} &&
    expiredReport is {Status:FinanceCategoryReadStatus.Forbidden,Categories.Count:0},
    "managed branch cannot inspect foreign branch or platform financial categories and expires on time");
var cityParts=await finReader.ReadAsync(new(cityReporter,finExpires),day1.StartsUtc,day1.EndsUtc,cityScope);
var cityBranch=await finReader.ReadAsync(new(cityReporter,finExpires),day1.StartsUtc,day1.EndsUtc,branchScope);
var platformParts=await finReader.ReadAsync(new(globalReporter,finExpires),day1.PriorStartsUtc,day1.EndsUtc,platformScope);
Check(cityParts.Status==FinanceCategoryReadStatus.Allowed && cityBranch.Status==FinanceCategoryReadStatus.Allowed &&
    platformParts.Status==FinanceCategoryReadStatus.Allowed &&
    platformParts.Categories.Any(x=>x.CategoryId is null && x.CategoryCode is null && x.Kind==1 && x.AmountRial!=0),
    "report respects city scope and keeps unclassified ledger movement visible without guessing a category");

var prompt=Guid.NewGuid();var provider=Guid.NewGuid();var otherRevision=Guid.NewGuid();
var modelTime=DateTimeOffset.Parse("2026-12-15T08:30:00Z");
var otherDay=new FakeClock(modelTime.AddDays(1));
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT v3.ModelPromptVersions(Id,Purpose,Revision,TemplateArtifactId,TemplateDigest,CreatedUtc)
        VALUES({prompt},1,1,{Guid.NewGuid()},HASHBYTES('SHA2_256','sandbox-template'),{modelTime});
    INSERT v3.ModelProviderRevisions(Id,BranchId,Purpose,ProviderCode,ModelCode,Revision,Priority,PromptVersionId,
        DailyRialCap,DailyUnitCap,MaxRialPerCall,RetentionDays,SandboxOnly)
        VALUES({provider},{b},1,'fixture-one','simulated/local',1,1,{prompt},100,100,100,30,1),
              ({otherRevision},{b},1,'fixture-two','simulated/backup',1,2,{prompt},100,100,100,30,1);
    """);
var meterBudget=new TrustedModelBudget(120,500);
var alpha=new SandboxModelAttempt(Guid.NewGuid(),60,70,SandboxModelOutcome.Succeeded,null);
var beta=alpha with {RequestId=Guid.NewGuid()};
await using var modelLeft=factory.CreateDbContext([]);
await using var modelRight=factory.CreateDbContext([]);
var outcomes=await Task.WhenAll(new SandboxModelMeter(modelLeft,new FakeClock(modelTime),meterBudget).RecordAsync(b,1,provider,alpha),
    new SandboxModelMeter(modelRight,new FakeClock(modelTime),meterBudget).RecordAsync(b,1,provider,beta));
Check(outcomes.Count(x=>x==SandboxModelMeterStatus.Recorded)==1 && outcomes.Count(x=>x==SandboxModelMeterStatus.BudgetExceeded)==1,
    "simultaneous synthetic attempts cannot bypass daily capacity");
var winnerAttempt=outcomes[0]==SandboxModelMeterStatus.Recorded?alpha:beta;
var meter=new SandboxModelMeter(db,new FakeClock(modelTime),meterBudget);
Check(await meter.RecordAsync(b,1,provider,winnerAttempt)==SandboxModelMeterStatus.Replayed &&
    await meter.RecordAsync(b,1,otherRevision,winnerAttempt)==SandboxModelMeterStatus.Changed &&
    await meter.RecordAsync(cafe,1,provider,winnerAttempt)==SandboxModelMeterStatus.UnknownProvider &&
    await meter.RecordAsync(b,2,provider,winnerAttempt)==SandboxModelMeterStatus.UnknownProvider,
    "synthetic meter checks scope and repeated event cannot move across adapters");
var invalid=winnerAttempt with {RequestId=Guid.NewGuid(),Outcome=SandboxModelOutcome.InvalidOutput,ErrorCode=null};
Check(await meter.RecordAsync(b,1,provider,invalid)==SandboxModelMeterStatus.Invalid,
    "failed mock attempt must carry a bounded error classification");
var inAnotherDay=new SandboxModelMeter(db,otherDay,meterBudget);
var failure=new SandboxModelAttempt(Guid.NewGuid(),30,50,SandboxModelOutcome.Unavailable,1);
Check(await inAnotherDay.RecordAsync(b,1,otherRevision,failure)==SandboxModelMeterStatus.Recorded &&
    await inAnotherDay.RecordAsync(b,1,provider,new(Guid.NewGuid(),1,1,SandboxModelOutcome.Succeeded,null))
        ==SandboxModelMeterStatus.BudgetExceeded,
    "UTC monthly spending cap applies across days and provider revisions, even for failed billable calls");
var nextMonth=new SandboxModelMeter(db,new FakeClock(DateTimeOffset.Parse("2027-01-01T00:00:00Z")),meterBudget);
Check(await nextMonth.RecordAsync(b,1,provider,new(Guid.NewGuid(),1,100,SandboxModelOutcome.Succeeded,null))
    ==SandboxModelMeterStatus.Recorded &&
    (await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM v3.ModelAttemptEvents WHERE ProviderRevisionId IN({provider},{otherRevision})").ToListAsync()).Single()==3,
    "new month clears budget for new calls without re-posting existing events");


var guard=new RestaurantModelSuggestionGuard(core,clock);
var q=new RestaurantModelCompareRequest(cityId,dayToCompare,start.AddHours(5),2,8_000_000,7_000_000);
var trustedOfferChoice=System.Text.Json.JsonSerializer.Serialize(new{action="compare",offerIds=new[]{offer.Id}});
var badPrice=System.Text.Json.JsonSerializer.Serialize(new{action="compare",offerIds=new[]{offer.Id},priceRial=1});
var fakeChoice=System.Text.Json.JsonSerializer.Serialize(new{action="compare",offerIds=new[]{Guid.NewGuid()}});
var paymentsBeforeModel=await core.Set<PurchasePayment>().CountAsync();

var purchaseGuide=new RestaurantPurchaseGuide(core,clock);
var guideCount=await core.Set<Purchase>().CountAsync();
var guidance=await purchaseGuide.FindAsync("برای ۲ نفر تا ۷۰۰۰۰۰ تومان",cityId,q.LocalDate,q.StartsUtc,q.NominalCreditRial);
Check(guidance.State==PurchaseGuidanceState.Options &&
      guidance.Offers.Any(x=>x.OfferId==offer.Id && x.IndicativeRial==6_400_000),
    "Persian purchase guidance returns only a verified offer and server-calculated price");
Check((await purchaseGuide.FindAsync("برای ۲ نفر تا ۱ تومان",cityId,q.LocalDate,q.StartsUtc,q.NominalCreditRial)).State==PurchaseGuidanceState.NothingVerified &&
      (await purchaseGuide.FindAsync("برای ۲ نفر تا ۷۰۰۰۰۰ تومان",cityId,q.LocalDate,q.StartsUtc.AddMinutes(1),q.NominalCreditRial)).State==PurchaseGuidanceState.NothingVerified &&
      (await purchaseGuide.FindAsync("برای ۲ نفر تا ۷۰۰۰۰۰ تومان",Guid.NewGuid(),q.LocalDate,q.StartsUtc,q.NominalCreditRial)).State==PurchaseGuidanceState.NothingVerified,
    "purchase guidance does not invent affordability, a time slot, or a city's offers");
Check((await purchaseGuide.FindAsync("برای ۲ نفر تا ۷۰۰۰۰۰ تومان؛ رزرو کن",cityId,q.LocalDate,q.StartsUtc,q.NominalCreditRial)).State==PurchaseGuidanceState.Clarify &&
      (await purchaseGuide.FindAsync("هر وقت شد",cityId,q.LocalDate,q.StartsUtc,q.NominalCreditRial)).State==PurchaseGuidanceState.Clarify &&
      (await purchaseGuide.FindAsync("۲ نفر با بودجه ۹۹۹۹۹۹۹۹۹ تومان",cityId,q.LocalDate,q.StartsUtc,q.NominalCreditRial)).State==PurchaseGuidanceState.Clarify &&
      await core.Set<Purchase>().CountAsync()==guideCount && await core.Set<PurchasePayment>().CountAsync()==paymentsBeforeModel,
    "purchase guidance ignores arbitrary commands and creates no purchase or payment");


await using (var selectionDb=new KafeDbContext(options))
await using (var selectionTx=await selectionDb.Database.BeginTransactionAsync())
{
    BranchOffer ExtraOffer(DateOnly day,TimeOnly from,TimeOnly until,int discount)=>new()
    {
        Id=Guid.NewGuid(), BranchId=b, DraftedById=offer.DraftedById, DiscountBasisPoints=discount,
        FirstLocalDate=day, LastLocalDate=day, StartsAtLocal=from, EndsAtLocal=until, QuotaPerWindow=2,
        OwnerApproval=ReviewState.Accepted, ManagerApproval=ReviewState.Accepted
    };
    var previous=q.LocalDate.AddDays(-1);
    var ineligible=Enumerable.Range(0,27).SelectMany(_=>new[]{
        ExtraOffer(previous,new(8,0),new(22,0),9000),
        ExtraOffer(q.LocalDate.AddDays(1),new(8,0),new(22,0),9000),
        ExtraOffer(q.LocalDate,new(8,0),new(10,0),9000),
        ExtraOffer(previous,new(23,0),new(15,30),9000)
    }).ToArray();
    // Starts at 15:30 Tehran time. Only the longer overnight offer extends past this boundary.
    var overnight=ExtraOffer(previous,new(23,0),new(16,0),2200);
    selectionDb.AddRange(ineligible);
    selectionDb.Add(overnight);
    await selectionDb.SaveChangesAsync();
    var selection=await new RestaurantPurchaseGuide(selectionDb,clock)
        .FindAsync("برای دو نفر تا ۷۰۰ هزار تومان",cityId,q.LocalDate,q.StartsUtc,q.NominalCreditRial);
    Check(selection.State==PurchaseGuidanceState.Options && selection.Offers.Any(x=>x.OfferId==offer.Id) &&
        selection.Offers.All(x=>!ineligible.Any(y=>y.Id==x.OfferId)),
        "higher-discount expired, future and wrong-hour inventory cannot crowd out an available offer");
    Check(selection.Offers.Any(x=>x.OfferId==overnight.Id && x.IndicativeRial==6_240_000) &&
        selection.Offers.All(x=>x.StartsUtc==q.StartsUtc),
        "previous-day overnight offer remains discoverable while its end boundary is excluded");
    await selectionTx.RollbackAsync();
}


var advice=await guard.ResolveAsync(q,trustedOfferChoice);
Check(advice.Status==ModelSuggestionStatus.Compared && advice.Offers.Single().IndicativeRial==6_400_000 &&
    advice.Offers.Single().DiscountBasisPoints==2000,"guard uses server price, discount, and available time for synthetic suggestion");
Check((await guard.ResolveAsync(q,badPrice)).Status==ModelSuggestionStatus.Rejected &&
    (await guard.ResolveAsync(q,"{\"action\":\"issue-refund\"}")).Status==ModelSuggestionStatus.Rejected &&
    (await guard.ResolveAsync(q,"{\"action\":\"handoff\",\"action\":\"compare\"}")).Status==ModelSuggestionStatus.Rejected,
    "invented price, mutation commands, and ambiguous model output are rejected");
Check((await guard.ResolveAsync(q,fakeChoice)).Status==ModelSuggestionStatus.NoVerifiedOffer &&
    (await guard.ResolveAsync(q with {CustomerBudgetRial=1},trustedOfferChoice)).Status==ModelSuggestionStatus.NoVerifiedOffer &&
    (await guard.ResolveAsync(q with {CityId=Guid.NewGuid()},trustedOfferChoice)).Status==ModelSuggestionStatus.NoVerifiedOffer &&
    (await guard.ResolveAsync(q with {StartsUtc=late.FromUtc},trustedOfferChoice)).Status==ModelSuggestionStatus.NoVerifiedOffer,
    "unlisted offers, budget overflow, foreign city and occupied table are not suggested");
Check((await guard.ResolveAsync(q,"{\"action\":\"handoff\"}")).Status==ModelSuggestionStatus.Handoff &&
    await core.Set<PurchasePayment>().CountAsync()==paymentsBeforeModel,
    "model handoff is an advisory result with no financial or order mutations");


await SyntheticFallbackProbe.Run(db,core,clock,b,prompt,q,trustedOfferChoice);

var originalAward=(await db.Database.SqlQueryRaw<AwardFixture>("""
    SELECT TOP(1) a.PurchaseId,a.PeriodId,a.ProgramId,a.BeneficiaryId,p.BranchId,a.RecordedUtc
    FROM v2.MarketerRewardEvents a JOIN v2.MarketerRewardPeriods p ON p.Id=a.PeriodId
    ORDER BY a.Id
    """).ToListAsync()).Single();
var awardFrom=day0.StartsUtc.AddDays(-30);
var awardUntil=day0.EndsUtc.AddDays(30);
var market=new RestaurantMarketerReportReader(db);
var originalSummary=await market.ReadAsync(originalAward.BeneficiaryId,originalAward.BranchId,awardFrom,awardUntil);
var additional=Guid.NewGuid();var declinedAward=Guid.NewGuid();
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT v2.MarketerRewardEvents(Id,ProgramId,PeriodId,BeneficiaryId,PurchaseId,EventKey,AwardKind,GrantedRial,RecordedUtc)
        VALUES({additional},{originalAward.ProgramId},{originalAward.PeriodId},{originalAward.BeneficiaryId},
            {originalAward.PurchaseId},CONCAT('phase10:award:',{additional}),1,1000,{originalAward.RecordedUtc}),
         ({declinedAward},{originalAward.ProgramId},{originalAward.PeriodId},{originalAward.BeneficiaryId},
            {originalAward.PurchaseId},CONCAT('phase10:award:',{declinedAward}),2,2000,{originalAward.RecordedUtc});
    INSERT v2.MarketerPayoutPreviewEvents(AwardId,Revision,RequestId,State,ReviewedBy,RecordedUtc)
        VALUES({additional},1,NEWID(),1,{owner},{originalAward.RecordedUtc}),
              ({additional},2,NEWID(),2,{owner},{originalAward.RecordedUtc}),
              ({declinedAward},1,NEWID(),1,{owner},{originalAward.RecordedUtc}),
              ({declinedAward},2,NEWID(),3,{owner},{originalAward.RecordedUtc});
    """);
var updatedSummary=await market.ReadAsync(originalAward.BeneficiaryId,originalAward.BranchId,awardFrom,awardUntil);
Check(updatedSummary.AttributedOrders==originalSummary.AttributedOrders &&
    updatedSummary.AttributedIncomeRial==originalSummary.AttributedIncomeRial &&
    updatedSummary.GrantedAwardsRial-originalSummary.GrantedAwardsRial==3000 &&
    updatedSummary.PaidPreviewRial-originalSummary.PaidPreviewRial==1000,
    "marketer awards are separate, do not multiply ledger income, and only successful previews count as paid previews");
var wrongMarketer=await market.ReadAsync(Guid.NewGuid(),originalAward.BranchId,awardFrom,awardUntil);
var wrongBranch=await market.ReadAsync(originalAward.BeneficiaryId,Guid.NewGuid(),awardFrom,awardUntil);
Check(wrongMarketer.AttributedOrders==0 && wrongBranch.AttributedOrders==0 &&
    wrongMarketer.GrantedAwardsRial==0 && wrongBranch.GrantedAwardsRial==0,
    "marketer scope does not include unrelated branches or marketers");


var rolloverPrompt=Guid.NewGuid();var quotaOld=Guid.NewGuid();var quotaNew=Guid.NewGuid();var unrelatedQuota=Guid.NewGuid();
var quotaTime=DateTimeOffset.Parse("2027-01-02T03:04:00Z");
var quotaClock=new FakeClock(quotaTime);
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT v3.ModelPromptVersions(Id,Purpose,Revision,TemplateArtifactId,TemplateDigest,CreatedUtc)
        VALUES({rolloverPrompt},2,2,{Guid.NewGuid()},HASHBYTES('SHA2_256','test-revision-budget'),{quotaTime});
    INSERT v3.ModelProviderRevisions(Id,BranchId,Purpose,ProviderCode,ModelCode,Revision,Priority,PromptVersionId,
        DailyRialCap,DailyUnitCap,MaxRialPerCall,RetentionDays,SandboxOnly)
        VALUES({quotaOld},{b},2,'fixture-cap','fixture:first',1,20,{rolloverPrompt},90,60,90,30,1),
              ({unrelatedQuota},{b},2,'fixture-other-cap','fixture:other',1,20,{rolloverPrompt},90,60,90,30,1);
    """);
var quotaMeter=new SandboxModelMeter(db,quotaClock,new(900,600));
var reserveQuota=new SyntheticModelBudget(db,quotaClock,new(900,600));
var spentOne=new SandboxModelAttempt(Guid.NewGuid(),25,25,SandboxModelOutcome.Succeeded,null);
Check(await quotaMeter.RecordAsync(b,2,quotaOld,spentOne)==SandboxModelMeterStatus.Recorded,
    "daily shared budget fixture records finalized usage");
var inFlight=await reserveQuota.ReserveAsync(b,2,quotaOld,Guid.NewGuid(),1,25,40);
Check(inFlight.Decision==SyntheticBudgetDecision.Reserved,"daily shared budget fixture keeps pending usage");
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT v3.ModelProviderRevisions(Id,BranchId,Purpose,ProviderCode,ModelCode,Revision,Priority,PromptVersionId,
        DailyRialCap,DailyUnitCap,MaxRialPerCall,RetentionDays,SandboxOnly)
    VALUES({quotaNew},{b},2,'fixture-cap','fixture:second',2,20,{rolloverPrompt},90,60,90,30,1)
    """);
Check(await quotaMeter.RecordAsync(b,2,quotaOld,spentOne)==SandboxModelMeterStatus.Replayed &&
      await quotaMeter.RecordAsync(b,2,quotaOld,spentOne with {RequestId=Guid.NewGuid()})==SandboxModelMeterStatus.UnknownProvider &&
      (await reserveQuota.ReserveAsync(b,2,quotaOld,Guid.NewGuid(),1,1,1)).Decision==SyntheticBudgetDecision.Invalid,
    "stale model revisions cannot start or record fresh usage but existing replay is preserved");
Check((await reserveQuota.ReserveAsync(b,2,quotaNew,Guid.NewGuid(),1,11,1)).Decision==SyntheticBudgetDecision.BudgetExceeded &&
      await quotaMeter.RecordAsync(b,2,quotaNew,spentOne with {RequestId=Guid.NewGuid(),Units=1,SimulatedRial=26})==SandboxModelMeterStatus.BudgetExceeded,
    "revision change does not reset daily units or costs, including in-flight usage");
Check((await reserveQuota.ReserveAsync(b,2,unrelatedQuota,Guid.NewGuid(),1,12,30)).Decision==SyntheticBudgetDecision.Reserved &&
      await reserveQuota.SettleAsync(b,inFlight.ReservationId,5,5,SandboxModelOutcome.Succeeded,null)==SyntheticBudgetDecision.Settled &&
      (await reserveQuota.ReserveAsync(b,2,quotaNew,Guid.NewGuid(),1,11,26)).Decision==SyntheticBudgetDecision.Reserved &&
      (await new SyntheticModelBudget(db,new FakeClock(quotaTime.AddDays(1)),new(900,600)).ReserveAsync(b,2,quotaNew,Guid.NewGuid(),1,60,90)).Decision==SyntheticBudgetDecision.Reserved,
    "provider scope, released reservations and new UTC day are correctly budgeted");

await ModelRoutingCatalogProbe.Run();

var supportPrompt=Guid.NewGuid();var supportArtifact=Guid.NewGuid();
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT v3.ModelPromptVersions(Id,Purpose,Revision,TemplateArtifactId,TemplateDigest,CreatedUtc)
        VALUES({supportPrompt},2,1,{supportArtifact},HASHBYTES('SHA2_256','sandbox-support-template'),{modelTime})
    """);
var cfgClock=new FakeClock(modelTime);
var scopedOwner=new OrganizationSessionPrincipal(owner,modelTime.AddMinutes(10));
var unscopedOwner=new OrganizationSessionPrincipal(cafeOwner,modelTime.AddMinutes(10));
var config=new SandboxRestaurantRouteSettings(db,cfgClock);
var setting=new RestaurantModelRouteDraft(b,RestaurantModelPurpose.Support,RestaurantModelProvider.LocalOllama,
    "local-fixture:test",supportPrompt,null,null,10,100,0,0,0);
Check(await config.SaveAsync(unscopedOwner,0,setting)==SandboxRouteWrite.Forbidden &&
      await config.SaveAsync(scopedOwner with {ExpiresUtc=modelTime},0,setting)==SandboxRouteWrite.Forbidden &&
      await config.SaveAsync(unscopedOwner,0,setting with {BranchId=cafe})==SandboxRouteWrite.Forbidden,
    "route settings reject expired and unrelated owners and non-restaurant branches");
Check(await config.SaveAsync(scopedOwner,0,setting with {PromptRevisionId=prompt})==SandboxRouteWrite.Invalid &&
      await config.SaveAsync(scopedOwner,0,setting with {PerCallRial=1})==SandboxRouteWrite.Invalid &&
      await config.SaveAsync(scopedOwner,0,setting with {Provider=RestaurantModelProvider.OpenAi})==SandboxRouteWrite.Invalid,
    "route settings reject wrong-purpose prompts, cost, and live models");
async Task<SandboxRouteWrite> RaceRoute(string model){
    await using var independent=factory.CreateDbContext([]);
    return await new SandboxRestaurantRouteSettings(independent,cfgClock).SaveAsync(scopedOwner,0,setting with {Model=model});
}
var raceRoutes=await Task.WhenAll(RaceRoute("fixture:first"),RaceRoute("fixture:second"));
Check(raceRoutes.Count(x=>x==SandboxRouteWrite.Saved)==1 && raceRoutes.Count(x=>x==SandboxRouteWrite.Conflict)==1 &&
      await config.SaveAsync(scopedOwner,1,setting)==SandboxRouteWrite.Saved &&
      (await config.ReadAsync(scopedOwner,b,RestaurantModelPurpose.Support)) is {Revision:2,Model:"local-fixture:test",DailyUnits:100} &&
      await config.ReadAsync(scopedOwner,b,RestaurantModelPurpose.Discovery)==null &&
      await config.ReadAsync(unscopedOwner,b,RestaurantModelPurpose.Support)==null,
    "route settings serialize concurrent revisions and re-read only the current scoped version");

var promptBinder=new SandboxPromptBinding(db,cfgClock);
async Task<string?> Bind(OrganizationSessionPrincipal actor, Guid branch, RestaurantModelPurpose purpose,
    Guid artifact, string template="sandbox-support-template", int budget=40)
    => await promptBinder.RehearseAsync(actor,branch,purpose,artifact,template,"synthetic customer input",12,budget);
var bound=await Bind(scopedOwner,b,RestaurantModelPurpose.Support,supportArtifact);
Check(bound is not null && bound.Contains("sandbox-support-template") && bound.Contains("local-fixture:test") &&
      !bound.Contains(supportArtifact.ToString()) && !bound.Contains(supportPrompt.ToString()),
    "approved fixture digest and scoped current route produce only a credential-free rehearsal");
Check(await Bind(scopedOwner,b,RestaurantModelPurpose.Support,supportArtifact,"sandbox-support-template ")==null &&
      await Bind(scopedOwner,b,RestaurantModelPurpose.Support,Guid.NewGuid())==null &&
      await Bind(scopedOwner,b,RestaurantModelPurpose.Discovery,supportArtifact)==null &&
      await Bind(scopedOwner,cafe,RestaurantModelPurpose.Support,supportArtifact)==null &&
      await Bind(unscopedOwner,b,RestaurantModelPurpose.Support,supportArtifact)==null &&
      await Bind(scopedOwner with {ExpiresUtc=modelTime},b,RestaurantModelPurpose.Support,supportArtifact)==null &&
      await Bind(scopedOwner,b,RestaurantModelPurpose.Support,supportArtifact,budget:101)==null,
    "prompt binding rejects changed bytes, wrong artifact, wrong scope, expired session and oversized reservation");

Check(await Bind(scopedOwner,b,RestaurantModelPurpose.Support,supportArtifact,"\uD800")==null &&
      await Bind(scopedOwner,b,RestaurantModelPurpose.Support,supportArtifact,new string('ش',2049))==null,
    "approved template encoding rejects malformed Unicode and the byte limit cannot be bypassed");

var supportAdapter=new RouteHelpAdapter(new("""{"action":"help","topic":"cancellation"}""",4,0));
var supportEngine=new RestaurantSyntheticModelFallback(db,core,cfgClock,new(0,1000),supportAdapter);
var supportKey=Guid.NewGuid();
var supportAdvice=await supportEngine.TrySupportAsync(b,supportKey,SandboxSupportTopic.Cancellation);
Check(supportAdvice.State==SyntheticSuggestionState.Advised && !supportAdvice.CanAct && !supportAdvice.HumanReview &&
      supportAdapter.Models.SequenceEqual(["local-fixture:test"]) &&
      (await supportEngine.TrySupportAsync(b,supportKey,SandboxSupportTopic.Cancellation)).State==SyntheticSuggestionState.Duplicate &&
      supportAdapter.Models.Count==1,"support uses the current owner-saved free revision and cannot repeat or execute a command");
var wrongSupport=new RouteHelpAdapter(new("""{"action":"help","topic":"cancellation","refundPercent":100}""",4,0));
var badSupportEngine=new RestaurantSyntheticModelFallback(db,core,cfgClock,new(0,1000),wrongSupport);
var rejectedHelp=await badSupportEngine.TrySupportAsync(b,Guid.NewGuid(),SandboxSupportTopic.Cancellation);
Check(rejectedHelp.HumanReview && rejectedHelp.State==SyntheticSuggestionState.Handoff && !rejectedHelp.CanAct &&
      await core.Set<PurchasePayment>().CountAsync()==paymentsBeforeModel,
    "support refuses fabricated refund rates and hands off without changing payments");


var invalidCurrent=Guid.NewGuid();
var placeholderSlot=Guid.NewGuid();
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT v3.ModelSecretSlots(Id,VaultKind,LocatorId) VALUES({placeholderSlot},1,{Guid.NewGuid()});
    INSERT v3.ModelProviderRevisions(Id,BranchId,Purpose,ProviderCode,ModelCode,Revision,Priority,PromptVersionId,
        SecretSlotId,DailyRialCap,DailyUnitCap,MaxRialPerCall,RetentionDays,SandboxOnly)
        VALUES({invalidCurrent},{b},2,'ollama','fixture:disallowed',3,0,{supportPrompt},{placeholderSlot},0,100,0,30,1);
    """);
var currentAdapter=new RouteHelpAdapter(new("""{"action":"help","topic":"cancellation"}""",4,0));
var currentEngine=new RestaurantSyntheticModelFallback(db,core,cfgClock,new(0,1000),currentAdapter);
var noSafeRoute=await currentEngine.TrySupportAsync(b,Guid.NewGuid(),SandboxSupportTopic.Cancellation);
Check(await config.ReadAsync(scopedOwner,b,RestaurantModelPurpose.Support)==null &&
    noSafeRoute.State==SyntheticSuggestionState.Handoff && noSafeRoute.HumanReview && currentAdapter.Models.Count==0 &&
    await config.SaveAsync(scopedOwner,2,setting)==SandboxRouteWrite.Conflict,
    "owner and support cannot revive an earlier revision when the latest model route is ineligible");
Check(await Bind(scopedOwner,b,RestaurantModelPurpose.Support,supportArtifact)==null,
    "approved prompt from an older revision cannot be replayed after its current route is disabled");

var forbiddenAttempt=new SandboxModelAttempt(Guid.NewGuid(),2,0,SandboxModelOutcome.Succeeded,null);
Check(await new SandboxModelMeter(db,cfgClock,new(0,1000)).RecordAsync(b,2,invalidCurrent,forbiddenAttempt)==SandboxModelMeterStatus.UnknownProvider &&
    !await db.Database.SqlQuery<int>($"""
        SELECT 1 AS [Value] FROM v3.ModelAttemptEvents WHERE RequestKey={forbiddenAttempt.RequestId}
        """).AnyAsync(),
    "direct synthetic meter refuses a revision with a protected secret slot");
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT v3.ModelProviderRevisions(Id,BranchId,Purpose,ProviderCode,ModelCode,Revision,Priority,PromptVersionId,
        DailyRialCap,DailyUnitCap,MaxRialPerCall,RetentionDays,SandboxOnly)
        VALUES(NEWID(),{b},2,'fixture-support-alternate','fixture:alternate',1,20,{supportPrompt},0,100,0,30,1);
    """);
Check((await currentEngine.TrySupportAsync(b,Guid.NewGuid(),SandboxSupportTopic.Cancellation)).State==SyntheticSuggestionState.Advised &&
    currentAdapter.Models.SequenceEqual(["fixture:alternate"]) &&
    await config.SaveAsync(scopedOwner,3,setting)==SandboxRouteWrite.Saved &&
    (await config.ReadAsync(scopedOwner,b,RestaurantModelPurpose.Support)) is {Revision:4,Model:"local-fixture:test"} &&
    (await currentEngine.TrySupportAsync(b,Guid.NewGuid(),SandboxSupportTopic.Cancellation)).State==SyntheticSuggestionState.Advised &&
    currentAdapter.Models.SequenceEqual(["fixture:alternate","local-fixture:test"]),
    "an independent eligible provider can help and an explicitly saved new valid revision restores the preferred route");


var naturalAdapter=new RouteHelpAdapter(new(trustedOfferChoice,4,0));
var naturalSettings=setting with {Purpose=RestaurantModelPurpose.Discovery,PromptRevisionId=prompt,Model="fixture:search",Priority=0,DailyUnits=60};
Check(await config.SaveAsync(scopedOwner,0,naturalSettings)==SandboxRouteWrite.Saved,"natural discovery has its own saved configuration");
var naturalSearch=new RestaurantSyntheticModelFallback(db,core,clock,new(10000,5000),naturalAdapter);
var searchKey=Guid.NewGuid();
var noIntent=await naturalSearch.TryNaturalDiscoveryAsync(b,searchKey,"رزرو کن",q.CityId,q.LocalDate,q.StartsUtc,q.NominalCreditRial);
var wrongCity=await naturalSearch.TryNaturalDiscoveryAsync(b,searchKey,"برای ۲ نفر تا ۷۰۰۰۰۰ تومان",Guid.NewGuid(),q.LocalDate,q.StartsUtc,q.NominalCreditRial);
Check(noIntent.State==SyntheticSuggestionState.Invalid && wrongCity.State==SyntheticSuggestionState.Invalid && naturalAdapter.Models.Count==0,
    "natural discovery does not call any adapter for unsupported commands or foreign city");
var naturalFound=await naturalSearch.TryNaturalDiscoveryAsync(b,searchKey,"برای ۲ نفر تا ۷۰۰٬۰۰۰ تومان",q.CityId,q.LocalDate,q.StartsUtc,q.NominalCreditRial);
Check(naturalFound.State==SyntheticSuggestionState.Compared && naturalFound.Offers.Single().IndicativeRial==6_400_000 &&
      naturalAdapter.Models.SequenceEqual(["fixture:search"]),
    "natural discovery uses the saved no-charge model and server-verified price and availability");
var tooCheap=await naturalSearch.TryNaturalDiscoveryAsync(b,Guid.NewGuid(),"برای ۲ نفر تا ۱ تومان",q.CityId,q.LocalDate,q.StartsUtc,q.NominalCreditRial);
Check(tooCheap.State==SyntheticSuggestionState.NoVerifiedOffer && await core.Set<PurchasePayment>().CountAsync()==paymentsBeforeModel,
    "natural discovery cannot bypass the customer's budget or create a payment");



await QueuePolicyProbe.Run(db,options,b,seat,cafe,jobClock);
await QuietDraftProbe.Run(db,options,b,cafe,owner,cafeOwner,clock);
await ModelDraftReviewProbe.Run(db,core,clock,b,owner,cafeOwner,cafe,offer.Id);

var testCategories = new (string Code, string Name, byte Kind, long Rial)[]{
    ("commission","Commission",1,111000),("ads","Advertising",1,73000),
    ("no-show","No-show share",1,53000),("manual-income","Manual income",1,13000),
    ("salary","Payroll",2,123000),("reward","Reward",2,21000),("fee","Gateway fee",2,8000),
    ("server","Hosting",2,17000),("sms","SMS",2,4000),("model","Model",2,9000),("map","Mapping",2,7000)
};
var feesBefore=await comparison.CompareDayAsync(dayToCompare,branchScope);
var cityFeesBefore=await comparison.CompareDayAsync(dayToCompare,cityScope);
foreach(var fee in testCategories)
{
    var category=Guid.NewGuid();var code="phase10-"+fee.Code;
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT v3.FinanceCategories(Id,Code,Name,Kind) VALUES({category},{code},{fee.Name},{fee.Kind});
        INSERT v3.FinanceManualItems(Id,RequestId,PeriodId,CategoryId,CategoryKind,CostCenterId,RecordedBy,ApprovedBy,OccurredUtc,AmountRial,State)
            VALUES(NEWID(),NEWID(),{financePeriod},{category},{fee.Kind},{center},{customers[0]},{customers[1]},{timeAt},{fee.Rial},2);
        """);
}
var feesAfter=await comparison.CompareDayAsync(dayToCompare,branchScope);
var cityFeesAfter=await comparison.CompareDayAsync(dayToCompare,cityScope);
var allParts=await finReader.ReadAsync(reporter,day1.StartsUtc,day1.EndsUtc,branchScope);
Check(testCategories.All(x=>allParts.Categories.Count(r=>r.CategoryCode=="phase10-"+x.Code&&r.Kind==x.Kind&&r.AmountRial==x.Rial)==1),
    "all four income and seven cost categories appear separately in the synthetic branch report");
var incomeChange=testCategories.Where(x=>x.Kind==1).Sum(x=>x.Rial);
var costsChange=testCategories.Where(x=>x.Kind==2).Sum(x=>x.Rial);
Check(feesAfter.Current.IncomeRial-feesBefore.Current.IncomeRial==incomeChange &&
    feesAfter.Current.ExpenseRial-feesBefore.Current.ExpenseRial==costsChange &&
    feesAfter.Current.ProfitRial-feesBefore.Current.ProfitRial==incomeChange-costsChange &&
    cityFeesAfter.Current.ProfitRial-cityFeesBefore.Current.ProfitRial==incomeChange-costsChange &&
    feesAfter.Current.BankNetRial==feesBefore.Current.BankNetRial&&feesAfter.Current.WalletLiabilityRial==null,
    "category additions reconcile branch and city profit without treating them as cash or client liabilities");



await ModelDispatchLedgerProbe.Run(factory,b,cafe);

public sealed record Fixture(Guid BranchId, Guid OwnerId, Guid SeatId, Guid CafeId, Guid CafeOwnerId);
public sealed class FakeClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow()=>now;
}














public sealed class ProbeCoreFactory(DbContextOptions<KafeDbContext> options):IDbContextFactory<KafeDbContext>
{
    public KafeDbContext CreateDbContext()=>new(options);
}







public sealed record AwardFixture(Guid PurchaseId,Guid PeriodId,Guid ProgramId,Guid BeneficiaryId,Guid BranchId,DateTimeOffset RecordedUtc);
