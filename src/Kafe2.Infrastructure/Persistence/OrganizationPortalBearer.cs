using System.Security.Cryptography;
using System.Text;

namespace Kafe2.Infrastructure.Persistence;

// Role-typed codec; normal and legacy authentication paths never share a permissive parser.
// A normal role bearer has one exact role, version and 256 bits of random entropy.
internal static class OrganizationPortalBearer
{
    private const int Bytes=32, HexChars=Bytes*2, PrefixChars=5;
    private static ReadOnlySpan<byte> Domain => "KAFE2/organization/portal-bearer/v1\0"u8;
    private static string? Prefix(OrganizationPortalRole role)=>role switch
    {
        OrganizationPortalRole.Manager=>"o1.m.",
        OrganizationPortalRole.Marketer=>"o1.k.",
        OrganizationPortalRole.Owner=>"o1.o.",
        _=>null
    };
    internal static bool HasPortalShape(string? bearer,OrganizationPortalRole requiredRole)
    {
        var prefix=Prefix(requiredRole);
        if(prefix is null||bearer is not {Length:PrefixChars+HexChars}||!bearer.StartsWith(prefix,StringComparison.Ordinal))return false;
        foreach(var c in bearer.AsSpan(PrefixChars))if(!(c is >= '0' and <= '9' or >= 'A' and <= 'F'))return false;
        return true;
    }
    internal static string Issue(OrganizationPortalRole role)
    {
        if(Prefix(role) is null)throw new ArgumentOutOfRangeException(nameof(role));
        Span<byte> random=stackalloc byte[Bytes];
        RandomNumberGenerator.Fill(random);
        try{return FromRandom(role,random);}
        finally{CryptographicOperations.ZeroMemory(random);}
    }
    // Testable canonical representation. Production should expose Issue only.
    internal static string FromRandom(OrganizationPortalRole role,ReadOnlySpan<byte> random)
    {
        var prefix=Prefix(role)??throw new ArgumentOutOfRangeException(nameof(role));
        if(random.Length!=Bytes)throw new ArgumentException("Expected exactly 32 random bytes.",nameof(random));
        return prefix+Convert.ToHexString(random);
    }
    internal static bool TryPortalDigest(string? bearer,OrganizationPortalRole requiredRole,out string? digest)
    {
        digest=null;
        if(!HasPortalShape(bearer,requiredRole))return false;
        // Both the domain and exact canonical role/version prefix are included in the hash.
        // Do not decode only the random suffix: doing so loses role binding.
        Span<byte> data=stackalloc byte[Domain.Length+PrefixChars+HexChars];
        try{
            Domain.CopyTo(data);
            Encoding.ASCII.GetBytes(bearer!,data[Domain.Length..]);
            digest=Convert.ToHexString(SHA256.HashData(data));
            return true;
        }finally{CryptographicOperations.ZeroMemory(data);}
    }
}
