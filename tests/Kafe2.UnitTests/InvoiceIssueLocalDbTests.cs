using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class InvoiceIssueLocalDbTests
{
    [LocalDbFact]
    public async Task OpenDisputeRequiresScopedManagerAndRevisionSchedulesExactlyOneSetOfJobs()
    {
        await using var seed=Phase02SqlFixture.Context();
        var data=await Phase02SqlFixture.AddOrderAsync(seed);
        var now=Phase02SqlFixture.Noon.AddHours(2);
        var clock=new Phase02SqlFixture.FixedClock(now);
        var invoice=(await seed.Set<PurchaseInvoice>().FindAsync(data.Invoice))!;
        invoice.State=InvoiceState.Disputed;
        var booking=(await seed.Bookings.FindAsync(data.Booking))!;
        booking.State=BookingState.Arrived;
        var credential=new EntryCredential {Id=Guid.NewGuid(),BookingId=booking.Id,Kind=EntryCredentialKind.Qr,
            ExpiresUtc=now.AddHours(1),InvalidatedUtc=now,SecretDigest="synthetic"};
        var manager=new KafeUser {Id=Guid.NewGuid()};
        var role=new IdentityRole<Guid> {Id=Guid.NewGuid()};
        seed.AddRange(manager,role,new Permission {Key="Invoices.Resolve"},
            new RolePermission {RoleId=role.Id,PermissionKey="Invoices.Resolve"},
            new ScopedRoleAssignment {Id=Guid.NewGuid(),RoleId=role.Id,UserId=manager.Id,BranchId=data.Branch},
            credential,new Visit {Id=Guid.NewGuid(),BookingId=booking.Id,EntryCredentialId=credential.Id,ArrivedUtc=now},
            new PurchasePayment {Id=Guid.NewGuid(),PurchaseId=data.Purchase,RequestedById=data.Customer,RequestKey=Guid.NewGuid(),
                NominalRial=100_000,TotalRial=90_000,DiscountBasisPoints=1000,GatewayRial=90_000,State=PaymentState.Received},
            new PurchaseCase {Id=Guid.NewGuid(),PurchaseId=data.Purchase,InvoiceId=invoice.Id,RequestedById=data.Customer,
                OpenedUtc=now,Kind=CaseKind.Dispute,State=ReviewState.Pending,PrivateReason="synthetic"});
        await seed.SaveChangesAsync();
        var disputeBefore = await seed.Set<PurchaseCase>().AsNoTracking().SingleAsync(c =>
            c.PurchaseId == data.Purchase && c.Kind == CaseKind.Dispute);
        Assert.Equal(ReviewState.Pending, disputeBefore.State);
        var paymentBefore = await seed.Set<PurchasePayment>().AsNoTracking().SingleAsync(p => p.PurchaseId == data.Purchase);
        async Task<(int Documents, int Entries, int Refunds, int Holds, int Settlements)> FinancialCounts(KafeDbContext db)
        {
            var documents = db.Set<LedgerDocument>().Where(d => d.PurchaseId == data.Purchase);
            return (await documents.CountAsync(),
                await db.Set<LedgerEntry>().CountAsync(e => documents.Any(d => d.Id == e.DocumentId)),
                await db.Set<PaymentRefund>().CountAsync(r => r.PaymentId == paymentBefore.Id),
                await db.Set<WalletHold>().CountAsync(h => h.PaymentId == paymentBefore.Id),
                await db.Set<SettlementRequest>().CountAsync(s => s.PurchaseId == data.Purchase));
        }
        var countsBefore = await FinancialCounts(seed);
        var key=Guid.NewGuid();
        await using var owner=Phase02SqlFixture.Context();
        Assert.Equal(InvoiceIssueOutcome.RequiresManager,(await new InvoiceIssueWriter(owner,clock)
            .IssueAsync(data.Owner,data.Purchase,key,65_000,false,new())).Outcome);
        await using var first=Phase02SqlFixture.Context();
        await using var second=Phase02SqlFixture.Context();
        var results=await Task.WhenAll(new InvoiceIssueWriter(first,clock).IssueAsync(manager.Id,data.Purchase,key,65_000,true,new()),
            new InvoiceIssueWriter(second,clock).IssueAsync(manager.Id,data.Purchase,key,65_000,true,new()));
        var issued=Assert.Single(results,x=>x.Outcome==InvoiceIssueOutcome.Issued);
        Assert.Equal(issued.InvoiceId,Assert.Single(results,x=>x.Outcome==InvoiceIssueOutcome.Replayed).InvoiceId);
        Assert.Equal(2,issued.Revision);
        await using var check=Phase02SqlFixture.Context();
        Assert.Equal(InvoiceState.Superseded,(await check.Set<PurchaseInvoice>().FindAsync(data.Invoice))!.State);
        Assert.Equal(65_000,(await check.Set<PurchaseInvoice>().FindAsync(issued.InvoiceId))!.NominalRial);
        var resolved = await check.Set<PurchaseCase>().SingleAsync(c =>
            c.PurchaseId == data.Purchase && c.Kind == CaseKind.Dispute);
        Assert.Equal(disputeBefore.Id, resolved.Id);
        Assert.Equal(data.Invoice, resolved.InvoiceId);
        Assert.Equal(ReviewState.Accepted, resolved.State);
        Assert.Equal(manager.Id, resolved.DecidedById);
        Assert.Equal(now, resolved.ResolvedUtc);
        var correction = await check.Set<AuditRecord>().SingleAsync(a =>
            a.CorrelationId == key && a.Action == "InvoiceCorrected" && a.TargetKind == "PurchaseInvoice");
        Assert.Equal(manager.Id, correction.ActorId);
        Assert.Equal(issued.InvoiceId, correction.TargetId);

        var paymentAfter = await check.Set<PurchasePayment>().SingleAsync(p => p.PurchaseId == data.Purchase);
        Assert.Equal(paymentBefore.Id, paymentAfter.Id);
        Assert.Equal(paymentBefore.Version, paymentAfter.Version);
        Assert.Equal(countsBefore, await FinancialCounts(check));
        var jobs=await check.Set<ScheduledJob>().Where(j=>j.TargetId==issued.InvoiceId).OrderBy(j=>j.NextAttemptUtc).ToListAsync();
        Assert.Equal(2,jobs.Count);
        Assert.Equal(now.AddMinutes(30),jobs[0].NextAttemptUtc);
        Assert.Equal(now.AddHours(12),jobs[1].NextAttemptUtc);

        // A legacy correction and a selected dispute are distinct commands, even with the same amount.
        async Task<InvoiceIssueResult> Correct(Guid request, InvoiceDisputeSelection selection, long amount = 65_000)
        {
            await using var db = Phase02SqlFixture.Context();
            return await new InvoiceIssueWriter(db, clock).CorrectDisputeAsync(
                manager.Id, data.Purchase, request, amount, selection, new());
        }
        var original = new InvoiceDisputeSelection(disputeBefore.Id, data.Invoice, 1);
        Assert.Equal(InvoiceIssueOutcome.ChangedRequest, (await Correct(key, original)).Outcome);

        // Exercise a new dispute on revision 2 without changing the legacy replay proof above.
        var currentId = issued.InvoiceId!.Value;
        await using var customer = Phase02SqlFixture.Context();
        Assert.Equal(InvoiceTransition.Recorded, await new InvoiceLifecycleWriter(customer, clock)
            .DisputeAsync(data.Purchase, currentId, data.Customer, "synthetic revision dispute"));
        var pending = await check.Set<PurchaseCase>().AsNoTracking().SingleAsync(c =>
            c.PurchaseId == data.Purchase && c.Kind == CaseKind.Dispute && c.State == ReviewState.Pending);
        var selected = new InvoiceDisputeSelection(pending.Id, currentId, issued.Revision);
        var firstKey = Guid.NewGuid();
        var secondKey = Guid.NewGuid();
        Assert.Equal(InvoiceIssueOutcome.StaleDispute, (await Correct(firstKey, original)).Outcome);
        Assert.Equal(InvoiceIssueOutcome.StaleDispute, (await Correct(firstKey, selected with { Revision = 1 })).Outcome);
        Assert.Equal(InvoiceIssueOutcome.StaleDispute, (await Correct(firstKey, selected with { CaseId = original.CaseId })).Outcome);
        Assert.Equal(InvoiceIssueOutcome.StaleDispute, (await Correct(firstKey, selected with { InvoiceId = data.Invoice })).Outcome);

        var duplicate = new PurchaseCase { Id = Guid.NewGuid(), PurchaseId = data.Purchase, InvoiceId = currentId,
            RequestedById = data.Customer, OpenedUtc = now, Kind = CaseKind.Dispute, State = ReviewState.Pending };
        check.Add(duplicate);
        await check.SaveChangesAsync();
        Assert.Equal(InvoiceIssueOutcome.StaleDispute, (await Correct(firstKey, selected)).Outcome);
        Assert.Equal(2, await check.Set<PurchaseCase>().CountAsync(c => c.PurchaseId == data.Purchase &&
            c.Kind == CaseKind.Dispute && c.State == ReviewState.Pending));
        check.Remove(duplicate);
        await check.SaveChangesAsync();

        var race = await Task.WhenAll(Correct(firstKey, selected), Correct(secondKey, selected));
        var winner = Assert.Single(race, x => x.Outcome == InvoiceIssueOutcome.Issued);
        Assert.Single(race, x => x.Outcome == InvoiceIssueOutcome.StaleDispute);
        Assert.Equal(3, winner.Revision);
        var winnerKey = race[0] == winner ? firstKey : secondKey;
        var replay = await Correct(winnerKey, selected);
        Assert.Equal(InvoiceIssueOutcome.Replayed, replay.Outcome);
        Assert.Equal(winner.InvoiceId, replay.InvoiceId);
        Assert.Equal(winner.Revision, replay.Revision);
        Assert.Equal(InvoiceIssueOutcome.ChangedRequest, (await Correct(winnerKey, selected, 64_000)).Outcome);
        Assert.Equal(InvoiceIssueOutcome.ChangedRequest, (await Correct(winnerKey, selected with { CaseId = original.CaseId })).Outcome);
        Assert.Equal(InvoiceIssueOutcome.ChangedRequest, (await Correct(winnerKey, selected with { InvoiceId = data.Invoice })).Outcome);
        Assert.Equal(InvoiceIssueOutcome.ChangedRequest, (await Correct(winnerKey, selected with { Revision = 1 })).Outcome);

        await check.Set<ScopedRoleAssignment>().Where(a => a.UserId == manager.Id && a.RoleId == role.Id).ExecuteDeleteAsync();
        Assert.Equal(InvoiceIssueOutcome.Forbidden, (await Correct(winnerKey, selected)).Outcome);
        var disposition = await check.Set<PurchaseCase>().AsNoTracking().SingleAsync(c => c.Id == selected.CaseId);
        Assert.Equal(ReviewState.Accepted, disposition.State);
        Assert.Equal(manager.Id, disposition.DecidedById);
        Assert.Equal(currentId, disposition.InvoiceId);
        Assert.Equal(now, disposition.ResolvedUtc);
        Assert.Equal(3, await check.Set<PurchaseInvoice>().CountAsync(i => i.PurchaseId == data.Purchase));
        var audits = await check.Set<AuditRecord>().Where(a => a.CorrelationId == firstKey || a.CorrelationId == secondKey).ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a => Assert.Equal(winnerKey, a.CorrelationId));
        Assert.Single(audits, a => a.Action == "InvoiceDisputeResolved" && a.TargetKind == "PurchaseCase" && a.TargetId == pending.Id);
        Assert.Single(audits, a => a.Action == "InvoiceCorrected" && a.TargetKind == "PurchaseInvoice" && a.TargetId == winner.InvoiceId);
        var winnerJobs = await check.Set<ScheduledJob>().Where(j => j.TargetId == winner.InvoiceId).ToListAsync();
        Assert.Equal(2, winnerJobs.Count);
        Assert.Equal(now.AddMinutes(30), Assert.Single(winnerJobs, j => j.Kind == "invoice-reminder").NextAttemptUtc);
        Assert.Equal(now.AddHours(12), Assert.Single(winnerJobs, j => j.Kind == "invoice-auto-accept").NextAttemptUtc);
        var eventKey = $"invoice-issued:{winner.InvoiceId:N}";
        Assert.Single(await check.Set<OutboxEvent>().Where(e => e.EventKey == eventKey).ToListAsync());
        var finalPayment = await check.Set<PurchasePayment>().AsNoTracking().SingleAsync(p => p.PurchaseId == data.Purchase);
        Assert.Equal(paymentBefore.Id, finalPayment.Id);
        Assert.Equal(paymentBefore.Version, finalPayment.Version);
        Assert.Equal(countsBefore, await FinancialCounts(check));
    }
}
