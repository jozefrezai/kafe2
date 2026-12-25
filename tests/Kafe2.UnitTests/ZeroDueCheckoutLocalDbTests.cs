using Kafe2.Application.Finance;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class ZeroDueCheckoutLocalDbTests
{
    [LocalDbFact]
    public async Task InternalFullDiscountClaimHasNoFinancialSideEffectsAcrossVisitAndTerminalFlows()
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Requires disposable Windows LocalDB.");
        var name = "Kafe2_Test_Phase01_" + Guid.NewGuid().ToString("N")[..12];
        var connection = $@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;Connect Timeout=10";
        KafeDbContext Context() => new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options);
        await using var seed = Context();
        Assert.False(await seed.Database.CanConnectAsync(), "Only a fresh synthetic database may be used.");
        try
        {
            await seed.Database.MigrateAsync();
            var data = await Phase02SqlFixture.AddOrderAsync(seed);
            var now = Phase02SqlFixture.Noon;
            var clock = new Phase02SqlFixture.FixedClock(now);
            var branch = (await seed.Branches.FindAsync(data.Branch))!;
            branch.BusinessReview = branch.OwnerAcceptance = branch.MapReview = ReviewState.Accepted;
            branch.Latitude = 28.9m; branch.Longitude = 50.8m;
            // Direct fixture approval is intentional: public manager publication still blocks 100%.
            var offer = await seed.Set<BranchOffer>().SingleAsync(x => x.BranchId == branch.Id);
            offer.OwnerApproval = offer.ManagerApproval = ReviewState.Accepted;
            offer.DiscountBasisPoints = 10_000; offer.QuotaPerWindow = 10;
            var seat = await seed.SeatResources.SingleAsync(x => x.BranchId == branch.Id);
            var third = new KafeUser { Id = Guid.NewGuid() };
            seed.AddRange(third, new OperatingHours { Id = Guid.NewGuid(), BranchId = branch.Id,
                Weekday = now.DayOfWeek, OpensAt = new(8,0), ClosesAt = new(23,0) });
            await seed.SaveChangesAsync();

            CheckoutStartRequest Request(int hours) => new(Guid.NewGuid(), branch.Id, offer.Id, seat.Id,
                now.AddHours(hours), 2, PurchaseKind.PrepaidCredit, 100_000, [], 0);
            var request = Request(2);
            await using var paid = Context();
            Assert.Equal(CheckoutStartOutcome.OfferUnavailable,
                (await new CheckoutStarter(paid, clock).StartAsync(data.Other, request)).Outcome);
            await using var claim = Context();
            var one = await new CheckoutStarter(claim, clock).ClaimZeroDuePrepaidCreditAsync(data.Other, request);
            Assert.Equal(CheckoutStartOutcome.Started, one.Outcome);
            Assert.Equal(0, one.TotalRial);
            Assert.Equal(0, one.GatewayRial);
            await using var retry = Context();
            var replay = await new CheckoutStarter(retry, clock).ClaimZeroDuePrepaidCreditAsync(data.Other, request);
            Assert.Equal(CheckoutStartOutcome.Replayed, replay.Outcome);
            Assert.Equal(one.BookingId, replay.BookingId);
            var policy = new ReservationTerminalPolicy(new(10_000,9000,7000,5000), new());
            await using var cancel = Context();
            var closed = await new ReservationTerminalWriter(cancel, clock, policy).CancelByCustomerAsync(data.Other, one.BookingId!.Value);
            Assert.Equal(ReservationTerminalOutcome.Recorded, closed.Outcome);
            Assert.Equal(0, closed.WalletRial);
            Assert.Null(closed.DocumentId);
            await using var cancelRetry = Context();
            Assert.Equal(ReservationTerminalOutcome.Replayed,
                (await new ReservationTerminalWriter(cancelRetry, clock, policy).CancelByCustomerAsync(data.Other, one.BookingId.Value)).Outcome);

            await using var claimTwo = Context();
            var two = await new CheckoutStarter(claimTwo, clock).ClaimZeroDuePrepaidCreditAsync(data.Customer, Request(4));
            Assert.Equal(CheckoutStartOutcome.Started, two.Outcome);
            await using var noShow = Context();
            var missed = await new ReservationTerminalWriter(noShow, new Phase02SqlFixture.FixedClock(now.AddHours(5)), policy)
                .ApplyNoShowAsync(two.BookingId!.Value);
            Assert.Equal(ReservationTerminalOutcome.Recorded, missed.Outcome);
            Assert.Null(missed.DocumentId);

            var finalRequest = Request(6);
            await using var claimThree = Context();
            var three = await new CheckoutStarter(claimThree, clock).ClaimZeroDuePrepaidCreditAsync(third.Id, finalRequest);
            Assert.Equal(CheckoutStartOutcome.Started, three.Outcome);
            var arrive = new Phase02SqlFixture.FixedClock(finalRequest.StartsUtc.AddMinutes(2));
            var hasher = new VisitCredentialHasher(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            await using var issue = Context();
            var code = await new VisitCredentialIssueWriter(issue, arrive, hasher)
                .IssueAsync(third.Id, three.BookingId!.Value, new(), false);
            Assert.Equal(VisitCredentialIssueOutcome.Issued, code.Outcome);
            await using var entry = Context();
            Assert.Equal(EntryOutcome.Recorded, await new VisitEntryWriter(entry, arrive, hasher)
                .RecordAsync(data.Owner, branch.Id, three.BookingId.Value, EntryCredentialKind.ShortCode, code.Pin!, new()));
            // Optional manager-authorized free extra, within time and nominal caps.
            await using var findOrder=Context();
            var freeOrder=await findOrder.Set<Purchase>().AsNoTracking().SingleAsync(p=>p.BookingId==three.BookingId);
            var increaseClock=new Phase02SqlFixture.FixedClock(finalRequest.StartsUtc.AddMinutes(5));
            var requestId=Guid.NewGuid();
            var onsitePolicy=new OnsiteIncreasePolicy(Enabled:true,MaximumCount:1,MaximumNominalRial:50_000,DiscountBasisPoints:10_000);
            await using var extraDb=Context();var extra=await new OnsiteIncreaseWriter(extraDb,increaseClock,onsitePolicy)
                .ClaimZeroDueAsync(third.Id,freeOrder.Id,requestId,30_000);
            Assert.Equal(OnsiteIncreaseOutcome.Posted,extra.Outcome);Assert.Equal(0,extra.GatewayRial);Assert.Null(extra.AttemptId);Assert.Null(extra.JournalId);
            await using var extraReplay=Context();
            Assert.Equal(OnsiteIncreaseOutcome.Replayed,(await new OnsiteIncreaseWriter(extraReplay,increaseClock,onsitePolicy)
                .ClaimZeroDueAsync(third.Id,freeOrder.Id,requestId,30_000)).Outcome);
            await using var limit=Context();
            Assert.Equal(OnsiteIncreaseOutcome.LimitReached,(await new OnsiteIncreaseWriter(limit,increaseClock,onsitePolicy)
                .ClaimZeroDueAsync(third.Id,freeOrder.Id,Guid.NewGuid(),1_000)).Outcome);
            await using var paidMix=Context();
            Assert.Equal(OnsiteIncreaseOutcome.ChangedRequest,(await new OnsiteIncreaseWriter(paidMix,increaseClock,onsitePolicy)
                .StartAsync(third.Id,freeOrder.Id,requestId,30_000)).Outcome);
            var invoiceTime = new Phase02SqlFixture.FixedClock(finalRequest.StartsUtc.AddHours(1));
            await using var invoice = Context();
            var order = await invoice.Set<Purchase>().AsNoTracking().SingleAsync(p => p.BookingId == three.BookingId);
            var issued = await new InvoiceIssueWriter(invoice, invoiceTime)
                .IssueAsync(data.Owner, order.Id, Guid.NewGuid(), 120_000, false, new InvoiceDeadlines());
            Assert.Equal(InvoiceIssueOutcome.Issued, issued.Outcome);
            await using var accept = Context();
            Assert.Equal(InvoiceTransition.Recorded, await new InvoiceLifecycleWriter(accept, invoiceTime)
                .AcceptAsync(order.Id, issued.InvoiceId!.Value, third.Id));
            await using var finalize = Context();
            var posted = await new OrderFinalizationWriter(finalize, invoiceTime).PostFinalInvoiceAsync(issued.InvoiceId.Value);
            Assert.Equal(OrderClosingOutcome.Posted, posted.Outcome);
            Assert.Null(posted.DocumentId);
            var split = Assert.IsType<CompletedOrderSplit>(posted.Split);
            Assert.Equal(new CompletedOrderSplit(0,0,0,0,0), split);
            await using var finalizedReplay = Context();
            Assert.Equal(OrderClosingOutcome.Replayed,
                (await new OrderFinalizationWriter(finalizedReplay, invoiceTime).PostFinalInvoiceAsync(issued.InvoiceId.Value)).Outcome);

            await using var verify = Context();
            var bookingIds = new[]{one.BookingId!.Value,two.BookingId!.Value,three.BookingId!.Value};
            var orders = await verify.Set<Purchase>().Where(p=>bookingIds.Contains(p.BookingId)).Select(p=>p.Id).ToArrayAsync();
            var payments = await verify.Set<PurchasePayment>().Where(p=>orders.Contains(p.PurchaseId)).ToArrayAsync();
            Assert.Equal(4, payments.Length);
            Assert.Single(payments,p=>p.IsOnsiteIncrease);
            Assert.All(payments,p=> { Assert.Equal(0,p.TotalRial); Assert.Equal(0,p.WalletRial); Assert.Equal(0,p.GatewayRial); Assert.Equal(PaymentState.Received,p.State); });
            var ids = payments.Select(p=>p.Id).ToArray();
            Assert.False(await verify.Set<LedgerDocument>().AnyAsync(d=>d.PurchaseId.HasValue&&orders.Contains(d.PurchaseId.Value)));
            Assert.False(await verify.Set<WalletHold>().AnyAsync(h=>ids.Contains(h.PaymentId)));
            Assert.False(await verify.Set<GatewayAttempt>().AnyAsync(g=>ids.Contains(g.PaymentId)));
            Assert.False(await verify.Set<PaymentRefund>().AnyAsync(r=>ids.Contains(r.PaymentId)));
            Assert.False(await verify.Set<SettlementRequest>().AnyAsync(r=>orders.Contains(r.PurchaseId)));
            var added=payments.Single(p=>p.IsOnsiteIncrease);
            Assert.True(await ZeroDueOnsiteEvidence.IsConfirmedAsync(verify,freeOrder,added));
            Assert.Equal(BookingState.Cancelled,(await verify.Bookings.FindAsync(bookingIds[0]))!.State);
            Assert.Equal(BookingState.NoShow,(await verify.Bookings.FindAsync(bookingIds[1]))!.State);
            Assert.Equal(BookingState.Arrived,(await verify.Bookings.FindAsync(bookingIds[2]))!.State);
        }
        finally { await seed.Database.EnsureDeletedAsync(); }
    }
}
