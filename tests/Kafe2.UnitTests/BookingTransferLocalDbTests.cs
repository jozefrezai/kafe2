using System.Security.Cryptography;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class BookingTransferLocalDbTests
{
    [LocalDbFact]
    public async Task OnlyVerifiedIntendedRecipientCanAcceptOnceAndOldTokensAreInvalidated()
    {
        await using var seed = Phase02SqlFixture.Context();
        var bundle = await Phase02SqlFixture.AddOrderAsync(seed);
        var recipient = (await seed.Users.FindAsync(bundle.Other))!;
        recipient.PhoneNumber = "+15550100009";
        recipient.PhoneNumberConfirmed = true;
        var stranger = new KafeUser { Id=Guid.NewGuid(), PhoneNumber="+15550100010", PhoneNumberConfirmed=true };
        seed.Add(stranger);
        var credentialHasher = new VisitCredentialHasher(RandomNumberGenerator.GetBytes(32));
        var key = RandomNumberGenerator.GetBytes(32);
        var now = Phase02SqlFixture.Noon;
        var clock = new Phase02SqlFixture.FixedClock(now.AddMinutes(5));
        var shortCode = "314159";
        var oldQr = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var oldIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        seed.AddRange(
            new EntryCredential { Id=oldIds[0], BookingId=bundle.Booking, Kind=EntryCredentialKind.ShortCode,
                SecretDigest=credentialHasher.Digest(bundle.Booking,EntryCredentialKind.ShortCode,shortCode),ExpiresUtc=now.AddHours(1) },
            new EntryCredential { Id=oldIds[1], BookingId=bundle.Booking, Kind=EntryCredentialKind.Qr,
                SecretDigest=credentialHasher.Digest(bundle.Booking,EntryCredentialKind.Qr,oldQr),ExpiresUtc=now.AddHours(1) });
        await seed.SaveChangesAsync();

        await using var requestDb = Phase02SqlFixture.Context();
        var request = await new BookingTransferWriter(requestDb,clock,credentialHasher,key)
            .RequestAsync(bundle.Customer,bundle.Booking,recipient.PhoneNumber);
        Assert.Equal(TransferOutcome.Requested,request.Outcome);
        Assert.Null(request.ShortCode);
        var id = request.TransferId!.Value;
        await using var unauthorized = Phase02SqlFixture.Context();
        Assert.Equal(TransferOutcome.Forbidden,(await new BookingTransferWriter(unauthorized,clock,credentialHasher,key)
            .AcceptAsync(stranger.Id,id)).Outcome);
        await using var first = Phase02SqlFixture.Context();
        await using var second = Phase02SqlFixture.Context();
        var results = await Task.WhenAll(new BookingTransferWriter(first,clock,credentialHasher,key).AcceptAsync(recipient.Id,id),
            new BookingTransferWriter(second,clock,credentialHasher,key).AcceptAsync(recipient.Id,id));
        var accepted = Assert.Single(results,x=>x.Outcome==TransferOutcome.Accepted);
        var replay = Assert.Single(results,x=>x.Outcome==TransferOutcome.Replayed);
        Assert.NotNull(accepted.ShortCode); Assert.NotNull(accepted.QrCode);
        Assert.Null(replay.ShortCode); Assert.Null(replay.QrCode);
        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(recipient.Id,(await check.Bookings.FindAsync(bundle.Booking))!.CustomerId);
        Assert.Equal(bundle.Customer,(await check.Set<Purchase>().FindAsync(bundle.Purchase))!.PayerId);
        Assert.Equal(2,await check.Set<EntryCredential>().CountAsync(x=>oldIds.Contains(x.Id)&&x.InvalidatedUtc!=null));
        Assert.Equal(2,await check.Set<EntryCredential>().CountAsync(x=>x.BookingId==bundle.Booking&&x.InvalidatedUtc==null));
        var evt = await check.Set<OutboxEvent>().SingleAsync(x=>x.EventKey==$"booking-transfer-accepted:{id:N}");
        Assert.DoesNotContain(recipient.PhoneNumber,evt.PayloadJson);
        Assert.DoesNotContain(accepted.QrCode,evt.PayloadJson);
        Assert.NotEqual(oldQr,accepted.QrCode);
        Assert.NotEqual(shortCode,accepted.ShortCode);
        await using var oldEntry = Phase02SqlFixture.Context();
        Assert.Equal(EntryOutcome.Invalid, await new VisitEntryWriter(oldEntry,clock,credentialHasher)
            .RecordAsync(bundle.Owner,bundle.Branch,bundle.Booking,EntryCredentialKind.ShortCode,shortCode,new()));
        await using var validEntry = Phase02SqlFixture.Context();
        Assert.Equal(EntryOutcome.Recorded, await new VisitEntryWriter(validEntry,clock,credentialHasher)
            .RecordAsync(bundle.Owner,bundle.Branch,bundle.Booking,EntryCredentialKind.ShortCode,accepted.ShortCode!,new()));
    }
}

