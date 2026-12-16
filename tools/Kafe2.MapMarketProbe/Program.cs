using System.Net;
using Kafe2.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

var cfg=new Dictionary<string,string>
{
    ["KAFE2_GOOGLE_MAPS_LIVE"]="verified",
    ["KAFE2_GOOGLE_MAPS_MARKET_HOST"]="international.test.example",
    ["KAFE2_GOOGLE_MAPS_EDGE_IP"]="192.0.2.10",
    ["KAFE2_GOOGLE_MAPS_EDGE_TOKEN"]=new string('A',48),
    ["KAFE2_GOOGLE_MAPS_ALLOWED_COUNTRIES"]="CA,DE",
    ["KAFE2_GOOGLE_MAPS_PUBLIC_KEY"]=new string('D',39),
    ["KAFE2_GOOGLE_MAPS_ID"]="demo-test-map"
};
GoogleMapMarketGate? From(bool sandbox=false)=>GoogleMapMarketGate.FromEnvironment(sandbox,k=>cfg.GetValueOrDefault(k));
var gate=From()??throw new InvalidOperationException("Valid synthetic settings were not accepted.");
Check(From(true) is null,"all LocalDB demos are local-map-only even with complete configuration");
Check(gate.CanUse(Context()),"eligible international hostname and verified edge country admit Google");
Check(!gate.CanUse(Context(country:"IR"))&&!gate.CanUse(Context(country:"US"))&&!gate.CanUse(Context(country:"XX")),
    "Iran, unknown regions and countries outside the explicit approval list stay local");
Check(!gate.CanUse(Context(host:"bushehr.test.example"))&&!gate.CanUse(Context(host:"international.test.example:8443"))&&
    !gate.CanUse(Context(scheme:"http")),"domestic hostname and untrusted host/scheme stay local");
Check(!gate.CanUse(Context(peer:"192.0.2.11"))&&!gate.CanUse(Context(token:new string('B',48)))&&
    !gate.CanUse(Context(token:"")),"spoofed headers and unexpected peer do not enable Google");
Check(gate.CanUse(Context(peer:"::ffff:192.0.2.10")),"trusted IPv4-mapped edge uses identical policy");
var duplicate=Context();duplicate.Request.Headers["X-Kafe-Verified-Country"]=new StringValues(["CA","DE"]);
Check(!gate.CanUse(duplicate),"duplicated country assertions are denied");
foreach(var restricted in new[]{"IR","CU","KP","SY","VN","CN","UA","RU","XX"}){
   cfg["KAFE2_GOOGLE_MAPS_ALLOWED_COUNTRIES"]="CA,"+restricted;
   Check(From() is null,"restricted or ambiguous country cannot be added: "+restricted);
}
cfg["KAFE2_GOOGLE_MAPS_ALLOWED_COUNTRIES"]="CA,DE";
cfg.Remove("KAFE2_GOOGLE_MAPS_EDGE_TOKEN");
Check(From() is null,"partially configured Google is disabled rather than guessed");

DefaultHttpContext Context(string country="CA",string host="international.test.example",string scheme="https",
    string peer="192.0.2.10",string? token=null)
{
    var h=new DefaultHttpContext();h.Request.Scheme=scheme;h.Request.Host=new HostString(host);
    h.Connection.RemoteIpAddress=IPAddress.Parse(peer);
    h.Request.Headers["X-Kafe-Verified-Country"]=country;
    h.Request.Headers["X-Kafe-Map-Edge"]=token??cfg["KAFE2_GOOGLE_MAPS_EDGE_TOKEN"];
    return h;
}
static void Check(bool success,string label)
{
    if(!success)throw new InvalidOperationException(label);
    Console.WriteLine("PASS: "+label);
}