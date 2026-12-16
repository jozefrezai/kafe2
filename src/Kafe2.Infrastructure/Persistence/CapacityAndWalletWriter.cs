using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Data;
using System.Data.Common;

namespace Kafe2.Infrastructure.Persistence;

/// <summary>DB primitives for the application layer; callers still authorize each actor and command.</summary>
public sealed class CapacityAndWalletWriter(KafeDbContext db)
{
    public async Task<bool> TryCreateHoldAsync(Booking hold, CancellationToken ct = default)
    {
        if (hold.Id == Guid.Empty || hold.CustomerId == Guid.Empty || hold.State != BookingState.Held ||
            hold.PartySize <= 0 || hold.StartsUtc >= hold.VisitEndsUtc || hold.VisitEndsUtc > hold.BlocksUntilUtc ||
            hold.HoldExpiresUtc is null)
            throw new ArgumentException("Invalid hold.", nameof(hold));

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // All reservation writers must serialize on the same customer and seat resource rows.
        if (!await ExistsAndLockAsync("SELECT Id FROM dbo.AspNetUsers WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id", hold.CustomerId, ct) ||
            !await ExistsAndLockAsync("SELECT Id FROM dbo.SeatResources WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id", hold.SeatResourceId, ct))
            return false;
        var seatMatches = await db.SeatResources.AnyAsync(x => x.Id == hold.SeatResourceId &&
            x.BranchId == hold.BranchId && x.OnlineSeats >= hold.PartySize, ct);
        if (!seatMatches || await db.Bookings.AnyAsync(x => x.CustomerId == hold.CustomerId && x.State == BookingState.Held, ct))
            return false;
        var start = hold.StartsUtc;
        var end = hold.BlocksUntilUtc;
        if (await db.Set<BranchClosure>().AnyAsync(x => x.BranchId == hold.BranchId &&
            (x.SeatResourceId == null || x.SeatResourceId == hold.SeatResourceId) && x.StartsUtc < end && start < x.EndsUtc, ct) ||
            await db.Set<SeatOccupancy>().AnyAsync(x => x.BranchId == hold.BranchId && x.SeatResourceId == hold.SeatResourceId &&
            x.StartsUtc < end && start < x.EndsUtc, ct) ||
            await db.Bookings.AnyAsync(x => x.BranchId == hold.BranchId && x.SeatResourceId == hold.SeatResourceId &&
            (x.State == BookingState.Held || x.State == BookingState.Confirmed || x.State == BookingState.Arrived) &&
            x.StartsUtc < end && start < x.BlocksUntilUtc, ct))
            return false;
        db.Bookings.Add(hold);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<bool> TryReserveWalletAsync(WalletHold hold, CancellationToken ct = default)
    {
        if (hold.Id == Guid.Empty || hold.AmountRial <= 0 || hold.ResolutionDocumentId is not null)
            throw new ArgumentException("Invalid wallet hold.", nameof(hold));
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await ExistsAndLockAsync("SELECT Id FROM dbo.LedgerAccounts WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id", hold.WalletAccountId, ct))
            return false;
        var owner = await db.Set<LedgerAccount>()
            .Where(x => x.Id == hold.WalletAccountId && x.Kind == LedgerAccountKind.CustomerWallet)
            .Select(x => x.CustomerId).SingleOrDefaultAsync(ct);
        if (owner is null || !await db.Set<PurchasePayment>().AnyAsync(x => x.Id == hold.PaymentId &&
            x.RequestedById == owner && x.WalletRial == hold.AmountRial && x.State == PaymentState.Created, ct))
            return false;
        var previous = await db.Set<WalletHold>().SingleOrDefaultAsync(x => x.PaymentId == hold.PaymentId, ct);
        if (previous is not null)
            return previous.WalletAccountId == hold.WalletAccountId &&
                previous.AmountRial == hold.AmountRial && previous.ResolutionDocumentId is null && previous.ReleasedUtc is null;
        // Wallet accounts are liability accounts. Until reconciliation resolves a hold, do not free it merely by wall-clock expiry.
        var balanceRow = await db.Set<LedgerEntry>().Where(x => x.AccountId == hold.WalletAccountId)
            .GroupBy(_ => 1).Select(g => g.Sum(x => x.Side == EntrySide.Credit ? (decimal)x.AmountRial : -(decimal)x.AmountRial))
            .SingleOrDefaultAsync(ct);
        var reserved = await db.Set<WalletHold>().Where(x => x.WalletAccountId == hold.WalletAccountId && x.ResolutionDocumentId == null && x.ReleasedUtc == null)
            .GroupBy(_ => 1).Select(g => g.Sum(x => (decimal)x.AmountRial)).SingleOrDefaultAsync(ct);
        if (balanceRow - reserved < hold.AmountRial)
            return false;
        db.Set<WalletHold>().Add(hold);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task<bool> ExistsAndLockAsync(string constantSql, Guid id, CancellationToken ct)
    {
        var transaction = db.Database.CurrentTransaction ?? throw new InvalidOperationException("Transaction required.");
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = constantSql;
        DbParameter idParameter = command.CreateParameter();
        idParameter.ParameterName = "@id";
        idParameter.DbType = DbType.Guid;
        idParameter.Value = id;
        command.Parameters.Add(idParameter);
        return await command.ExecuteScalarAsync(ct) is Guid;
    }
}


