using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record WalletActivity(DateTimeOffset RecordedUtc, bool Credit, long AmountRial);
public sealed record CustomerWalletView(decimal BalanceRial, decimal ReservedRial, decimal AvailableRial,
    IReadOnlyList<WalletActivity> Recent);

/// <summary>Read-only customer wallet, global across branches. No withdrawal or expiry operation is exposed.</summary>
public sealed class CustomerWalletReader(KafeDbContext db)
{
    public async Task<CustomerWalletView?> ReadAsync(Guid authenticatedCustomer, int take = 20, CancellationToken ct = default)
    {
        if (authenticatedCustomer == Guid.Empty || take is <1 or >50) return null;
        if (!await db.Users.AnyAsync(u => u.Id == authenticatedCustomer, ct)) return null;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var account = await db.Set<LedgerAccount>().AsNoTracking().Where(a => a.Kind == LedgerAccountKind.CustomerWallet &&
            a.BranchId == null && a.CustomerId == authenticatedCustomer).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
        if (account is not { } id) return new CustomerWalletView(0, 0, 0, []);
        if (!await BookingAllocation.Lock(db, "LedgerAccounts", id, ct)) return null;
        var personal = db.Set<LedgerEntry>().AsNoTracking().Where(e => e.AccountId == id);
        var total = await personal.GroupBy(_ => 1).Select(g => g.Sum(e => e.Side == EntrySide.Credit ?
            (decimal)e.AmountRial : -(decimal)e.AmountRial)).SingleOrDefaultAsync(ct);
        // A hold still counts until reconciled, even if its requested expiry time has passed.
        var reserved = await db.Set<WalletHold>().AsNoTracking().Where(h => h.WalletAccountId == id &&
            h.ResolutionDocumentId == null && h.ReleasedUtc == null).GroupBy(_ => 1)
            .Select(g => g.Sum(h => (decimal)h.AmountRial)).SingleOrDefaultAsync(ct);
        var movements = await (from line in personal join document in db.Set<LedgerDocument>().AsNoTracking() on line.DocumentId equals document.Id
            orderby document.CreatedUtc descending, document.Id, line.LineNumber
            select new WalletActivity(document.CreatedUtc, line.Side == EntrySide.Credit, line.AmountRial)).Take(take).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return new(total, reserved, Math.Max(total - reserved, 0), movements);
    }
}
