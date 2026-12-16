using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public sealed class VisitCredentialHasher
{
    private readonly byte[] key;

    // Obtain this purpose-specific key from protected configuration, never from a code default.
    public VisitCredentialHasher(byte[] secretKey)
    {
        ArgumentNullException.ThrowIfNull(secretKey);
        if (secretKey.Length < 32) throw new ArgumentException("An independent key of at least 32 bytes is required.");
        key = secretKey.ToArray();
    }
    public string Digest(Guid bookingId, EntryCredentialKind kind, string presented)
    {
        ArgumentNullException.ThrowIfNull(presented);
        var shape = kind switch
        {
            EntryCredentialKind.ShortCode => presented.Length == 6 && presented.All(c => c is >= '0' and <= '9'),
            EntryCredentialKind.Qr => presented.Length == 64 && presented.All(c => char.IsAsciiHexDigit(c)),
            _ => false
        };
        if (bookingId == Guid.Empty || !shape) throw new ArgumentException("Invalid credential shape.");
        var normalized = kind == EntryCredentialKind.Qr ? presented.ToUpperInvariant() : presented;
        var data = Encoding.UTF8.GetBytes($"kafe2:visit:v1:{bookingId:N}:{(int)kind}:{normalized}");
        return Convert.ToHexString(HMACSHA256.HashData(key, data));
    }
}

public enum EntryOutcome { Missing, Forbidden, Invalid, TimingOrCapacity, Recorded, AlreadyRecorded }

public sealed class VisitEntryWriter(KafeDbContext db, TimeProvider clock, VisitCredentialHasher credentialHasher)
{
    public async Task<EntryOutcome> RecordAsync(Guid authenticatedBranchActor, Guid branchId, Guid bookingId,
        EntryCredentialKind credentialKind, string presentedCode, VisitDeadlines policy, CancellationToken ct = default)
    {
        if (authenticatedBranchActor == Guid.Empty || branchId == Guid.Empty || bookingId == Guid.Empty)
            return EntryOutcome.Missing;
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh context for the entry transaction.");
        var access = new BranchAccessReader(db);
        if (!await access.CanOwnerReadAsync(authenticatedBranchActor, branchId, ct) &&
            !await access.HasScopedPermissionAsync(authenticatedBranchActor, branchId, "Visits.Record", ct))
            return EntryOutcome.Forbidden;
        string digest;
        try { digest = credentialHasher.Digest(bookingId, credentialKind, presentedCode); }
        catch (ArgumentException) { return EntryOutcome.Invalid; }

        var resource = await db.Bookings.AsNoTracking().Where(x => x.Id == bookingId && x.BranchId == branchId)
            .Select(x => (Guid?)x.SeatResourceId).SingleOrDefaultAsync(ct);
        if (resource is null) return EntryOutcome.Missing;

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // Capacity writers serialize on the seat row before changing allocations.
        if (!await LockAsync("SELECT Id FROM dbo.SeatResources WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", resource.Value, ct)
            || !await LockAsync("SELECT Id FROM dbo.Bookings WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;", bookingId, ct))
            return EntryOutcome.Missing;
        var booking = await db.Bookings.SingleOrDefaultAsync(x => x.Id == bookingId && x.BranchId == branchId, ct);
        if (booking is null) return EntryOutcome.Missing;
        if (booking.SeatResourceId != resource) return EntryOutcome.TimingOrCapacity;
        if (booking.State == BookingState.Arrived || await db.Set<Visit>().AnyAsync(x => x.BookingId == bookingId, ct))
            return EntryOutcome.AlreadyRecorded;
        if (booking.State != BookingState.Confirmed) return EntryOutcome.TimingOrCapacity;

        var now = clock.GetUtcNow();
        var active = await db.Set<EntryCredential>().Where(x => x.BookingId == bookingId && x.InvalidatedUtc == null).ToListAsync(ct);
        var selected = active.SingleOrDefault(x => x.Kind == credentialKind);
        if (selected is null || now >= selected.ExpiresUtc || !EqualDigest(selected.SecretDigest, digest))
            return EntryOutcome.Invalid;

        var extension = await db.Set<BookingExtension>().Where(x => x.BookingId == bookingId && x.State == ReviewState.Accepted)
            .Select(x => (DateTimeOffset?)x.RequestedUntilUtc).MaxAsync(ct);
        var timing = new VisitAndInvoiceTiming(clock).GetVisitDecision(booking.StartsUtc, policy, false, extension);
        if (timing.Stage == VisitStage.CapacityRequired)
        {
            var end = booking.BlocksUntilUtc > now ? booking.BlocksUntilUtc : now.AddMinutes(1);
            var released = LateTableReleaseWriter.ReleasedSlots(db);
            var conflicts = await db.Bookings.AnyAsync(x => x.Id != booking.Id && x.BranchId == branchId &&
                x.SeatResourceId == resource && x.StartsUtc < end && x.BlocksUntilUtc > now &&
                (x.State == BookingState.Held || x.State == BookingState.Confirmed && !released.Contains(x.Id) || x.State == BookingState.Arrived), ct) ||
                await db.Set<BranchClosure>().AnyAsync(x => x.BranchId == branchId &&
                    (x.SeatResourceId == null || x.SeatResourceId == resource) && x.StartsUtc < end && x.EndsUtc > now, ct) ||
                await db.Set<SeatOccupancy>().AnyAsync(x => x.BranchId == branchId && x.SeatResourceId == resource &&
                    x.StartsUtc < end && x.EndsUtc > now, ct);
            if (conflicts) return EntryOutcome.TimingOrCapacity;
        }
        else if (!timing.MayAcceptArrival)
            return EntryOutcome.TimingOrCapacity;

        foreach (var code in active) code.InvalidatedUtc = now;
        var visitId = Guid.NewGuid();
        await LateTableReleaseWriter.ReclaimAsync(db, booking.Id, now, ct);
        booking.State = BookingState.Arrived;
        db.Add(new Visit { Id = visitId, BookingId = bookingId, EntryCredentialId = selected.Id, ArrivedUtc = now });
        db.Add(new OutboxEvent
        {
            Id = Guid.NewGuid(), EventKey = $"visit-recorded:{bookingId:N}", ContractName = "visit-recorded",
            ContractVersion = 1, OccurredUtc = now, PayloadJson = JsonSerializer.Serialize(new { BookingId = bookingId, VisitId = visitId })
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return EntryOutcome.Recorded;
    }

    private static bool EqualDigest(string stored, string expected)
    {
        if (stored.Length != 64) return false;
        try { return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(stored), Convert.FromHexString(expected)); }
        catch (FormatException) { return false; }
    }

    private async Task<bool> LockAsync(string sql, Guid id, CancellationToken ct)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = sql;
        var p = cmd.CreateParameter();
        p.ParameterName = "@id"; p.DbType = DbType.Guid; p.Value = id;
        cmd.Parameters.Add(p);
        return await cmd.ExecuteScalarAsync(ct) is Guid;
    }
}
