using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum VisitCredentialIssueOutcome { Invalid, Missing, Forbidden, TooLate, AlreadyIssued, Issued }
public sealed record VisitCredentialIssue(VisitCredentialIssueOutcome Outcome, string? Pin = null, string? Qr = null);

public sealed class VisitCredentialIssueWriter(KafeDbContext db, TimeProvider clock, VisitCredentialHasher hasher, PreviewVisitCodeDeriver? previewDerivation = null)
{
    public async Task<VisitCredentialIssue> IssueAsync(Guid customer, Guid bookingId, VisitDeadlines policy,
        bool replace, CancellationToken ct = default)
    {
        if (customer == Guid.Empty || bookingId == Guid.Empty || policy is null ||
            policy.ReservedMinutes < 0 || policy.ReleaseMinutes <= policy.ReservedMinutes ||
            policy.NoShowMinutes <= policy.ReleaseMinutes || policy.NoShowMinutes > 360)
            return new(VisitCredentialIssueOutcome.Invalid);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh credential context.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Bookings", bookingId, ct)) return new(VisitCredentialIssueOutcome.Missing);
        var b = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == bookingId, ct);
        if (b.CustomerId != customer) return new(VisitCredentialIssueOutcome.Forbidden);
        var now = clock.GetUtcNow();
        var deadline = b.StartsUtc.AddMinutes(policy.NoShowMinutes);
        var extended = await db.Set<BookingExtension>().Where(e => e.BookingId == b.Id && e.State == ReviewState.Accepted)
            .Select(e => (DateTimeOffset?)e.RequestedUntilUtc).MaxAsync(ct);
        if (extended is { } e && e > deadline) deadline = e;
        if (b.State != BookingState.Confirmed || now >= deadline || await db.Set<Visit>().AnyAsync(v => v.BookingId == b.Id, ct))
            return new(VisitCredentialIssueOutcome.TooLate);
        var paid = await (from p in db.Set<PurchasePayment>().AsNoTracking()
            join o in db.Set<Purchase>().AsNoTracking() on p.PurchaseId equals o.Id
            where o.BookingId == b.Id && p.State == PaymentState.Received && !p.IsOnsiteIncrease
            select new { Payment = p, Order = o }).SingleOrDefaultAsync(ct);
        if (paid is null) return new(VisitCredentialIssueOutcome.TooLate);
        var confirmed = paid.Payment.TotalRial > 0
            ? await db.Set<LedgerDocument>().AnyAsync(d => d.PurchaseId == paid.Order.Id &&
                d.EventKey == $"checkout:initial:{paid.Payment.Id:N}", ct)
            : await InitialCheckoutEvidence.IsConfirmedAsync(db, paid.Order, paid.Payment, ct);
        if (!confirmed) return new(VisitCredentialIssueOutcome.TooLate);
        var old = await db.Set<EntryCredential>().Where(x => x.BookingId == b.Id).ToListAsync(ct);
        if (old.Any(c => c.InvalidatedUtc == null) && !replace) return new(VisitCredentialIssueOutcome.AlreadyIssued);
        var used = old.Select(x => x.SecretDigest).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var active in old.Where(x => x.InvalidatedUtc == null)) active.InvalidatedUtc = now;
        await db.SaveChangesAsync(ct);
        string New(EntryCredentialKind kind)
        {
            for (var i = 0; i < 30; i++)
            {
                var credentialId = previewDerivation?.NewRowId() ?? Guid.NewGuid();
                var presented = previewDerivation?.Derive(b.Id, kind, credentialId) ?? (kind == EntryCredentialKind.ShortCode
                    ? RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture)
                    : Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
                var hash = hasher.Digest(b.Id, kind, presented);
                if (!used.Add(hash)) continue;
                db.Add(new EntryCredential { Id = credentialId, BookingId = b.Id, Kind = kind, SecretDigest = hash, ExpiresUtc = deadline });
                return presented;
            }
            throw new InvalidOperationException("Fresh entry credentials unavailable.");
        }
        var pin = New(EntryCredentialKind.ShortCode);
        var qr = New(EntryCredentialKind.Qr);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(VisitCredentialIssueOutcome.Issued, pin, qr);
    }
}