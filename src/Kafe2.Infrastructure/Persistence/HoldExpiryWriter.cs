using System.Data;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public enum HoldExpiryOutcome { Missing, NotDue, AlreadyExpired, NotHeld, AwaitBankInquiry, AwaitFundsReconciliation, AwaitWalletRelease, Expired }

public sealed class HoldExpiryWriter(KafeDbContext db, TimeProvider clock)
{
    // The caller is an internal due-job processor, never a public endpoint.
    public async Task<HoldExpiryOutcome> TryExpireAsync(Guid bookingId, CancellationToken ct = default)
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh context for hold expiry.");
        var resource = await db.Bookings.AsNoTracking().Where(x => x.Id == bookingId)
            .Select(x => (Guid?)x.SeatResourceId).SingleOrDefaultAsync(ct);
        if (!resource.HasValue) return HoldExpiryOutcome.Missing;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockAsync("SELECT Id FROM dbo.SeatResources WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", resource.Value, ct) ||
            !await LockAsync("SELECT Id FROM dbo.Bookings WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", bookingId, ct))
            return HoldExpiryOutcome.Missing;

        var booking = await db.Bookings.SingleOrDefaultAsync(x => x.Id == bookingId, ct);
        if (booking is null) return HoldExpiryOutcome.Missing;
        if (booking.State == BookingState.Expired) return HoldExpiryOutcome.AlreadyExpired;
        if (booking.State != BookingState.Held || booking.SeatResourceId != resource)
            return HoldExpiryOutcome.NotHeld;
        var now = clock.GetUtcNow();
        if (booking.HoldExpiresUtc is null || booking.HoldExpiresUtc > now) return HoldExpiryOutcome.NotDue;

        // For a destination shadow, an unsettled gateway inquiry must not release capacity.
        if (await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.RescheduleHolds h
            JOIN dbo.RescheduleGatewayReceipts r ON r.OriginalBookingId=h.OriginalBookingId AND r.RequestId=h.RequestId
            WHERE h.TargetBookingId={bookingId} AND r.State IN(2,3) AND r.Disposition IS NULL
            """).AnyAsync(n => n > 0, ct))
            return HoldExpiryOutcome.AwaitBankInquiry;
        var orderId = await db.Set<Purchase>().Where(x => x.BookingId == bookingId).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        if (orderId.HasValue)
        {
            await LockAsync("SELECT Id FROM dbo.Purchases WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", orderId.Value, ct);
            var ids = await db.Set<PurchasePayment>().Where(x => x.PurchaseId == orderId.Value).Select(x => x.Id).OrderBy(x => x).ToListAsync(ct);
            foreach (var id in ids) await LockAsync("SELECT Id FROM dbo.PurchasePayments WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", id, ct);

            if (await db.Set<PurchasePayment>().AnyAsync(p => ids.Contains(p.Id) && p.State == PaymentState.Received, ct) ||
                await db.Set<GatewayAttempt>().AnyAsync(a => ids.Contains(a.PaymentId) && (a.State == PaymentState.Received || a.FundsReceivedUtc != null), ct))
                return HoldExpiryOutcome.AwaitFundsReconciliation;

            var payments = await db.Set<PurchasePayment>().Where(x => ids.Contains(x.Id)).ToListAsync(ct);
            var attempts = await db.Set<GatewayAttempt>().AsNoTracking().Where(x => ids.Contains(x.PaymentId)).ToListAsync(ct);
            if (attempts.Any(a => a.State is PaymentState.Created or PaymentState.Verifying or PaymentState.Uncertain) ||
                payments.Any(p => p.GatewayRial > 0 &&
                    (p.State is PaymentState.Verifying or PaymentState.Uncertain) && !attempts.Any(a => a.PaymentId == p.Id)))
                return HoldExpiryOutcome.AwaitBankInquiry;

            var holds = await db.Set<WalletHold>().Where(x => ids.Contains(x.PaymentId) && x.ResolutionDocumentId == null &&
                x.ReleasedUtc == null).ToListAsync(ct);
            foreach (var account in holds.Select(h => h.WalletAccountId).Distinct().OrderBy(x => x))
                if (!await LockAsync("SELECT Id FROM dbo.LedgerAccounts WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", account, ct))
                    return HoldExpiryOutcome.AwaitWalletRelease;
            // A wallet hold is a reservation of existing credit, not a debit. Releasing it moves no money.
            foreach (var hold in holds) hold.ReleasedUtc = now;
            foreach (var payment in payments.Where(p => p.State is PaymentState.Created or PaymentState.Verifying or PaymentState.Uncertain))
                payment.State = PaymentState.Declined;
        }

        booking.State = BookingState.Expired;
        db.Add(new OutboxEvent { Id = Guid.NewGuid(), EventKey = $"booking-hold-expired:{bookingId:N}",
            ContractName = "booking-hold-expired", ContractVersion = 1, OccurredUtc = now,
            PayloadJson = JsonSerializer.Serialize(new { BookingId = bookingId }) });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return HoldExpiryOutcome.Expired;
    }

    private async Task<bool> LockAsync(string sql, Guid id, CancellationToken ct)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = sql;
        var parameter = cmd.CreateParameter();
        parameter.ParameterName = "@id"; parameter.DbType = DbType.Guid; parameter.Value = id;
        cmd.Parameters.Add(parameter);
        return await cmd.ExecuteScalarAsync(ct) is Guid;
    }
}

