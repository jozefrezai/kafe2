using System.Security.Cryptography;
using Kafe2.Application.Fulfillment;
using Microsoft.AspNetCore.Identity;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

[Collection("Checkout serial ledger fixtures")]
public sealed class V1MixedPaymentAcceptanceLocalDbTests
{
    private const long WalletRial=3_000_000, GatewayRial=5_000_000, TotalRial=8_000_000, OpeningRial=4_000_000;

    private static async Task<(Guid Customer, Guid Wallet, Guid Gateway, Guid Clearing, CheckoutStarted Payment)> Begin(bool reviewOffer=false)
    {
        await using var db=Phase02SqlFixture.Context();
        var seed=await Phase02SqlFixture.AddOrderAsync(db);
        var now=Phase02SqlFixture.Noon;
        var branch=(await db.Branches.FindAsync(seed.Branch))!;
        branch.BusinessReview=branch.OwnerAcceptance=branch.MapReview=ReviewState.Accepted;
        branch.Latitude=28.9m; branch.Longitude=50.8m;
        var offer=await db.Set<BranchOffer>().SingleAsync(x=>x.BranchId==seed.Branch);
        offer.OwnerApproval=offer.ManagerApproval=ReviewState.Accepted;
        offer.DiscountBasisPoints=2000;
        offer.QuotaPerWindow=2;
        offer.EndsAtLocal=new TimeOnly(17,0);
        var seat=await db.SeatResources.SingleAsync(x=>x.BranchId==seed.Branch);
        async Task<LedgerAccount> Ledger(LedgerAccountKind kind)
        {
            var a=await db.Set<LedgerAccount>().SingleOrDefaultAsync(x=>x.Kind==kind);
            if(a is not null)return a;
            a=new LedgerAccount {Id=Guid.NewGuid(),Kind=kind};
            db.Add(a);
            return a;
        }
        var gateway=await Ledger(LedgerAccountKind.GatewayClearing);
        var clearing=await Ledger(LedgerAccountKind.OrderPrepayment);
        var wallet=new LedgerAccount {Id=Guid.NewGuid(),Kind=LedgerAccountKind.CustomerWallet,CustomerId=seed.Other};
        var deposit=new LedgerDocument {Id=Guid.NewGuid(),EventKey=$"fixture:v1:mixed:opening:{wallet.Id:N}",CreatedUtc=now.AddDays(-1)};
        db.AddRange(wallet,deposit,
            new LedgerEntry {DocumentId=deposit.Id,LineNumber=1,AccountId=gateway.Id,Side=EntrySide.Debit,AmountRial=OpeningRial},
            new LedgerEntry {DocumentId=deposit.Id,LineNumber=2,AccountId=wallet.Id,Side=EntrySide.Credit,AmountRial=OpeningRial},
            new OperatingHours {Id=Guid.NewGuid(),BranchId=seed.Branch,Weekday=DayOfWeek.Monday,OpensAt=new(8,0),ClosesAt=new(17,0)});
        await db.SaveChangesAsync();

        var clock=new Phase02SqlFixture.FixedClock(now);

        var selectedOffer=offer.Id;
        if(reviewOffer)
        {
            var reviewer=new KafeUser {Id=Guid.NewGuid()};
            var reviewRole=new IdentityRole<Guid> {Id=Guid.NewGuid()};
            if(!await db.Set<Permission>().AnyAsync(x=>x.Key=="Offers.Review"))
                db.Add(new Permission {Key="Offers.Review"});
            db.AddRange(reviewer,reviewRole,new RolePermission {RoleId=reviewRole.Id,PermissionKey="Offers.Review"},
                new ScopedRoleAssignment {Id=Guid.NewGuid(),RoleId=reviewRole.Id,UserId=reviewer.Id,BranchId=seed.Branch});
            await db.SaveChangesAsync();
            var activeDay=DateOnly.FromDateTime(now.DateTime);
            var proposed=new OfferDraft(seed.Branch,activeDay,activeDay,new(8,0),new(17,0),2000,4);
            var rule=new OfferLimits(1000,8000);
            await using var draft=Phase02SqlFixture.Context();
            Assert.Equal(OfferWriteOutcome.Invalid,(await new OfferWorkflow(draft,clock)
                .DraftAsync(seed.Owner,proposed with {DiscountBasisPoints=900},rule)).Outcome);
            var creation=await new OfferWorkflow(draft,clock).DraftAsync(seed.Owner,proposed,rule);
            Assert.Equal(OfferWriteOutcome.Created,creation.Outcome);
            selectedOffer=creation.OfferId!.Value;
            await using var earlyReview=Phase02SqlFixture.Context();
            Assert.Equal(OfferWriteOutcome.OutOfOrder,await new OfferWorkflow(earlyReview,clock)
                .ManagerReviewAsync(reviewer.Id,selectedOffer,ManagerOfferCommand.Approve));
            await using var earlyPurchase=Phase02SqlFixture.Context();
            var provisional=new CheckoutStartRequest(Guid.NewGuid(),seed.Branch,selectedOffer,seat.Id,now.AddHours(2),2,
                PurchaseKind.PrepaidCredit,10_000_000,null,WalletRial);
            Assert.Equal(CheckoutStartOutcome.OfferUnavailable,(await new CheckoutStarter(earlyPurchase,clock)
                .StartAsync(seed.Other,provisional)).Outcome);
            await using var ownerReview=Phase02SqlFixture.Context();
            Assert.Equal(OfferWriteOutcome.Updated,await new OfferWorkflow(ownerReview,clock).OwnerReviewAsync(seed.Owner,selectedOffer,true));
            await using var managerReview=Phase02SqlFixture.Context();
            Assert.Equal(OfferWriteOutcome.Updated,await new OfferWorkflow(managerReview,clock)
                .ManagerReviewAsync(reviewer.Id,selectedOffer,ManagerOfferCommand.Approve));
        }

        var input=new CheckoutStartRequest(Guid.NewGuid(),seed.Branch,selectedOffer,seat.Id,now.AddHours(2),2,
            PurchaseKind.PrepaidCredit,10_000_000,null,WalletRial);

        await using var first=Phase02SqlFixture.Context();
        var payment=await new CheckoutStarter(first,clock).StartAsync(seed.Other,input);
        Assert.Equal(CheckoutStartOutcome.Started,payment.Outcome);
        Assert.Equal(TotalRial,payment.TotalRial);
        Assert.Equal(GatewayRial,payment.GatewayRial);
        await using var retry=Phase02SqlFixture.Context();
        var duplicate=await new CheckoutStarter(retry,clock).StartAsync(seed.Other,input);
        Assert.Equal(CheckoutStartOutcome.Replayed,duplicate.Outcome);
        Assert.Equal(payment.PaymentId,duplicate.PaymentId);
        await using var read=Phase02SqlFixture.Context();
        var before=(await new CustomerWalletReader(read).ReadAsync(seed.Other))!;
        Assert.Equal(OpeningRial,before.BalanceRial);
        Assert.Equal(WalletRial,before.ReservedRial);
        Assert.Equal(OpeningRial-WalletRial,before.AvailableRial);
        Assert.Equal(1,await read.Set<WalletHold>().CountAsync(h=>h.PaymentId==payment.PaymentId));
        return (seed.Other,wallet.Id,gateway.Id,clearing.Id,payment);
    }

    [LocalDbFact]
    public async Task ExactlyThreeHundredPlusFiveHundredIsPostedOnceAfterVerifiedReply()
    {
        var test=await Begin();
        var now=Phase02SqlFixture.Noon;
        var clock=new Phase02SqlFixture.FixedClock(now);
        await using var db=Phase02SqlFixture.Context();
        var attempt=new GatewayAttempt {Id=Guid.NewGuid(),PaymentId=test.Payment.PaymentId!.Value,
            ProviderCode="fixture-v1-mixed",RequestReference=Guid.NewGuid().ToString("N"),State=PaymentState.Verifying,StartedUtc=now};
        db.Add(attempt);
        await db.SaveChangesAsync();
        var config=new TrustedGatewayConfiguration(attempt.ProviderCode,"fixture-merchant",GatewayMoneyUnit.Toman);
        var proof=new VerifiedBankReply(attempt.ProviderCode,attempt.RequestReference,config.MerchantPublicId,
            BankReplyKind.Received,new(500_000,GatewayMoneyUnit.Toman),Guid.NewGuid().ToString("N"));
        await using var pending=Phase02SqlFixture.Context();
        Assert.Equal(CheckoutReconciliationOutcome.AwaitBankFunds,
            (await new CheckoutReconciliationWriter(pending,clock).ReconcileInitialAsync(attempt.PaymentId)).Outcome);
        await using var bank1=Phase02SqlFixture.Context();
        await using var bank2=Phase02SqlFixture.Context();
        var proofs=await Task.WhenAll(new GatewayReceiptWriter(bank1,clock).ApplyInquiryAsync(attempt.Id,config,proof),
            new GatewayReceiptWriter(bank2,clock).ApplyInquiryAsync(attempt.Id,config,proof));
        Assert.Single(proofs,p=>p==ReceiptWriteOutcome.ReceiptedOnce);
        Assert.Single(proofs,p=>p==ReceiptWriteOutcome.Replayed);
        await using var post1=Phase02SqlFixture.Context();
        await using var post2=Phase02SqlFixture.Context();
        var posts=await Task.WhenAll(new CheckoutReconciliationWriter(post1,clock).ReconcileInitialAsync(attempt.PaymentId),
            new CheckoutReconciliationWriter(post2,clock).ReconcileInitialAsync(attempt.PaymentId));
        var paid=Assert.Single(posts,p=>p.Outcome==CheckoutReconciliationOutcome.Confirmed);
        Assert.Equal(paid.JournalId,Assert.Single(posts,p=>p.Outcome==CheckoutReconciliationOutcome.Replayed).JournalId);
        await using var check=Phase02SqlFixture.Context();
        var ledger=await check.Set<LedgerEntry>().Where(x=>x.DocumentId==paid.JournalId).ToListAsync();
        Assert.Equal(3,ledger.Count);
        Assert.Equal(WalletRial,Assert.Single(ledger,x=>x.AccountId==test.Wallet&&x.Side==EntrySide.Debit).AmountRial);
        Assert.Equal(GatewayRial,Assert.Single(ledger,x=>x.AccountId==test.Gateway&&x.Side==EntrySide.Debit).AmountRial);
        Assert.Equal(TotalRial,Assert.Single(ledger,x=>x.AccountId==test.Clearing&&x.Side==EntrySide.Credit).AmountRial);
        Assert.Equal(BookingState.Confirmed,(await check.Bookings.FindAsync(test.Payment.BookingId))!.State);
        var wallet=(await new CustomerWalletReader(check).ReadAsync(test.Customer))!;
        Assert.Equal(OpeningRial-WalletRial,wallet.BalanceRial);
        Assert.Equal(0,wallet.ReservedRial);
        Assert.Equal(1,await check.Set<LedgerDocument>().CountAsync(x=>x.EventKey==$"checkout:initial:{attempt.PaymentId:N}"));
        Assert.False(await check.Set<PaymentRefund>().AnyAsync(x=>x.PaymentId==attempt.PaymentId));
    }

    [LocalDbFact]
    public async Task DefinitiveDeclineReleasesWalletOnceButUncertainBankDoesNot()
    {
        var test=await Begin();
        var now=Phase02SqlFixture.Noon;
        var expired=new Phase02SqlFixture.FixedClock(now.AddMinutes(10));
        await using var db=Phase02SqlFixture.Context();
        var attempt=new GatewayAttempt {Id=Guid.NewGuid(),PaymentId=test.Payment.PaymentId!.Value,
            ProviderCode="fixture-v1-mixed",RequestReference=Guid.NewGuid().ToString("N"),State=PaymentState.Verifying,StartedUtc=now};
        db.Add(attempt);
        await db.SaveChangesAsync();
        await using var waiting=Phase02SqlFixture.Context();
        Assert.Equal(HoldExpiryOutcome.AwaitBankInquiry,await new HoldExpiryWriter(waiting,expired).TryExpireAsync(test.Payment.BookingId!.Value));
        var config=new TrustedGatewayConfiguration(attempt.ProviderCode,"fixture-merchant",GatewayMoneyUnit.Rial);
        var decline=new VerifiedBankReply(attempt.ProviderCode,attempt.RequestReference,config.MerchantPublicId,
            BankReplyKind.Declined,new(GatewayRial,GatewayMoneyUnit.Rial),Guid.NewGuid().ToString("N"));
        await using var bank=Phase02SqlFixture.Context();
        Assert.Equal(ReceiptWriteOutcome.DefinitivelyDeclined,
            await new GatewayReceiptWriter(bank,expired).ApplyInquiryAsync(attempt.Id,config,decline));
        await using var sweep1=Phase02SqlFixture.Context();
        await using var sweep2=Phase02SqlFixture.Context();
        var sweeps=await Task.WhenAll(new HoldExpiryWriter(sweep1,expired).TryExpireAsync(test.Payment.BookingId.Value),
            new HoldExpiryWriter(sweep2,expired).TryExpireAsync(test.Payment.BookingId.Value));
        Assert.Single(sweeps,x=>x==HoldExpiryOutcome.Expired);
        Assert.Single(sweeps,x=>x==HoldExpiryOutcome.AlreadyExpired);
        await using var check=Phase02SqlFixture.Context();
        var wallet=(await new CustomerWalletReader(check).ReadAsync(test.Customer))!;
        Assert.Equal(OpeningRial,wallet.BalanceRial);
        Assert.Equal(OpeningRial,wallet.AvailableRial);
        Assert.Equal(0,wallet.ReservedRial);
        var hold=await check.Set<WalletHold>().SingleAsync(x=>x.PaymentId==attempt.PaymentId);
        Assert.Equal(expired.GetUtcNow(),hold.ReleasedUtc);
        Assert.Null(hold.ResolutionDocumentId);
        Assert.Equal(BookingState.Expired,(await check.Bookings.FindAsync(test.Payment.BookingId))!.State);
        Assert.Equal(1,await check.Set<OutboxEvent>().CountAsync(x=>x.EventKey==$"booking-hold-expired:{test.Payment.BookingId:N}"));
        Assert.False(await check.Set<LedgerDocument>().AnyAsync(x=>x.EventKey==$"checkout:initial:{attempt.PaymentId:N}"));
        Assert.False(await check.Set<PaymentRefund>().AnyAsync(x=>x.PaymentId==attempt.PaymentId));
    }


    private sealed class Factory : IDbContextFactory<KafeDbContext>
    {
        public KafeDbContext CreateDbContext()=>Phase02SqlFixture.Context();
    }

    [LocalDbFact]
    public async Task PaidOrderWalksThroughVisitIncreaseDisputeCorrectionWalletAndOnePayout()
    {
        var test=await Begin(reviewOffer:true);
        var factory=new Factory();
        var now=Phase02SqlFixture.Noon;
        var checkout=new CheckoutSandboxFlow(factory,new Phase02SqlFixture.FixedClock(now));
        var bankIntent=await checkout.BeginAsync(test.Customer,test.Payment.PaymentId!.Value);
        Assert.Equal(SandboxCheckoutOutcome.Ready,bankIntent.Outcome);
        Assert.Equal(CheckoutReconciliationOutcome.Confirmed,(await checkout.RespondAsync(test.Customer,bankIntent.AttemptId!.Value,BankReplyKind.Received)).Reconciliation);
        await using var db=Phase02SqlFixture.Context();
        var booking=(await db.Bookings.FindAsync(test.Payment.BookingId))!;
        var purchase=await db.Set<Purchase>().SingleAsync(x=>x.BookingId==booking.Id);
        var owner=await (from b in db.Branches join business in db.Businesses on b.BusinessId equals business.Id
            where b.Id==booking.BranchId select business.OwnerId).SingleAsync();
        var manager=new KafeUser {Id=Guid.NewGuid()};
        var role=new IdentityRole<Guid> {Id=Guid.NewGuid()};
        if(!await db.Set<Permission>().AnyAsync(x=>x.Key=="Invoices.Resolve"))
            db.Add(new Permission {Key="Invoices.Resolve"});
        var at=booking.StartsUtc.AddMinutes(2);
        var arrived=new Phase02SqlFixture.FixedClock(at);
        var code=RandomNumberGenerator.GetInt32(1_000_000).ToString("D6",System.Globalization.CultureInfo.InvariantCulture);
        var hashes=new VisitCredentialHasher(RandomNumberGenerator.GetBytes(32));
        db.AddRange(manager,role,new RolePermission {RoleId=role.Id,PermissionKey="Invoices.Resolve"},
            new ScopedRoleAssignment {Id=Guid.NewGuid(),RoleId=role.Id,UserId=manager.Id,BranchId=booking.BranchId},
            new EntryCredential {Id=Guid.NewGuid(),BookingId=booking.Id,Kind=EntryCredentialKind.ShortCode,
                SecretDigest=hashes.Digest(booking.Id,EntryCredentialKind.ShortCode,code),ExpiresUtc=booking.VisitEndsUtc},
            new LedgerAccount {Id=Guid.NewGuid(),Kind=LedgerAccountKind.BranchPayable,BranchId=booking.BranchId});
        if(!await db.Set<LedgerAccount>().AnyAsync(x=>x.Kind==LedgerAccountKind.PlatformRevenue))
            db.Add(new LedgerAccount {Id=Guid.NewGuid(),Kind=LedgerAccountKind.PlatformRevenue});
        await db.SaveChangesAsync();

        await using var visit=Phase02SqlFixture.Context();
        Assert.Equal(EntryOutcome.Recorded,await new VisitEntryWriter(visit,arrived,hashes)
            .RecordAsync(owner,booking.BranchId,booking.Id,EntryCredentialKind.ShortCode,code,new()));
        const long extraNominal=1_000_000, extraPaid=800_000, consumed=8_000_000, returnRial=2_400_000, branchDue=5_888_000;
        var increase=new OnsiteIncreasePolicy(true,1,extraNominal,30,2000);
        await using var add=Phase02SqlFixture.Context();
        var request=Guid.NewGuid();
        var intent=await new OnsiteIncreaseWriter(add,arrived,increase).StartAsync(test.Customer,purchase.Id,request,extraNominal);
        Assert.Equal(OnsiteIncreaseOutcome.Started,intent.Outcome);
        Assert.Equal(extraPaid,intent.GatewayRial);
        await using var increased=Phase02SqlFixture.Context();
        var gatewayReply=new VerifiedBankReply("synthetic-onsite",intent.PaymentId!.Value.ToString("N"),
            "synthetic-cafe",BankReplyKind.Received,new(extraPaid,GatewayMoneyUnit.Rial),"fake-onsite-"+request.ToString("N"));
        Assert.Equal(ReceiptWriteOutcome.ReceiptedOnce,await new GatewayReceiptWriter(increased,arrived)
            .ApplyInquiryAsync(intent.AttemptId!.Value,new("synthetic-onsite","synthetic-cafe",GatewayMoneyUnit.Rial),gatewayReply));
        await using var events=Phase02SqlFixture.Context();
        var received=await events.Set<OutboxEvent>().SingleAsync(e=>e.EventKey==$"gateway-funds-observed:{intent.AttemptId:N}");
        Assert.Equal(InitialReceiptPumpOutcome.Posted,await new InitialGatewayReceiptPump(factory,arrived).RunOneAsync(received.Id));

        var issuedAt=booking.StartsUtc.AddMinutes(40);
        var issueClock=new Phase02SqlFixture.FixedClock(issuedAt);
        var deadlines=new InvoiceDeadlines();
        await using var issue=Phase02SqlFixture.Context();
        var invoice=await new InvoiceIssueWriter(issue,issueClock).IssueAsync(owner,purchase.Id,Guid.NewGuid(),9_000_000,false,deadlines);
        Assert.Equal(InvoiceIssueOutcome.Issued,invoice.Outcome);
        var firstId=invoice.InvoiceId!.Value;
        var objection=new Phase02SqlFixture.FixedClock(issuedAt.AddHours(12).AddSeconds(-1));
        await using var dispute=Phase02SqlFixture.Context();
        Assert.Equal(InvoiceTransition.Recorded,await new InvoiceLifecycleWriter(dispute,objection)
            .DisputeAsync(purchase.Id,firstId,test.Customer,"Synthetic invoice amount dispute"));
        var due=new Phase02SqlFixture.FixedClock(issuedAt.AddHours(12));
        var oldWorker=new InvoiceJobWorker(factory,due);
        Assert.Equal(InvoiceJobOutcome.Disputed,await oldWorker.RunForInvoiceAsync(firstId)); // reminder
        // The automatic close races with the correction below.
        await using var stopped=Phase02SqlFixture.Context();
        Assert.Equal(SettlementQueueOutcome.Disputed,(await new SettlementQueueWriter(stopped,due)
            .QueueWithSimulatedProofAsync(firstId,null)).Outcome);
        Assert.False(await stopped.Set<LedgerDocument>().AnyAsync(x=>x.EventKey==$"invoice:close:{firstId:N}"));

        var correction=Guid.NewGuid();
        await using var amend=Phase02SqlFixture.Context();

        var correcting=new InvoiceIssueWriter(amend,due).IssueAsync(manager.Id,purchase.Id,correction,consumed,true,deadlines);
        var closing=oldWorker.RunForInvoiceAsync(firstId);
        await Task.WhenAll(correcting,closing);
        var corrected=await correcting;
        Assert.Contains(await closing,new[]{InvoiceJobOutcome.Disputed,InvoiceJobOutcome.AlreadyHandled});

        Assert.Equal(InvoiceIssueOutcome.Issued,corrected.Outcome);
        Assert.Equal(2,corrected.Revision);
        var revisedId=corrected.InvoiceId!.Value;
        await using var amendReplay=Phase02SqlFixture.Context();
        Assert.Equal(InvoiceIssueOutcome.Replayed,(await new InvoiceIssueWriter(amendReplay,due)
            .IssueAsync(manager.Id,purchase.Id,correction,consumed,true,deadlines)).Outcome);
        await using var approve=Phase02SqlFixture.Context();
        Assert.Equal(InvoiceTransition.Recorded,await new InvoiceLifecycleWriter(approve,due).AcceptAsync(purchase.Id,revisedId,test.Customer));
        await using var close=Phase02SqlFixture.Context();
        var closed=await new OrderFinalizationWriter(close,due).PostFinalInvoiceAsync(revisedId);
        Assert.Equal(OrderClosingOutcome.Posted,closed.Outcome);
        Assert.Equal(returnRial,closed.Split!.Value.WalletReturnRial);
        Assert.Equal(branchDue,closed.Split.Value.BranchRial);
        Assert.Equal(512_000,closed.Split.Value.PlatformRial);

        var paidAt=new Phase02SqlFixture.FixedClock(due.GetUtcNow().AddMinutes(30));
        var funds=new SimulatedTreasuryProof("synthetic-clearing-"+purchase.Id.ToString("N"),TotalRial+extraPaid,paidAt.GetUtcNow());
        await using var clearing=Phase02SqlFixture.Context();
        var bankAccount=await clearing.Set<LedgerAccount>().SingleOrDefaultAsync(x=>x.Kind==LedgerAccountKind.Bank);
        if(bankAccount is null)clearing.Add(bankAccount=new LedgerAccount {Id=Guid.NewGuid(),Kind=LedgerAccountKind.Bank});
        var doc=new LedgerDocument {Id=Guid.NewGuid(),PurchaseId=purchase.Id,EventKey=$"fixture:v1:treasury:{purchase.Id:N}",CreatedUtc=paidAt.GetUtcNow()};
        clearing.AddRange(doc,new LedgerEntry {DocumentId=doc.Id,LineNumber=1,AccountId=bankAccount.Id,Side=EntrySide.Debit,AmountRial=GatewayRial+extraPaid+OpeningRial},
            new LedgerEntry {DocumentId=doc.Id,LineNumber=2,AccountId=test.Gateway,Side=EntrySide.Credit,AmountRial=GatewayRial+extraPaid+OpeningRial});
        await clearing.SaveChangesAsync();
        await using var settle=Phase02SqlFixture.Context();
        var queued=await new SettlementQueueWriter(settle,paidAt).QueueWithSimulatedProofAsync(revisedId,funds);
        Assert.Equal(SettlementQueueOutcome.Queued,queued.Outcome);
        Assert.Equal(branchDue,queued.AmountRial);
        var payout=queued.SettlementId!.Value;
        Assert.Equal(SettlementJobOutcome.Processed,await new SimulatedSettlementJobWorker(factory,paidAt).RunOneAsync(payout));
        await using var payoutRead=Phase02SqlFixture.Context();
        var sent=(await payoutRead.Set<SettlementRequest>().FindAsync(payout))!;
        var unknown=new SyntheticPayoutEvidence(sent.IdempotencyKey,branchDue,SyntheticPayoutState.Unknown,null,paidAt.GetUtcNow());
        await using var observe=Phase02SqlFixture.Context();
        Assert.Equal(SettlementTransferOutcome.Unknown,await new SimulatedSettlementTransferWriter(observe,paidAt).ObserveInquiryAsync(payout,unknown));
        await using var restarted=Phase02SqlFixture.Context();
        Assert.Equal(SettlementTransferOutcome.Replayed,await new SimulatedSettlementTransferWriter(restarted,paidAt).DispatchAsync(payout));
        var receipt=unknown with {State=SyntheticPayoutState.Paid,ProviderReference="synthetic-payout-"+payout.ToString("N")};
        await using var observed=Phase02SqlFixture.Context();
        await using var replay=Phase02SqlFixture.Context();
        var results=await Task.WhenAll(new SimulatedSettlementTransferWriter(observed,paidAt).ObserveInquiryAsync(payout,receipt),
            new SimulatedSettlementTransferWriter(replay,paidAt).ObserveInquiryAsync(payout,receipt));
        Assert.Single(results,x=>x==SettlementTransferOutcome.Paid);
        Assert.Single(results,x=>x==SettlementTransferOutcome.Replayed);
        await using var end=Phase02SqlFixture.Context();
        Assert.Equal(InvoiceState.Superseded,(await end.Set<PurchaseInvoice>().FindAsync(firstId))!.State);
        Assert.Equal(9_000_000,(await end.Set<PurchaseInvoice>().FindAsync(firstId))!.NominalRial);
        Assert.Equal(SettlementState.Paid,(await end.Set<SettlementRequest>().FindAsync(payout))!.State);
        Assert.Equal(1,await end.Set<LedgerDocument>().CountAsync(x=>x.EventKey==$"settlement-simulated-paid:{payout:N}"));
        var wallet=(await new CustomerWalletReader(end).ReadAsync(test.Customer))!;
        Assert.Equal(OpeningRial-WalletRial+returnRial,wallet.BalanceRial);
        Assert.Equal(0,wallet.ReservedRial);
        var ids=await end.Set<LedgerDocument>().Where(x=>x.PurchaseId==purchase.Id).Select(x=>x.Id).ToListAsync();
        var lines=await end.Set<LedgerEntry>().Where(x=>ids.Contains(x.DocumentId)).ToListAsync();
        Assert.All(lines.GroupBy(x=>x.DocumentId),g=>Assert.Equal(g.Where(x=>x.Side==EntrySide.Debit).Sum(x=>x.AmountRial),
            g.Where(x=>x.Side==EntrySide.Credit).Sum(x=>x.AmountRial)));
    }



    [LocalDbFact]
    public async Task FortyEightHourSettlementDelayIsMarkedWithoutFakePayment()
    {
        await using var db=Phase02SqlFixture.Context();
        var data=await Phase02SqlFixture.AddOrderAsync(db);
        var now=Phase02SqlFixture.Noon;
        var obligation=new LedgerDocument {Id=Guid.NewGuid(),PurchaseId=data.Purchase,EventKey=$"fixture:v1:delay:{data.Purchase:N}",CreatedUtc=now};
        var payout=new SettlementRequest {Id=Guid.NewGuid(),PurchaseId=data.Purchase,ObligationDocumentId=obligation.Id,
            AmountRial=950_000,State=SettlementState.Queued,EligibleUtc=now,IdempotencyKey=$"fixture-delay:{obligation.Id:N}"};
        db.AddRange(obligation,payout,new ScheduledJob {Id=Guid.NewGuid(),JobKey=$"settlement-sandbox-dispatch:{payout.Id:N}",
            Kind="settlement-sandbox-dispatch",State=JobState.Pending,TargetId=payout.Id,NextAttemptUtc=now});
        await db.SaveChangesAsync();
        var after=new Phase02SqlFixture.FixedClock(now.AddHours(48));
        Assert.Equal(SettlementJobOutcome.NeedsReview,await new SimulatedSettlementJobWorker(new Factory(),after).RunOneAsync(payout.Id));
        Assert.Equal(SettlementJobOutcome.NoDueJob,await new SimulatedSettlementJobWorker(new Factory(),after).RunOneAsync(payout.Id));
        await using var check=Phase02SqlFixture.Context();
        var job=await check.Set<ScheduledJob>().SingleAsync(x=>x.TargetId==payout.Id);
        Assert.Equal(JobState.AttentionRequired,job.State);
        var blocked=(await check.Set<SettlementRequest>().FindAsync(payout.Id))!;
        Assert.Equal(SettlementState.Queued,blocked.State);
        Assert.Null(blocked.SentUtc);
        Assert.Null(blocked.ConfirmedUtc);
        Assert.False(await check.Set<LedgerDocument>().AnyAsync(x=>x.EventKey==$"settlement-simulated-paid:{payout.Id:N}"));
    }



    [LocalDbFact]
    public async Task TransferredBookingInvalidatesOldCodeAndZeroUseReturnsFundsOnlyToRecipient()
    {
        var test=await Begin();
        var factory=new Factory();
        var checkoutClock=new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon);
        var sandbox=new CheckoutSandboxFlow(factory,checkoutClock);
        var intent=await sandbox.BeginAsync(test.Customer,test.Payment.PaymentId!.Value);
        Assert.Equal(SandboxCheckoutOutcome.Ready,intent.Outcome);
        Assert.Equal(CheckoutReconciliationOutcome.Confirmed,(await sandbox.RespondAsync(test.Customer,intent.AttemptId!.Value,BankReplyKind.Received)).Reconciliation);
        await using var db=Phase02SqlFixture.Context();
        var booking=(await db.Bookings.FindAsync(test.Payment.BookingId))!;
        var purchase=await db.Set<Purchase>().SingleAsync(x=>x.BookingId==booking.Id);
        var owner=await (from b in db.Branches join business in db.Businesses on b.BusinessId equals business.Id
            where b.Id==booking.BranchId select business.OwnerId).SingleAsync();
        const string recipientPhone="+15550100019";
        var recipient=new KafeUser {Id=Guid.NewGuid(),PhoneNumber=recipientPhone,PhoneNumberConfirmed=true};
        var hashes=new VisitCredentialHasher(RandomNumberGenerator.GetBytes(32));
        var linkKey=RandomNumberGenerator.GetBytes(32);
        var oldCode=RandomNumberGenerator.GetInt32(1_000_000).ToString("D6",System.Globalization.CultureInfo.InvariantCulture);
        var oldQr=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        db.AddRange(recipient,new LedgerAccount {Id=Guid.NewGuid(),Kind=LedgerAccountKind.CustomerWallet,CustomerId=recipient.Id},
            new EntryCredential {Id=Guid.NewGuid(),BookingId=booking.Id,Kind=EntryCredentialKind.ShortCode,
                SecretDigest=hashes.Digest(booking.Id,EntryCredentialKind.ShortCode,oldCode),ExpiresUtc=booking.VisitEndsUtc},
            new EntryCredential {Id=Guid.NewGuid(),BookingId=booking.Id,Kind=EntryCredentialKind.Qr,
                SecretDigest=hashes.Digest(booking.Id,EntryCredentialKind.Qr,oldQr),ExpiresUtc=booking.VisitEndsUtc});
        await db.SaveChangesAsync();

        var handoff=new Phase02SqlFixture.FixedClock(booking.StartsUtc.AddMinutes(-60));
        await using var ask=Phase02SqlFixture.Context();
        var offer=await new BookingTransferWriter(ask,handoff,hashes,linkKey).RequestAsync(test.Customer,booking.Id,recipientPhone);
        Assert.Equal(TransferOutcome.Requested,offer.Outcome);
        await using var accept=Phase02SqlFixture.Context();
        var given=await new BookingTransferWriter(accept,handoff,hashes,linkKey).AcceptAsync(recipient.Id,offer.TransferId!.Value);
        Assert.Equal(TransferOutcome.Accepted,given.Outcome);
        var arriving=new Phase02SqlFixture.FixedClock(booking.StartsUtc.AddMinutes(2));
        await using var invalidQr=Phase02SqlFixture.Context();
        Assert.Equal(EntryOutcome.Invalid,await new VisitEntryWriter(invalidQr,arriving,hashes)
            .RecordAsync(owner,booking.BranchId,booking.Id,EntryCredentialKind.Qr,oldQr,new()));
        await using var entered=Phase02SqlFixture.Context();
        Assert.Equal(EntryOutcome.Recorded,await new VisitEntryWriter(entered,arriving,hashes)
            .RecordAsync(owner,booking.BranchId,booking.Id,EntryCredentialKind.ShortCode,given.ShortCode!,new()));
        await using var duplicate=Phase02SqlFixture.Context();
        Assert.Equal(EntryOutcome.AlreadyRecorded,await new VisitEntryWriter(duplicate,arriving,hashes)
            .RecordAsync(owner,booking.BranchId,booking.Id,EntryCredentialKind.Qr,given.QrCode!,new()));

        var closeClock=new Phase02SqlFixture.FixedClock(booking.StartsUtc.AddMinutes(40));
        await using var zero=Phase02SqlFixture.Context();
        var invoice=await new InvoiceIssueWriter(zero,closeClock).IssueAsync(owner,purchase.Id,Guid.NewGuid(),0,false,new());
        Assert.Equal(InvoiceIssueOutcome.Issued,invoice.Outcome);
        await using var denied=Phase02SqlFixture.Context();
        Assert.Equal(InvoiceTransition.Forbidden,await new InvoiceLifecycleWriter(denied,closeClock)
            .AcceptAsync(purchase.Id,invoice.InvoiceId!.Value,test.Customer));
        await using var confirmed=Phase02SqlFixture.Context();
        Assert.Equal(InvoiceTransition.Recorded,await new InvoiceLifecycleWriter(confirmed,closeClock)
            .AcceptAsync(purchase.Id,invoice.InvoiceId!.Value,recipient.Id));
        await using var finance=Phase02SqlFixture.Context();
        var closure=await new OrderFinalizationWriter(finance,closeClock).PostFinalInvoiceAsync(invoice.InvoiceId!.Value);
        Assert.Equal(OrderClosingOutcome.Posted,closure.Outcome);
        Assert.Equal(TotalRial,closure.Split!.Value.WalletReturnRial);
        Assert.Equal(0,closure.Split.Value.BranchRial+closure.Split.Value.PlatformRial);
        await using var check=Phase02SqlFixture.Context();
        Assert.Equal(1,await check.Set<Visit>().CountAsync(x=>x.BookingId==booking.Id));
        Assert.Equal(test.Customer,(await check.Set<Purchase>().FindAsync(purchase.Id))!.PayerId);
        Assert.Equal(recipient.Id,(await check.Bookings.FindAsync(booking.Id))!.CustomerId);
        Assert.Equal(OpeningRial-WalletRial,(await new CustomerWalletReader(check).ReadAsync(test.Customer))!.BalanceRial);
        Assert.Equal(TotalRial,(await new CustomerWalletReader(check).ReadAsync(recipient.Id))!.BalanceRial);
        var lines=await check.Set<LedgerEntry>().Where(x=>x.DocumentId==closure.DocumentId).ToListAsync();
        Assert.Equal(TotalRial,Assert.Single(lines,x=>x.Side==EntrySide.Debit).AmountRial);
        Assert.Equal(TotalRial,Assert.Single(lines,x=>x.Side==EntrySide.Credit).AmountRial);
    }

}
