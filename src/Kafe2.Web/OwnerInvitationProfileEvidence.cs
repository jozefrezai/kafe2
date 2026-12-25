using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Kafe2.Web;

// The invitation cookie alone identifies the CURRENT account. A displayed form also
// needs evidence of the session and branch it actually read, to prevent stale tabs
// from writing to a different account after a shared browser cookie changes.
internal static class OwnerInvitationProfileEvidence
{
    private static byte[]? Payload(string? token,Guid branch)
    {
        if(branch==Guid.Empty||token is not {Length:64}||!token.All(char.IsAsciiHexDigit))return null;
        var raw=Convert.FromHexString(token);
        try{
            var payload=new byte[48];
            SHA256.HashData(raw,payload.AsSpan(0,32));
            branch.TryWriteBytes(payload.AsSpan(32,16));
            return payload;
        }finally{CryptographicOperations.ZeroMemory(raw);}
    }
    internal static string? Issue(IDataProtector protector,string? token,Guid branch)
    {
        var payload=Payload(token,branch);if(payload is null)return null;
        try{return protector.Protect(Convert.ToHexString(payload));}
        finally{CryptographicOperations.ZeroMemory(payload);}
    }
    internal static bool Matches(IDataProtector protector,string? evidence,string? token,Guid branch)
    {
        if(evidence is not {Length:>=1 and <=512}||!evidence.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_'))
            return false;
        var expected=Payload(token,branch);if(expected is null)return false;
        byte[]? observed=null;
        try{
            var plain=protector.Unprotect(evidence);
            if(plain.Length!=96||!plain.All(char.IsAsciiHexDigit))return false;
            observed=Convert.FromHexString(plain);
            return CryptographicOperations.FixedTimeEquals(expected,observed);
        }catch(CryptographicException){return false;}
        catch(FormatException){return false;}
        catch(ArgumentException){return false;}
        finally{
            CryptographicOperations.ZeroMemory(expected);
            if(observed is not null)CryptographicOperations.ZeroMemory(observed);
        }
    }
}
