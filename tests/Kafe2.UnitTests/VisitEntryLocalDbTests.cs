using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class VisitEntryLocalDbTests
{
    [LocalDbFact]
    public async Task ConcurrentQrAndShortCodeCanAdmitOnlyOnce()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var hasher = new VisitCredentialHasher(RandomNumberGenerator.GetBytes(32));
        var qr = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        const string shortCode = "001234"; // synthetic fixture
        var start = Phase02SqlFixture.Noon;
        var now = new Phase02SqlFixture.FixedClock(start.AddMinutes(10));
        seed.AddRange(
            new EntryCredential { Id = Guid.NewGuid(), BookingId = data.Booking, Kind = EntryCredentialKind.ShortCode,
                SecretDigest = hasher.Digest(data.Booking, EntryCredentialKind.ShortCode, shortCode), ExpiresUtc = start.AddHours(1) },
            new EntryCredential { Id = Guid.NewGuid(), BookingId = data.Booking, Kind = EntryCredentialKind.Qr,
                SecretDigest = hasher.Digest(data.Booking, EntryCredentialKind.Qr, qr), ExpiresUtc = start.AddHours(1) });
        await seed.SaveChangesAsync();

        await using var denied = Phase02SqlFixture.Context();
        Assert.Equal(EntryOutcome.Forbidden, await new VisitEntryWriter(denied, now, hasher)
            .RecordAsync(data.Other, data.Branch, data.Booking, EntryCredentialKind.Qr, qr, new()));
        await using var invalid = Phase02SqlFixture.Context();
        Assert.Equal(EntryOutcome.Invalid, await new VisitEntryWriter(invalid, now, hasher)
            .RecordAsync(data.Owner, data.Branch, data.Booking, EntryCredentialKind.ShortCode, "999999", new()));
        await using var left = Phase02SqlFixture.Context();
        await using var right = Phase02SqlFixture.Context();
        var outcomes = await Task.WhenAll(
            new VisitEntryWriter(left, now, hasher).RecordAsync(data.Owner, data.Branch, data.Booking, EntryCredentialKind.ShortCode, shortCode, new()),
            new VisitEntryWriter(right, now, hasher).RecordAsync(data.Owner, data.Branch, data.Booking, EntryCredentialKind.Qr, qr, new()));
        Assert.Single(outcomes, x => x == EntryOutcome.Recorded);
        Assert.Single(outcomes, x => x == EntryOutcome.AlreadyRecorded);
        await using var audit = Phase02SqlFixture.Context();
        Assert.Equal(1, await audit.Set<Visit>().CountAsync(x => x.BookingId == data.Booking));
        Assert.Equal(2, await audit.Set<EntryCredential>().CountAsync(x => x.BookingId == data.Booking && x.InvalidatedUtc != null));
        Assert.Equal(1, await audit.Set<OutboxEvent>().CountAsync(x => x.EventKey == $"visit-recorded:{data.Booking:N}"));
    }
}
