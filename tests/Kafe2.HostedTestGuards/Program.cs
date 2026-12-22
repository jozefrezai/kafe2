using Kafe2.Web;
using Microsoft.AspNetCore.Http;

const string opt="isolated-hosted-test", user="kafe2_app_test", ddl="kafe2_ddl_test";
const string cx="Server=db88244.databaseasp.net;Database=db88244;User ID=kafe2_app_test;Password=Synthetic_Value_Only_07;Encrypt=Mandatory;TrustServerCertificate=False";
void Check(bool ok,string label) { if(!ok) throw new Exception(label);Console.WriteLine("PASS: "+label); }
bool Bootstrap(string value,string? enabled=opt,string role=user,string migration=ddl)
    => HostedTestProfileGuard.CanBootstrap(enabled,value,role,migration);
Check(Bootstrap(cx) && Bootstrap(cx.Replace("Mandatory","Strict")),"encrypted exact bootstrap prerequisites");
Check(!Bootstrap(cx,null)&&!Bootstrap(cx,"true")&&!Bootstrap(cx,role:ddl)&&!Bootstrap(cx,migration:user),
    "explicit opt-in is required and migration/runtime users differ");
foreach(var altered in new[]{
    cx.Replace("db88244.databaseasp.net","db88244.databaseasp.net.example.test"),
    cx.Replace("Database=db88244","Database=another"),
    cx.Replace("Encrypt=Mandatory;",""),
    cx.Replace("Mandatory","Optional"),
    cx.Replace("False","True"),
    cx+";Failover Partner=example.test",
    cx+";AttachDbFilename=C:\\synthetic.mdf",
    cx+";HostNameInCertificate=example.test",
    cx+";Server Certificate=C:\\synthetic.cer",
    cx+";Integrated Security=true",
    cx+";Persist Security Info=true",
    "syntax error"})
    Check(!Bootstrap(altered),"rejects incorrect SQL configuration without connecting");

bool Request(string scheme,string host,string method="GET",string[]? origins=null,string? proxy=null)
{
    var h=new DefaultHttpContext();
    h.Request.Scheme=scheme;h.Request.Host=new HostString(host);h.Request.Method=method;
    if(origins is not null) h.Request.Headers.Origin=origins;
    if(proxy is not null) h.Request.Headers["X-Forwarded-Proto"]=proxy;
    return HostedTestProfileGuard.IsExpectedRequest(h);
}
Check(Request("https","kafe2.runasp.net")&&Request("https","kafe2.runasp.net:443")&&
      Request("https","kafe2.runasp.net","POST",["https://kafe2.runasp.net"]),
      "exact HTTPS host and same-origin mutation pass");
Check(!Request("http","kafe2.runasp.net",proxy:"https")&&!Request("https","kafe2.runasp.net.evil.example")&&
      !Request("https","kafe2.runasp.net:444")&&!Request("https","kafe2.runasp.net."),"rejects forwarded spoof or alternate authority");
Check(!Request("https","kafe2.runasp.net","POST")&&
      !Request("https","kafe2.runasp.net","POST",["https://other.example"])&&
      !Request("https","kafe2.runasp.net","POST",["https://kafe2.runasp.net","https://kafe2.runasp.net"]),
      "rejects missing, third-party and duplicate origin");
var deployment=Guid.NewGuid();
var evidence=new HostedTestSchemaEvidence(deployment,"db88244",1,3,true,true,true,true,false);
Check(HostedTestProfileGuard.HasExpectedSchema(evidence,deployment)&&
      !HostedTestProfileGuard.HasExpectedSchema(evidence,Guid.NewGuid())&&
      !HostedTestProfileGuard.HasExpectedSchema(evidence with {MarkerRows=0},deployment)&&
      !HostedTestProfileGuard.HasExpectedSchema(evidence with {V2HistoryVerified=false},deployment)&&
      !HostedTestProfileGuard.HasExpectedSchema(evidence with {SchemaVersion=4},deployment)&&
      !HostedTestProfileGuard.HasExpectedSchema(evidence with {SyntheticOnly=false},deployment)&&
      !HostedTestProfileGuard.HasExpectedSchema(evidence with {OutboundIntegrationsEnabled=true},deployment),
      "only matching versioned synthetic schema evidence with integrations disabled passes");

Check(!HostedTestProfileGuard.HasExpectedSchema(
    evidence with { MarkerRows = 2 }, deployment),
    "duplicate schema markers fail closed");

LocalMarketerGateProbe.Run();

LocalMarketerGoogleProbe.Run();

MarketerInsightsProbe.Run();

IsolatedStageGuardProbe.Run();
