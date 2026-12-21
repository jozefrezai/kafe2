using System.Security.Cryptography;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.DataProtection;

namespace Kafe2.Web.Api;

/// <summary>Protects synthetic model slot credentials for isolated validation. No storage, endpoint or transport.</summary>
public static class PreviewModelCredentialEnvelope
{
    private static IDataProtector Scope(IDataProtectionProvider keyRing, Guid branch,
        RestaurantModelPurpose purpose, RestaurantModelProvider provider, Guid slot, Guid locator) =>
        keyRing.CreateProtector("Kafe2", "Model", "SyntheticCredentialEnvelope", "v1",
            branch.ToString("N"), ((byte)purpose).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ((byte)provider).ToString(System.Globalization.CultureInfo.InvariantCulture),
            slot.ToString("N"), locator.ToString("N"));

    private static bool ValidScope(Guid branch, RestaurantModelPurpose purpose,
        RestaurantModelProvider provider, Guid slot, Guid locator) =>
        branch != Guid.Empty && slot != Guid.Empty && locator != Guid.Empty &&
        Enum.IsDefined(purpose) && Enum.IsDefined(provider) && provider != RestaurantModelProvider.LocalOllama;

    public static string? SealFixture(IDataProtectionProvider keyRing, Guid branch,
        RestaurantModelPurpose purpose, RestaurantModelProvider provider, Guid slot, Guid locator,
        ReadOnlySpan<byte> fixture)
    {
        if (!ValidScope(branch,purpose,provider,slot,locator) || fixture.Length is <16 or >1024)
            return null;
        var copy=fixture.ToArray();
        try { return Convert.ToBase64String(Scope(keyRing,branch,purpose,provider,slot,locator).Protect(copy)); }
        finally { CryptographicOperations.ZeroMemory(copy); }
    }

    public static bool MatchesFixture(IDataProtectionProvider keyRing, Guid branch,
        RestaurantModelPurpose purpose, RestaurantModelProvider provider, Guid slot, Guid locator,
        string? protectedEnvelope, ReadOnlySpan<byte> expectedFixture)
    {
        if (!ValidScope(branch,purpose,provider,slot,locator) || expectedFixture.Length is <16 or >1024 ||
            string.IsNullOrEmpty(protectedEnvelope) || protectedEnvelope.Length>4096)
            return false;
        byte[]? plain=null;
        try
        {
            plain=Scope(keyRing,branch,purpose,provider,slot,locator).Unprotect(Convert.FromBase64String(protectedEnvelope));
            return CryptographicOperations.FixedTimeEquals(plain,expectedFixture);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return false; }
        finally { if (plain is not null) CryptographicOperations.ZeroMemory(plain); }
    }
}
