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
    internal static IQueryable<LedgerAccount> AccountScope(KafeDbContext db,Guid authenticatedCustomer)=>
        db.Set<LedgerAccount>().AsNoTracking().Where(a=>a.Kind==LedgerAccountKind.CustomerWallet&&
            a.BranchId==null&&a.CustomerId==authenticatedCustomer);
    internal static IQueryable<LedgerEntry> Personal(KafeDbContext db,Guid id)=>
        db.Set<LedgerEntry>().AsNoTracking().Where(e=>e.AccountId==id);
    // Default EF SqlServer bigint-to-decimal casts use decimal(18,2), which
    // overflows legitimate large whole-rial entries. Sum exact integers at
    // precision 38, then return the bounded .NET decimal representation.
    // Parameter interpolation is used for the already locked, scoped account.
    internal static IQueryable<decimal> Balance(KafeDbContext db,Guid id)=>
        db.Database.SqlQuery<decimal>($"""
            SELECT CONVERT(decimal(29,0),COALESCE(SUM(CASE WHEN [Side]=2
                THEN CONVERT(decimal(38,0),[AmountRial]) ELSE -CONVERT(decimal(38,0),[AmountRial]) END),
                CONVERT(decimal(38,0),0))) AS [Value]
            FROM dbo.LedgerEntries WHERE [AccountId]={id}
            """);
    internal static IQueryable<decimal> Reserved(KafeDbContext db,Guid id)=>
        db.Database.SqlQuery<decimal>($"""
            SELECT CONVERT(decimal(29,0),COALESCE(SUM(CONVERT(decimal(38,0),[AmountRial])),
                CONVERT(decimal(38,0),0))) AS [Value]
            FROM dbo.WalletHolds WHERE [WalletAccountId]={id}
                AND [ResolutionDocumentId] IS NULL AND [ReleasedUtc] IS NULL
            """);
    internal static IQueryable<WalletActivity> Movements(KafeDbContext db,IQueryable<LedgerEntry> personal,int take)=>
        (from line in personal join document in db.Set<LedgerDocument>().AsNoTracking() on line.DocumentId equals document.Id
         orderby document.CreatedUtc descending,document.Id,line.LineNumber
         select new WalletActivity(document.CreatedUtc,line.Side==EntrySide.Credit,line.AmountRial)).Take(take);
    public async Task<CustomerWalletView?> ReadAsync(Guid authenticatedCustomer, int take = 20, CancellationToken ct = default)
    {
        if (authenticatedCustomer == Guid.Empty || take is <1 or >50) return null;
        if (!await db.Users.AnyAsync(u => u.Id == authenticatedCustomer, ct)) return null;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var scope = AccountScope(db,authenticatedCustomer);
        var account = await scope.Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
        if (account is not { } id) return new CustomerWalletView(0, 0, 0, []);
        if (!await BookingAllocation.Lock(db, "LedgerAccounts", id, ct)) return null;
        // Recheck the account's exact global customer ownership under the same row lock.
        if (!await scope.AnyAsync(a=>a.Id==id,ct)) return null;
        var personal = Personal(db,id);
        var total = await Balance(db,id).SingleAsync(ct);
        // A hold still counts until reconciled, even if its requested expiry time has passed.
        var reserved = await Reserved(db,id).SingleAsync(ct);
        var movements = await Movements(db,personal,take).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return new(total, reserved, Math.Max(total - reserved, 0), movements);
    }
}
