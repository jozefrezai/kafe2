using System.Data;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

/// <summary>Preview-only travel notification. Never sends a message or makes a booking.
/// The latest booking is read under the existing booking lock; the display's exclusive
/// BlocksUntilUtc boundary is enforced even if lifecycle processing has not changed State.</summary>
public sealed class PreviewBookingTravelWriter(KafeDbContext db, TimeProvider clock)
{
    public static bool CanReport(Booking? booking, Guid customer, Guid bookingId, DateTimeOffset now) =>
        customer != Guid.Empty && bookingId != Guid.Empty && booking is not null &&
        booking.Id == bookingId && booking.CustomerId == customer && booking.State == BookingState.Confirmed &&
        now < booking.BlocksUntilUtc;

    public async Task<bool> ReportAsync(Guid customer, Guid bookingId, CancellationToken ct = default)
    {
        if (customer == Guid.Empty || bookingId == Guid.Empty) return false;
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh preview travel context.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Bookings", bookingId, ct)) return false;
        var booking = await db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == bookingId, ct);
        var now = clock.GetUtcNow();
        if (!CanReport(booking, customer, bookingId, now)) return false;
        var key = $"booking-on-my-way:{bookingId:N}";
        if (!await db.Set<OutboxEvent>().AnyAsync(e => e.EventKey == key, ct))
        {
            // Same timestamp governs both deadline and recorded occurrence, after the booking lock.
            db.Add(new OutboxEvent { Id = Guid.NewGuid(), EventKey = key, ContractName = "booking-on-my-way", ContractVersion = 1,
                OccurredUtc = now, PayloadJson = JsonSerializer.Serialize(new { BookingId = bookingId }) });
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return true;
    }
}
