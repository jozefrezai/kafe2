using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public enum TransferOutcome { Missing, Invalid, Forbidden, WindowClosed, ConflictingPendingRequest, Requested, Accepted, Replayed }
public sealed record TransferResult(TransferOutcome Outcome, Guid? TransferId = null, string? ShortCode = null, string? QrCode = null);

public sealed class BookingTransferWriter(KafeDbContext db, TimeProvider clock, VisitCredentialHasher admission, byte[] destinationKey, PreviewVisitCodeDeriver? previewDerivation = null)
{
    private readonly byte[] key = destinationKey is { Length: >= 32 } ? destinationKey.ToArray()
        : throw new ArgumentException("Supply an independent protected transfer-lookup key.");

    public async Task<TransferResult> RequestAsync(Guid authenticatedDonor, Guid bookingId, string receiverE164,
        CancellationToken ct = default)
    {
        if (authenticatedDonor == Guid.Empty || bookingId == Guid.Empty || !IsE164(receiverE164))
            return new(TransferOutcome.Invalid);
        EnsureFresh();
        var hash = Lookup(receiverE164);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockBookingAsync(bookingId, ct)) return new(TransferOutcome.Missing);
        var booking = await db.Bookings.SingleAsync(b => b.Id == bookingId, ct);
        if (booking.CustomerId != authenticatedDonor) return new(TransferOutcome.Forbidden);
        var now = clock.GetUtcNow();
        if (booking.State != BookingState.Confirmed || now >= booking.StartsUtc.AddMinutes(60) ||
            await db.Set<Visit>().AnyAsync(x => x.BookingId == bookingId, ct))
            return new(TransferOutcome.WindowClosed);
        if (await db.Users.AnyAsync(u => u.Id == authenticatedDonor && u.PhoneNumber == receiverE164, ct))
            return new(TransferOutcome.Invalid);
        var pending = await db.Set<BookingTransfer>().SingleOrDefaultAsync(x => x.BookingId == bookingId && x.State == ReviewState.Pending, ct);
        if (pending is not null)
            return StringComparer.Ordinal.Equals(pending.RecipientLookupHash, hash)
                ? new(TransferOutcome.Replayed, pending.Id) : new(TransferOutcome.ConflictingPendingRequest);

        var transfer = new BookingTransfer { Id = Guid.NewGuid(), BookingId = bookingId,
            RequestedById = authenticatedDonor, RecipientLookupHash = hash, State = ReviewState.Pending };
        db.Add(transfer);
        RecordEvent("booking-transfer-requested", transfer, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(TransferOutcome.Requested, transfer.Id);
    }

    public async Task<TransferResult> AcceptAsync(Guid authenticatedReceiver, Guid transferId, CancellationToken ct = default)
    {
        if (authenticatedReceiver == Guid.Empty || transferId == Guid.Empty) return new(TransferOutcome.Invalid);
        EnsureFresh();
        var id = await db.Set<BookingTransfer>().AsNoTracking().Where(t => t.Id == transferId)
            .Select(t => (Guid?)t.BookingId).SingleOrDefaultAsync(ct);
        if (id is null) return new(TransferOutcome.Missing);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockBookingAsync(id.Value, ct)) return new(TransferOutcome.Missing);
        var transfer = await db.Set<BookingTransfer>().SingleAsync(t => t.Id == transferId, ct);
        var booking = await db.Bookings.SingleAsync(b => b.Id == id, ct);
        if (transfer.State == ReviewState.Accepted)
            return transfer.RecipientId == authenticatedReceiver && booking.CustomerId == authenticatedReceiver
                ? new(TransferOutcome.Replayed, transferId) : new(TransferOutcome.Forbidden);
        var mobile = await db.Users.AsNoTracking().Where(u => u.Id == authenticatedReceiver && u.PhoneNumberConfirmed)
            .Select(u => u.PhoneNumber).SingleOrDefaultAsync(ct);
        if (authenticatedReceiver == transfer.RequestedById || mobile is null ||
            !FixedDigestEquals(transfer.RecipientLookupHash, Lookup(mobile))) return new(TransferOutcome.Forbidden);

        var now = clock.GetUtcNow();
        var entryDeadline = booking.StartsUtc.AddMinutes(60);
        if (booking.CustomerId != transfer.RequestedById || transfer.State != ReviewState.Pending ||
            booking.State != BookingState.Confirmed || now >= entryDeadline ||
            await db.Set<Visit>().AnyAsync(x => x.BookingId == booking.Id, ct))
            return new(TransferOutcome.WindowClosed);

        var oldCredentials = await db.Set<EntryCredential>().Where(x => x.BookingId == booking.Id && x.InvalidatedUtc == null).ToListAsync(ct);
        foreach (var code in oldCredentials) code.InvalidatedUtc = now;
        // Release both filtered unique-index slots before adding replacement credentials, in the same transaction.
        await db.SaveChangesAsync(ct);
        var previouslyIssued = await db.Set<EntryCredential>().AsNoTracking().Where(x => x.BookingId == booking.Id)
            .Select(x => x.SecretDigest).ToListAsync(ct);
        var seen = previouslyIssued.ToHashSet(StringComparer.OrdinalIgnoreCase);
        (Guid Id, string Value) NewToken(EntryCredentialKind kind)
        {
            for (var i = 0; i < 30; i++)
            {
                var credentialId = previewDerivation?.NewRowId() ?? Guid.NewGuid();
                var candidate = previewDerivation?.Derive(booking.Id, kind, credentialId) ?? (kind == EntryCredentialKind.ShortCode
                    ? RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture)
                    : Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
                if (seen.Add(admission.Digest(booking.Id, kind, candidate))) return (credentialId, candidate);
            }
            throw new InvalidOperationException("Could not choose a fresh credential.");
        }
        var (pinId, shortCode) = NewToken(EntryCredentialKind.ShortCode);
        var (qrId, qr) = NewToken(EntryCredentialKind.Qr);
        db.AddRange(
            new EntryCredential { Id = pinId, BookingId = booking.Id, Kind = EntryCredentialKind.ShortCode,
                SecretDigest = admission.Digest(booking.Id, EntryCredentialKind.ShortCode, shortCode), ExpiresUtc = entryDeadline },
            new EntryCredential { Id = qrId, BookingId = booking.Id, Kind = EntryCredentialKind.Qr,
                SecretDigest = admission.Digest(booking.Id, EntryCredentialKind.Qr, qr), ExpiresUtc = entryDeadline });
        booking.CustomerId = authenticatedReceiver;
        transfer.RecipientId = authenticatedReceiver;
        transfer.State = ReviewState.Accepted;
        RecordEvent("booking-transfer-accepted", transfer, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(TransferOutcome.Accepted, transferId, shortCode, qr);
    }

    private string Lookup(string mobile) => Convert.ToHexString(HMACSHA256.HashData(key,
        Encoding.UTF8.GetBytes("kafe2:transfer:destination:v1:" + mobile)));
    private static bool IsE164(string mobile) => mobile is { Length: >= 10 and <= 16 } && mobile[0] == '+' &&
        mobile[1] is >= '1' and <= '9' && mobile.Skip(2).All(c => c is >= '0' and <= '9');
    private static bool FixedDigestEquals(string old, string current)
    {
        if (old.Length != 64) return false;
        try { return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(old), Convert.FromHexString(current)); }
        catch (FormatException) { return false; }
    }
    private void EnsureFresh()
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh context for a transfer operation.");
    }
    private void RecordEvent(string kind, BookingTransfer transfer, DateTimeOffset now) => db.Add(new OutboxEvent
    {
        Id = Guid.NewGuid(), EventKey = $"{kind}:{transfer.Id:N}", ContractName = kind, ContractVersion = 1,
        OccurredUtc = now, PayloadJson = JsonSerializer.Serialize(new { transfer.BookingId, TransferId = transfer.Id })
    });
    private async Task<bool> LockBookingAsync(Guid id, CancellationToken ct)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = "SELECT Id FROM dbo.Bookings WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;";
        var p = cmd.CreateParameter();
        p.ParameterName = "@id"; p.DbType = DbType.Guid; p.Value = id;
        cmd.Parameters.Add(p);
        return await cmd.ExecuteScalarAsync(ct) is Guid;
    }
}

