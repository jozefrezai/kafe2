using System.Data;
using System.Text.Json;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public enum InvoiceIssueOutcome { Issued, Replayed, ChangedRequest, Missing, Forbidden, Invalid, AwaitVisitOrPayment, RequiresManager, AlreadyFinal, StaleDispute }
public readonly record struct InvoiceIssueResult(InvoiceIssueOutcome Outcome, Guid? InvoiceId = null, int Revision = 0);

public readonly record struct InvoiceDisputeSelection(Guid CaseId, Guid InvoiceId, int Revision);

/// <summary>Creates a new immutable invoice version and durable operational work under the purchase lock.</summary>
public sealed class InvoiceIssueWriter(KafeDbContext db, TimeProvider clock)
{
    public const string ResolvePermission = "Invoices.Resolve";
    private const string DisputeResolved = "InvoiceDisputeResolved";

    public Task<InvoiceIssueResult> IssueAsync(Guid authenticatedActor, Guid purchaseId, Guid requestKey,
        long consumedRial, bool managerCorrection, InvoiceDeadlines policy, CancellationToken ct = default) =>
        IssueCoreAsync(authenticatedActor, purchaseId, requestKey, consumedRial, managerCorrection, policy, null, ct);

    public Task<InvoiceIssueResult> CorrectDisputeAsync(Guid authenticatedActor, Guid purchaseId, Guid requestKey,
        long consumedRial, InvoiceDisputeSelection selection, InvoiceDeadlines policy, CancellationToken ct = default) =>
        IssueCoreAsync(authenticatedActor, purchaseId, requestKey, consumedRial, true, policy, selection, ct);

    private async Task<InvoiceIssueResult> IssueCoreAsync(Guid authenticatedActor, Guid purchaseId, Guid requestKey,
        long consumedRial, bool managerCorrection, InvoiceDeadlines policy, InvoiceDisputeSelection? selection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (authenticatedActor == Guid.Empty || purchaseId == Guid.Empty || requestKey == Guid.Empty || consumedRial < 0 ||
            policy.ReminderMinutes < 1 || policy.AutoAcceptMinutes <= policy.ReminderMinutes || policy.AutoAcceptMinutes > 10080)
            return new(InvoiceIssueOutcome.Invalid);
        if (selection is { } input && (input.CaseId == Guid.Empty || input.InvoiceId == Guid.Empty || input.Revision < 1))
            return new(InvoiceIssueOutcome.Invalid);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh invoice-issuance context.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockAsync("SELECT Id FROM dbo.Purchases WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", purchaseId, ct))
            return new(InvoiceIssueOutcome.Missing);
        var purchase = await db.Set<Purchase>().AsNoTracking().SingleAsync(p => p.Id == purchaseId, ct);
        var access = new BranchAccessReader(db);
        if (managerCorrection)
        {
            if (!await access.HasScopedPermissionAsync(authenticatedActor, purchase.BranchId, ResolvePermission, ct))
                return new(InvoiceIssueOutcome.Forbidden);
        }
        else if (!await access.CanOwnerReadAsync(authenticatedActor, purchase.BranchId, ct) &&
            !await access.HasScopedPermissionAsync(authenticatedActor, purchase.BranchId, "Invoices.Issue", ct))
            return new(InvoiceIssueOutcome.Forbidden);

        var prior = await (from a in db.Set<AuditRecord>().AsNoTracking()
                          join i in db.Set<PurchaseInvoice>().AsNoTracking() on a.TargetId equals i.Id
                          where a.CorrelationId == requestKey && a.ActorId == authenticatedActor &&
                              a.TargetKind == "PurchaseInvoice" && i.PurchaseId == purchaseId
                          select new { i.Id, i.Revision, i.NominalRial, a.Action }).SingleOrDefaultAsync(ct);
        var action = managerCorrection ? "InvoiceCorrected" : "InvoiceIssued";
        if (prior is not null)
        {
            if (prior.NominalRial != consumedRial || prior.Action != action)
                return new(InvoiceIssueOutcome.ChangedRequest);
            // A legacy invoice audit alone cannot identify the dispute chosen by the manager.
            // The case retains its original invoice, whose purchase/revision pair is unique.
            if (selection is { } retry)
            {
                var decisions = await (from audit in db.Set<AuditRecord>().AsNoTracking()
                    join dispute in db.Set<PurchaseCase>().AsNoTracking() on audit.TargetId equals dispute.Id
                    join original in db.Set<PurchaseInvoice>().AsNoTracking() on dispute.InvoiceId equals (Guid?)original.Id
                    where audit.ActorId == authenticatedActor && audit.BranchId == purchase.BranchId &&
                        audit.CorrelationId == requestKey && audit.Action == DisputeResolved && audit.TargetKind == "PurchaseCase" &&
                        dispute.PurchaseId == purchaseId && dispute.Kind == CaseKind.Dispute && dispute.State == ReviewState.Accepted &&
                        dispute.DecidedById == authenticatedActor && dispute.ResolvedUtc == audit.RecordedUtc &&
                        original.PurchaseId == purchaseId && original.State == InvoiceState.Superseded
                    select new InvoiceDisputeSelection(dispute.Id, original.Id, original.Revision)).Take(2).ToListAsync(ct);
                if (decisions.Count != 1 || decisions[0] != retry || retry.Revision != prior.Revision - 1)
                    return new(InvoiceIssueOutcome.ChangedRequest);
            }
            return new(InvoiceIssueOutcome.Replayed, prior.Id, prior.Revision);
        }

        var previous = await db.Set<PurchaseInvoice>().Where(i=>i.PurchaseId==purchaseId)
            .OrderByDescending(i=>i.Revision).FirstOrDefaultAsync(ct);
        if (previous is not null && (previous.State == InvoiceState.Accepted || previous.FinalizedAtUtc != null))
            return new(InvoiceIssueOutcome.AlreadyFinal);
        var disputes = await db.Set<PurchaseCase>().Where(c=>c.PurchaseId==purchaseId &&
            c.Kind==CaseKind.Dispute && c.State==ReviewState.Pending).ToListAsync(ct);
        // Validate the selected row only for a fresh command, still under the purchase lock.
        if (selection is { } expected &&
            (previous is null || previous.Id != expected.InvoiceId || previous.Revision != expected.Revision ||
             previous.State != InvoiceState.Disputed || disputes.Count != 1 || disputes[0].Id != expected.CaseId ||
             disputes[0].InvoiceId != previous.Id || disputes[0].ResolvedUtc != null || disputes[0].DecidedById != null))
            return new(InvoiceIssueOutcome.StaleDispute);
        if (disputes.Count > 0 && (!managerCorrection || previous is null || disputes.Any(c=>c.InvoiceId!=previous.Id)))
            return new(InvoiceIssueOutcome.RequiresManager);
        if (managerCorrection && previous is null) return new(InvoiceIssueOutcome.Invalid);
        if (!await db.Set<Visit>().AnyAsync(v=>v.BookingId==purchase.BookingId,ct))
            return new(InvoiceIssueOutcome.AwaitVisitOrPayment);

        var paymentIds = await db.Set<PurchasePayment>().Where(p=>p.PurchaseId==purchaseId).Select(p=>p.Id).OrderBy(p=>p).ToListAsync(ct);
        foreach (var payment in paymentIds)
            await LockAsync("SELECT Id FROM dbo.PurchasePayments WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;",payment,ct);
        var payments = await db.Set<PurchasePayment>().AsNoTracking().Where(p=>p.PurchaseId==purchaseId).ToListAsync(ct);
        if (!payments.Any(p=>!p.IsOnsiteIncrease && p.State==PaymentState.Received) ||
            payments.Any(p=>p.State is PaymentState.Created or PaymentState.Uncertain or PaymentState.Verifying))
            return new(InvoiceIssueOutcome.AwaitVisitOrPayment);
        var maximum = payments.Where(p=>p.State==PaymentState.Received).Sum(p=>(decimal)p.NominalRial);
        if (consumedRial>maximum) return new(InvoiceIssueOutcome.Invalid);

        var now=clock.GetUtcNow();
        if(previous is not null) previous.State=InvoiceState.Superseded;
        foreach(var open in disputes)
        {
            open.State=ReviewState.Accepted; open.ResolvedUtc=now; open.DecidedById=authenticatedActor;
        }
        var invoice=new PurchaseInvoice { Id=Guid.NewGuid(),PurchaseId=purchaseId,IssuedById=authenticatedActor,
            Revision=checked((previous?.Revision??0)+1),NominalRial=consumedRial,State=InvoiceState.Issued,
            IssuedUtc=now,AutoAcceptAtUtc=now.AddMinutes(policy.AutoAcceptMinutes) };
        db.Add(invoice);
        db.Add(new AuditRecord { Id=Guid.NewGuid(),ActorId=authenticatedActor,BranchId=purchase.BranchId,
            CorrelationId=requestKey,Action=action,TargetKind="PurchaseInvoice",TargetId=invoice.Id,RecordedUtc=now });
        if (selection is { } resolved)
            db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = authenticatedActor, BranchId = purchase.BranchId,
                CorrelationId = requestKey, Action = DisputeResolved, TargetKind = "PurchaseCase",
                TargetId = resolved.CaseId, RecordedUtc = now });
        db.Add(new OutboxEvent { Id=Guid.NewGuid(),EventKey=$"invoice-issued:{invoice.Id:N}",ContractName="invoice-issued",
            ContractVersion=1,OccurredUtc=now,PayloadJson=JsonSerializer.Serialize(new { PurchaseId=purchaseId,InvoiceId=invoice.Id }) });
        db.AddRange(new ScheduledJob { Id=Guid.NewGuid(),JobKey=$"invoice-reminder:{invoice.Id:N}",
            Kind="invoice-reminder",TargetId=invoice.Id,NextAttemptUtc=now.AddMinutes(policy.ReminderMinutes),State=JobState.Pending },
            new ScheduledJob { Id=Guid.NewGuid(),JobKey=$"invoice-auto-accept:{invoice.Id:N}",
            Kind="invoice-auto-accept",TargetId=invoice.Id,NextAttemptUtc=invoice.AutoAcceptAtUtc,State=JobState.Pending });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(InvoiceIssueOutcome.Issued,invoice.Id,invoice.Revision);
    }

    private async Task<bool> LockAsync(string sql, Guid id, CancellationToken ct)
    {
        await using var command=db.Database.GetDbConnection().CreateCommand();
        command.Transaction=db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText=sql;
        var p=command.CreateParameter();p.ParameterName="@id";p.DbType=DbType.Guid;p.Value=id;
        command.Parameters.Add(p);
        return await command.ExecuteScalarAsync(ct) is Guid;
    }
}
