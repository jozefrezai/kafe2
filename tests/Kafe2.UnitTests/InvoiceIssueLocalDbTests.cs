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
    }
}
