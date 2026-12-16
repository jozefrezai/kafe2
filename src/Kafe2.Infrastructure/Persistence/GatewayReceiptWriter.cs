using System.Data;
using System.Text.Json;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public enum ReceiptWriteOutcome { Missing, Ignored, AwaitInquiry, NeedsReview, DefinitivelyDeclined, ReceiptedOnce, Replayed }
public sealed record TrustedGatewayConfiguration(string ProviderCode, string MerchantPublicId, GatewayMoneyUnit AmountUnit);

/// <summary>Persists only the outcome of server-side inquiry. It never issues a payment or activates a booking.</summary>
public sealed class GatewayReceiptWriter(KafeDbContext db, TimeProvider clock)
{
    public async Task<ReceiptWriteOutcome> ApplyInquiryAsync(Guid attemptId, TrustedGatewayConfiguration configuration,
        VerifiedBankReply? inquiry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (attemptId == Guid.Empty) return ReceiptWriteOutcome.Missing;
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh context for the gateway receipt.");
        var paymentId = await db.Set<GatewayAttempt>().AsNoTracking().Where(a => a.Id == attemptId)
            .Select(a => (Guid?)a.PaymentId).SingleOrDefaultAsync(ct);
        if (!paymentId.HasValue) return ReceiptWriteOutcome.Missing;

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // All reconciliation writers for this payment must take its row lock before reading/writing attempts.
        if (!await LockPaymentAsync(paymentId.Value, ct)) return ReceiptWriteOutcome.Missing;
        var attempt = await db.Set<GatewayAttempt>().SingleOrDefaultAsync(a => a.Id == attemptId && a.PaymentId == paymentId, ct);
        var payment = await db.Set<PurchasePayment>().SingleAsync(p => p.Id == paymentId, ct);
        if (attempt is null) return ReceiptWriteOutcome.Missing;
        if (!StringComparer.Ordinal.Equals(configuration.ProviderCode, attempt.ProviderCode))
            return ReceiptWriteOutcome.Ignored;

        var expected = new PaymentExpectation(attempt.ProviderCode, attempt.RequestReference, configuration.MerchantPublicId,
            payment.GatewayRial, configuration.AmountUnit, attempt.State, attempt.ProviderReference);
        var decision = PaymentVerificationPolicy.Decide(expected, inquiry);
        switch (decision)
        {
            case PaymentVerificationDecision.Ignore:
                return ReceiptWriteOutcome.Ignored;
            case PaymentVerificationDecision.WaitForInquiry:
                return ReceiptWriteOutcome.AwaitInquiry;
            case PaymentVerificationDecision.ManualReview:
                return ReceiptWriteOutcome.NeedsReview;
            case PaymentVerificationDecision.AlreadyConfirmed:
                return ReceiptWriteOutcome.Replayed;
            case PaymentVerificationDecision.DeclineAndRelease:
                if (attempt.State == PaymentState.Declined) return ReceiptWriteOutcome.Replayed;
                attempt.State = PaymentState.Declined;
                // The persisted event asks reconciliation to decide whether there are other active attempts.
                AddOutbox(attempt, "gateway-definitive-decline", clock.GetUtcNow());
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return ReceiptWriteOutcome.DefinitivelyDeclined;
            case PaymentVerificationDecision.ConfirmOnce:
                var providerRef = inquiry!.ProviderReference!;
                if (providerRef.Length > 160 ||
                    await db.Set<GatewayAttempt>().AnyAsync(a => a.Id != attempt.Id &&
                        a.ProviderCode == attempt.ProviderCode && a.ProviderReference == providerRef, ct))
                    return ReceiptWriteOutcome.NeedsReview;
                var now = clock.GetUtcNow();
                if (now < attempt.StartedUtc) return ReceiptWriteOutcome.NeedsReview;
                attempt.State = PaymentState.Received;
                attempt.ProviderReference = providerRef;
                attempt.FundsReceivedUtc = now;
                AddOutbox(attempt, "gateway-funds-observed", now);
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException e) when (e.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
                { return ReceiptWriteOutcome.NeedsReview; } // Same bank reference raced on another attempt.
                await tx.CommitAsync(ct);
                return ReceiptWriteOutcome.ReceiptedOnce;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private void AddOutbox(GatewayAttempt attempt, string kind, DateTimeOffset now) =>
        db.Add(new OutboxEvent
        {
            Id = Guid.NewGuid(), EventKey = $"{kind}:{attempt.Id:N}", ContractName = kind,
            ContractVersion = 1, OccurredUtc = now,
            PayloadJson = JsonSerializer.Serialize(new { AttemptId = attempt.Id, PaymentId = attempt.PaymentId })
        });

    private async Task<bool> LockPaymentAsync(Guid id, CancellationToken ct)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = "SELECT Id FROM dbo.PurchasePayments WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;";
        var p = command.CreateParameter();
        p.ParameterName = "@id"; p.DbType = DbType.Guid; p.Value = id;
        command.Parameters.Add(p);
        return await command.ExecuteScalarAsync(ct) is Guid;
    }
}
