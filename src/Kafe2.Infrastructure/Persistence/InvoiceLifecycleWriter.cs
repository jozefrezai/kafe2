using System.Data;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public enum InvoiceTransition { Missing, Forbidden, TooEarly, Closed, HeldByDispute, Replayed, Recorded }

/// <summary>Serializes customer dispute and invoice finalization on the same purchase row.</summary>
public sealed class InvoiceLifecycleWriter(KafeDbContext db, TimeProvider clock)
{
    public Task<InvoiceTransition> AcceptAsync(Guid purchaseId, Guid invoiceId, Guid authenticatedCustomerId,
        CancellationToken cancellationToken = default) =>
        FinalizeAsync(purchaseId, invoiceId, authenticatedCustomerId, cancellationToken);

    // Invoke only from the internal clock-driven worker. Never expose this entry point as a customer action.
    public Task<InvoiceTransition> AutoAcceptAsync(Guid purchaseId, Guid invoiceId, CancellationToken cancellationToken = default) =>
        FinalizeAsync(purchaseId, invoiceId, null, cancellationToken);

    public async Task<InvoiceTransition> DisputeAsync(Guid purchaseId, Guid invoiceId, Guid authenticatedCustomerId,
        string description, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(description) || description.Length > 1800)
            throw new ArgumentException("A bounded description is required.", nameof(description));
        EnsureCleanContext();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        if (!await LockPurchaseAsync(purchaseId, cancellationToken))
            return InvoiceTransition.Missing;
        var row = await ReadInvoiceAsync(purchaseId, invoiceId, cancellationToken);
        if (row is null) return InvoiceTransition.Missing;
        if (authenticatedCustomerId != row.CustomerId) return InvoiceTransition.Forbidden;

        if (await HasOpenDisputeAsync(purchaseId, invoiceId, cancellationToken))
            return InvoiceTransition.Replayed;

        var now = clock.GetUtcNow();
        if (row.Invoice.State != InvoiceState.Issued || now >= row.Invoice.AutoAcceptAtUtc)
            return InvoiceTransition.Closed;

        row.Invoice.State = InvoiceState.Disputed;
        db.Add(new PurchaseCase
        {
            Id = Guid.NewGuid(), PurchaseId = purchaseId, InvoiceId = invoiceId, RequestedById = authenticatedCustomerId,
            Kind = CaseKind.Dispute, State = ReviewState.Pending, PrivateReason = description.Trim(), OpenedUtc = now
        });
        AddOutbox("invoice-disputed", purchaseId, invoiceId, now);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return InvoiceTransition.Recorded;
    }

    private async Task<InvoiceTransition> FinalizeAsync(Guid purchaseId, Guid invoiceId, Guid? authenticatedCustomerId,
        CancellationToken ct)
    {
        EnsureCleanContext();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockPurchaseAsync(purchaseId, ct)) return InvoiceTransition.Missing;
        var row = await ReadInvoiceAsync(purchaseId, invoiceId, ct);
        if (row is null) return InvoiceTransition.Missing;
        if (authenticatedCustomerId is Guid customer && customer != row.CustomerId)
            return InvoiceTransition.Forbidden;

        if (row.Invoice.State == InvoiceState.Disputed || await HasOpenDisputeAsync(purchaseId, null, ct))
            return InvoiceTransition.HeldByDispute;
        if (row.Invoice.State == InvoiceState.Accepted && row.Invoice.FinalizedAtUtc is not null)
            return InvoiceTransition.Replayed;
        if (row.Invoice.State != InvoiceState.Issued)
            return InvoiceTransition.Closed;

        var now = clock.GetUtcNow();
        if (authenticatedCustomerId is null && now < row.Invoice.AutoAcceptAtUtc)
            return InvoiceTransition.TooEarly;

        row.Invoice.State = InvoiceState.Accepted;
        row.Invoice.FinalizedAtUtc = now;
        // This event requests downstream financial reconciliation; it does not move money or send any bank call.
        AddOutbox("invoice-accepted", purchaseId, invoiceId, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return InvoiceTransition.Recorded;
    }

    private sealed record InvoiceAndCustomer(PurchaseInvoice Invoice, Guid CustomerId);

    private Task<InvoiceAndCustomer?> ReadInvoiceAsync(Guid purchaseId, Guid invoiceId, CancellationToken ct) =>
        (from invoice in db.Set<PurchaseInvoice>()
         join purchase in db.Set<Purchase>() on invoice.PurchaseId equals purchase.Id
         join booking in db.Bookings on purchase.BookingId equals booking.Id
         where invoice.Id == invoiceId && invoice.PurchaseId == purchaseId
         select new InvoiceAndCustomer(invoice, booking.CustomerId)).SingleOrDefaultAsync(ct);

    private Task<bool> HasOpenDisputeAsync(Guid purchaseId, Guid? invoiceId, CancellationToken ct) =>
        db.Set<PurchaseCase>().AnyAsync(c => c.PurchaseId == purchaseId &&
            (invoiceId == null || c.InvoiceId == invoiceId) && c.Kind == CaseKind.Dispute && c.State == ReviewState.Pending, ct);

    private void AddOutbox(string contract, Guid purchaseId, Guid invoiceId, DateTimeOffset now) =>
        db.Add(new OutboxEvent
        {
            Id = Guid.NewGuid(), EventKey = $"{contract}:{invoiceId:N}", ContractName = contract, ContractVersion = 1,
            PayloadJson = JsonSerializer.Serialize(new { PurchaseId = purchaseId, InvoiceId = invoiceId }), OccurredUtc = now
        });

    private void EnsureCleanContext()
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh context for the invoice transaction.");
    }

    private async Task<bool> LockPurchaseAsync(Guid purchaseId, CancellationToken ct)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = "SELECT Id FROM dbo.Purchases WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;";
        var p = cmd.CreateParameter();
        p.ParameterName = "@id";
        p.DbType = DbType.Guid;
        p.Value = purchaseId;
        cmd.Parameters.Add(p);
        return await cmd.ExecuteScalarAsync(ct) is Guid;
    }
}
