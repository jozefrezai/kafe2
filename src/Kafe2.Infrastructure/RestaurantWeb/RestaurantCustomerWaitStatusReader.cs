using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record RestaurantCustomerWaitStatus(Guid EntryId, short PartySize,
    DateTimeOffset WindowStartUtc, DateTimeOffset WindowEndUtc, int? Position);

/// <summary>Shows only the authenticated customer's open entry in the selected restaurant.</summary>
public sealed class RestaurantCustomerWaitStatusReader(KafeRestaurantWebDbContext db, TimeProvider clock)
{
    public async Task<RestaurantCustomerWaitStatus?> ReadAsync(Guid customer, Guid branch, CancellationToken ct=default)
    {
        if (customer == Guid.Empty || branch == Guid.Empty) return null;
        var now = clock.GetUtcNow().ToUniversalTime();
        var rows = await db.Database.SqlQuery<RestaurantCustomerWaitStatus>($"""
            SELECT e.Id AS EntryId,e.PartySize,e.WindowStartUtc,e.WindowEndUtc,
                CASE WHEN e.State=1 THEN 1+(SELECT COUNT(*) FROM v3.RestaurantWaitEntries q
                    WHERE q.BranchId=e.BranchId AND q.State=1 AND q.IsOpen=1 AND q.WindowEndUtc>{now}
                      AND (q.RegisteredUtc<e.RegisteredUtc OR
                         (q.RegisteredUtc=e.RegisteredUtc AND q.Priority<e.Priority))) END AS Position
            FROM v3.RestaurantWaitEntries e
            WHERE e.BranchId={branch} AND e.CustomerId={customer} AND e.IsOpen=1
              AND ((e.State=1 AND e.WindowEndUtc>{now}) OR e.State=2)
            """).ToListAsync(ct);
        return rows.SingleOrDefault();
    }
}