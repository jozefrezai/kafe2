using System.Security.Cryptography;
using System.Text.Json;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.DataProtection;

namespace Kafe2.Web.Api;

public sealed record RestaurantReviewedCredit(Guid RequestKey, Guid CustomerId, Guid BranchId, Guid OfferId,
    DateTimeOffset StartsUtc, int Guests, long CreditRial, long ReviewedTotalRial, DateTimeOffset IssuedUtc,
    DateTimeOffset ExpiresUtc);

/// <summary>Short-lived server-protected review details. Not a booking, payment, or substitute for atomic checkout price validation.</summary>
public sealed class RestaurantOfferReviewReceipt(IDataProtectionProvider protection, TimeProvider clock)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private readonly IDataProtector protector = protection.CreateProtector("Kafe2.Restaurant.ReviewedCredit.Local.v1");

    public string? Issue(CustomerSessionPrincipal actor, Guid selectedBranch, ModelOfferFact offer, int guests, long creditRial)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        if (actor.CustomerId == Guid.Empty || actor.ExpiresUtc <= now || selectedBranch == Guid.Empty ||
            selectedBranch != offer.BranchId || offer.OfferId == Guid.Empty || offer.StartsUtc.Offset != TimeSpan.Zero ||
            offer.StartsUtc <= now || guests is < 1 or > 100 || creditRial is <= 0 or > 1_000_000_000 ||
            offer.IndicativeRial <= 0 || offer.IndicativeRial > creditRial) return null;
        var end = new[]{now+Lifetime, actor.ExpiresUtc.ToUniversalTime(), offer.StartsUtc}.Min();
        var value = new RestaurantReviewedCredit(Guid.NewGuid(), actor.CustomerId, selectedBranch, offer.OfferId,
            offer.StartsUtc, guests, creditRial, offer.IndicativeRial, now, end);
        return protector.Protect(JsonSerializer.Serialize(value));
    }

    public RestaurantReviewedCredit? Read(CustomerSessionPrincipal actor, Guid selectedBranch, string? receipt)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        if (actor.CustomerId == Guid.Empty || actor.ExpiresUtc <= now || selectedBranch == Guid.Empty ||
            string.IsNullOrEmpty(receipt) || receipt.Length > 1024) return null;
        try
        {
            var value = JsonSerializer.Deserialize<RestaurantReviewedCredit>(protector.Unprotect(receipt));
            return value is not null && value.CustomerId == actor.CustomerId && value.BranchId == selectedBranch &&
                value.RequestKey != Guid.Empty && value.OfferId != Guid.Empty && value.IssuedUtc <= now &&
                value.ExpiresUtc > now && value.ExpiresUtc <= value.StartsUtc && value.ExpiresUtc - value.IssuedUtc <= Lifetime
                ? value : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }
}
