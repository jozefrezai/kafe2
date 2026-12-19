using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace Kafe2.Infrastructure.RestaurantWeb;

// Loaded exclusively from current server settings; never deserialized from client input.
internal readonly record struct ModelVaultSlot(Guid Id, Guid LocatorId, byte Kind, DateTimeOffset? RetiredUtc);

/// <summary>Operational-format key envelopes, isolated from preview envelopes and HTTP DTOs.</summary>
internal sealed class RestaurantModelCredentialVault(IDataProtectionProvider keys)
{
    internal const byte ProtectedEnvelopeKind=1;

    // Provision the directory and its ACL outside the app. No auto-created or unencrypted fallback.
    internal static IDataProtectionProvider? ConfigureKeyRing(string? path,X509Certificate2 certificate)
    {
        if(string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Directory.Exists(path) ||
           !certificate.HasPrivateKey) return null;
        using var rsa=certificate.GetRSAPublicKey();
        var now=DateTime.UtcNow;
        if(rsa is null || rsa.KeySize<2048 || now<certificate.NotBefore.ToUniversalTime() ||
           now>=certificate.NotAfter.ToUniversalTime()) return null;
        return DataProtectionProvider.Create(new DirectoryInfo(path),builder=>builder
            .SetApplicationName("Kafe2.RestaurantModelCredentials")
            .ProtectKeysWithCertificate(certificate));
    }

    private static bool ValidScope(ModelRouteVerification route,ModelVaultSlot slot) =>
        route.ProviderRevisionId!=Guid.Empty && route.Draft.Provider!=RestaurantModelProvider.LocalOllama &&
        RestaurantModelRoutingCatalog.Plan(route.Draft) is not null &&
        slot is {Kind:ProtectedEnvelopeKind,RetiredUtc:null} &&
        slot.Id!=Guid.Empty && slot.LocatorId!=Guid.Empty && route.Draft.ProtectedSecretSlotId==slot.Id;

    private IDataProtector Scope(ModelRouteVerification route,ModelVaultSlot slot)=>keys.CreateProtector(
        "Kafe2","Model","OperationalCredential","v1",route.Draft.BranchId.ToString("N"),
        route.Draft.Purpose.ToString(),route.Draft.Provider.ToString(),route.ProviderRevisionId.ToString("N"),
        slot.Id.ToString("N"),slot.LocatorId.ToString("N"));

    private static bool ValidToken(ReadOnlySpan<byte> token)
    {
        if(token.Length is <1 or >2048) return false;
        foreach(var b in token)
            if(!(char.IsAsciiLetterOrDigit((char)b) || b is (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~'
                or (byte)'+' or (byte)'/' or (byte)'=')) return false;
        return true;
    }

    // An operator may provision a credential before connectivity is verified. That does not grant use.
    internal string? Seal(ModelRouteVerification route,ModelVaultSlot slot,ReadOnlySpan<byte> token)
    {
        if(!ValidScope(route,slot) || !ValidToken(token))return null;
        var copy=token.ToArray();
        try{return Convert.ToBase64String(Scope(route,slot).Protect(copy));}
        catch(CryptographicException){return null;}
        finally{CryptographicOperations.ZeroMemory(copy);}
    }

    internal string? RebindAfterApproval(ModelRouteVerification old,ModelRouteVerification next,ModelVaultSlot slot,string envelope)
    {
        if(old.Draft!=next.Draft || old.ApprovedPromptSha256!=next.ApprovedPromptSha256 ||
            old.ProviderRevisionId==next.ProviderRevisionId || !ValidScope(old,slot) || !ValidScope(next,slot) ||
            envelope.Length is <1 or >4096) return null;
        byte[]? token=null;
        try{
            token=Scope(old,slot).Unprotect(Convert.FromBase64String(envelope));
            return Seal(next,slot,token);
        }
        catch(Exception e) when(e is FormatException or CryptographicException){return null;}
        finally{if(token is not null)CryptographicOperations.ZeroMemory(token);}
    }

    internal ModelDispatchCredential? Resolve(ModelRouteVerification route,ModelVaultSlot slot,string? envelope)
    {
        if(!route.ConnectionVerified||!ValidScope(route,slot)||envelope is not {Length:>0 and <=4096})return null;
        byte[]? token=null;
        try{
            token=Scope(route,slot).Unprotect(Convert.FromBase64String(envelope));
            if(!ValidToken(token))return null;
            return new(slot.Id,route.Draft.BranchId,route.Draft.Purpose,route.Draft.Provider,
                route.ProviderRevisionId,Encoding.ASCII.GetString(token));
        }
        catch(Exception e) when(e is FormatException or CryptographicException){return null;}
        finally{if(token is not null)CryptographicOperations.ZeroMemory(token);}
    }
}
