using System.Security.Cryptography;
using Kafe2.Application.Fulfillment;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;

namespace Kafe2.Web.Api;

/// <summary>Wraps two independent visit keys with the host's protected key ring. Does not read or write host configuration.</summary>
public static class PreviewVisitKeyEnvelope
{
    private static IDataProtector Scope(IDataProtectionProvider provider) =>
        provider.CreateProtector("Kafe2", "Visit", "KeyEnvelope", "v1");

    public static string Create(IDataProtectionProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var bundle=RandomNumberGenerator.GetBytes(64);
        try { return Convert.ToBase64String(Scope(provider).Protect(bundle)); }
        finally { CryptographicOperations.ZeroMemory(bundle); }
    }

    public static (VisitCredentialHasher Hasher,PreviewVisitCodeDeriver Deriver) Open(
        IDataProtectionProvider provider,string? envelope)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if(string.IsNullOrWhiteSpace(envelope)||envelope.Length>4096)
            throw new InvalidOperationException("Protected visit keys are missing or unavailable.");
        byte[]? keys=null;
        byte[]? codeKey=null;
        byte[]? hashKey=null;
        try
        {
            keys=Scope(provider).Unprotect(Convert.FromBase64String(envelope));
            if(keys.Length!=64)throw new CryptographicException();
            hashKey=keys[..32];
            codeKey=keys[32..];
            return (new VisitCredentialHasher(hashKey.ToArray()),new PreviewVisitCodeDeriver(codeKey));
        }
        catch(Exception ex) when(ex is CryptographicException or FormatException)
        { throw new InvalidOperationException("Protected visit keys are missing or unavailable."); }
        finally
        {
            if(keys is not null)CryptographicOperations.ZeroMemory(keys);
            if(codeKey is not null)CryptographicOperations.ZeroMemory(codeKey);
            if(hashKey is not null)CryptographicOperations.ZeroMemory(hashKey);
        }
    }
}
