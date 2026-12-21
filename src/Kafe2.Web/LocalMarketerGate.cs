using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Kafe2.Web;

/// <summary>Credential gate for a single loopback staff role, never valid for hosted sign-in.</summary>
public sealed class LocalMarketerGate
{
    private readonly byte[]? expected;
    public bool RestrictsSessions { get; }
    public string? DedicatedRole { get; }

    public LocalMarketerGate(string? mode,string? passwordDigest,string? ownerMode=null,string? ownerPasswordDigest=null)
    {
        var marketer=IsRestrictedMode(mode);
        var owner=IsRestrictedMode(ownerMode);
        RestrictsSessions=marketer || owner;
        if(marketer==owner) return;
        var digest=marketer?passwordDigest:ownerPasswordDigest;
        if((marketer?mode:ownerMode)!="1" || digest is not {Length:64} || !digest.All(char.IsAsciiHexDigit)) return;
        DedicatedRole=marketer?"Marketer":"Owner";
        expected=Convert.FromHexString(digest);
    }

    public static bool IsRestrictedMode(string? mode) => mode is not (null or "" or "0");
    public static bool AnyRestriction(Func<string,string?> get) =>
        IsRestrictedMode(get("KAFE2_LOCAL_MARKETER_ONLY")) || IsRestrictedMode(get("KAFE2_LOCAL_OWNER_ONLY"));

    public bool AuthorizeSignIn(HttpContext http,string? role,int? alias,string? username,string? password)
    {
        if(!RestrictsSessions) return true;
        if(expected is null || !IsLoopbackRequest(http) ||
            !string.Equals(role,DedicatedRole,StringComparison.OrdinalIgnoreCase) || alias is not (null or 1) ||
            !string.Equals(username,DedicatedRole=="Owner"?"cafe":"b",StringComparison.Ordinal) ||
            password is not {Length:>=1 and <=128})
            return false;
        return CryptographicOperations.FixedTimeEquals(expected,SHA256.HashData(Encoding.UTF8.GetBytes(password)));
    }

    public bool AcceptsAuthenticatedRole(string? role)
        => !RestrictsSessions || (expected is not null && string.Equals(role,DedicatedRole,StringComparison.Ordinal));

    public static bool IsLoopbackRequest(HttpContext http) =>
        string.Equals(http.Request.Scheme,"http",StringComparison.Ordinal) &&
        Equals(http.Connection.RemoteIpAddress,IPAddress.Loopback) &&
        string.Equals(http.Request.Host.Host,"127.0.0.1",StringComparison.Ordinal) &&
        http.Request.Host.Port is >=5189 and <=5202;
}
