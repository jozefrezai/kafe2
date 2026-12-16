using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Kafe2.Web;

/// <summary>Fail-closed provider selection. The domestic edition never gets a Google key or permissive CSP.</summary>
public sealed class GoogleMapMarketGate
{
    private static readonly HashSet<string> Excluded = new(StringComparer.Ordinal)
        { "CN","CU","IR","KP","SY","VN","UA","RU","XX","ZZ","EU" };
    private const string CountryHeader="X-Kafe-Verified-Country";
    private const string EdgeHeader="X-Kafe-Map-Edge";
    private readonly string host;
    private readonly IPAddress edge;
    private readonly byte[] edgeKey;
    private readonly HashSet<string> allowed;
    public string PublicKey { get; }
    public string MapId { get; }

    private GoogleMapMarketGate(string host,IPAddress edge,string edgeToken,HashSet<string> allowed,string key,string mapId)
    {
        this.host=host;
        this.edge=Canonical(edge);
        edgeKey=Encoding.ASCII.GetBytes(edgeToken);
        this.allowed=allowed;
        PublicKey=key;
        MapId=mapId;
    }

    public static GoogleMapMarketGate? FromEnvironment(bool sandbox,Func<string,string?> get)
    {
        if(sandbox || get("KAFE2_GOOGLE_MAPS_LIVE")!="verified") return null;
        var host=get("KAFE2_GOOGLE_MAPS_MARKET_HOST");
        var edgeAddress=get("KAFE2_GOOGLE_MAPS_EDGE_IP");
        var onEdgeToken=get("KAFE2_GOOGLE_MAPS_EDGE_TOKEN");
        var markets=get("KAFE2_GOOGLE_MAPS_ALLOWED_COUNTRIES");
        var key=get("KAFE2_GOOGLE_MAPS_PUBLIC_KEY");
        var mapId=get("KAFE2_GOOGLE_MAPS_ID");
        if(host is null || host.Length>253 || !host.Contains('.') || host.EndsWith('.') ||
            Uri.CheckHostName(host)!=UriHostNameType.Dns || !IPAddress.TryParse(edgeAddress,out var ip) ||
            Canonical(ip).Equals(IPAddress.Any) || Canonical(ip).Equals(IPAddress.IPv6Any) ||
            !Pattern(onEdgeToken,@"\A[A-Za-z0-9_-]{43,120}\z") || !Pattern(key,@"\A[A-Za-z0-9_-]{20,100}\z") ||
            !Pattern(mapId,@"\A[A-Za-z0-9_-]{6,80}\z") || markets is not {Length:>0 and <=240})
            return null;
        var countries=markets.Split(',',StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        if(countries.Count==0 || countries.Any(c=>!Pattern(c,@"\A[A-Z]{2}\z") || Excluded.Contains(c)))
            return null;
        return new(host,ip,onEdgeToken!,countries,key!,mapId!);
    }

    public bool CanUse(HttpContext http)
    {
        var request=http.Request;
        if(!request.IsHttps || (request.Host.Port is not null and not 443) ||
            !string.Equals(request.Host.Host,host,StringComparison.OrdinalIgnoreCase) ||
            http.Connection.RemoteIpAddress is not { } address || !Canonical(address).Equals(edge)) return false;
        var header=request.Headers[EdgeHeader];
        var country=request.Headers[CountryHeader];
        if(header.Count!=1 || !Pattern(header[0],@"\A[A-Za-z0-9_-]{43,120}\z") ||
            country.Count!=1 || country[0] is not { } code || !allowed.Contains(code)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(header[0]!),edgeKey);
    }

    private static IPAddress Canonical(IPAddress ip)=>ip.IsIPv4MappedToIPv6?ip.MapToIPv4():ip;
    private static bool Pattern(string? input,string pattern)=>input is not null &&
        Regex.IsMatch(input,pattern,RegexOptions.CultureInvariant);
}
