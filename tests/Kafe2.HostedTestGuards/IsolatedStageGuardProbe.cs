using Kafe2.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

internal static class IsolatedStageGuardProbe
{
    internal static void Run()
    {
        const string catalog="db12345",user="db12345_runtime";
        const string valid="Server=db12345.databaseasp.net;Database=db12345;User ID=db12345_runtime;Password=OnlySyntheticValue123;Encrypt=Mandatory;TrustServerCertificate=False";
        var baseline=new Dictionary<string,string?>{["IsolatedStage:Enabled"]="verified-synthetic-stage-v1",["NormalPortal:Enabled"]="true",
            ["IsolatedStage:ExpectedCatalog"]=catalog,["IsolatedStage:RuntimeUser"]=user,["IsolatedStage:DeploymentId"]="1a7d14bb-7e66-49b2-84d0-2957486a2340",["ConnectionStrings:NormalPortal"]=valid};
        var count=0;
        void Check(bool v,string label){if(!v)throw new InvalidOperationException(label);count++;Console.WriteLine("PASS isolated-stage "+label);}
        bool Accepted(string? key=null,string? value=null){var values=new Dictionary<string,string?>(baseline);if(key is not null)values[key]=value;return IsolatedStageProfile.TryRead(new ConfigurationBuilder().AddInMemoryCollection(values).Build())is not null;}
        Check(Accepted(),"explicit synthetic settings validate offline");
        foreach(var key in baseline.Keys)Check(!Accepted(key,null),"missing "+key+" fails closed");
        foreach(var x in new[]{("IsolatedStage:ExpectedCatalog","db88244"),("IsolatedStage:RuntimeUser",catalog),("IsolatedStage:DeploymentId",Guid.Empty.ToString()),("IsolatedStage:Enabled","true"),("NormalPortal:Enabled","false")})
            Check(!Accepted(x.Item1,x.Item2),"wrong "+x.Item1+" rejected");
        foreach(var cs in new[]{valid.Replace(".databaseasp.net",".public.databaseasp.net"),valid.Replace(".databaseasp.net",".databaseasp.net.evil.example"),valid.Replace("Database=db12345","Database=db54321"),valid.Replace("Mandatory","Optional"),valid.Replace("Certificate=False","Certificate=True"),valid+";Failover Partner=other.example",valid+";Integrated Security=true",valid+";AttachDbFilename=synthetic.mdf",valid+";HostNameInCertificate=evil.example",valid+";Persist Security Info=true"})
            Check(!Accepted("ConnectionStrings:NormalPortal",cs),"invalid SQL target/TLS option rejected offline");
        bool Request(string scheme,string host,string method="GET",string[]? origins=null){var h=new DefaultHttpContext();h.Request.Scheme=scheme;h.Request.Host=new HostString(host);h.Request.Method=method;if(origins is not null)h.Request.Headers.Origin=origins;return IsolatedStageProfile.IsExpectedRequest(h);}
        Check(Request("https","kafe2-test.runasp.net"),"exact staging host allowed");
        Check(Request("https","kafe2-test.runasp.net:443","POST",["https://kafe2-test.runasp.net"]),"same-origin stage mutation allowed");
        Check(!Request("http","kafe2-test.runasp.net"),"plaintext rejected");Check(!Request("https","kafe2.runasp.net"),"public host rejected");
        Check(!Request("https","kafe2-test.runasp.net.example.com"),"host suffix spoof rejected");Check(!Request("https","kafe2-test.runasp.net:444"),"alternate port rejected");
        Check(!Request("https","kafe2-test.runasp.net","POST"),"missing origin rejected");Check(!Request("https","kafe2-test.runasp.net","POST",["https://kafe2.runasp.net"]),"foreign origin rejected");
        Check(!Request("https","kafe2-test.runasp.net","POST",["https://kafe2-test.runasp.net","https://kafe2-test.runasp.net"]),"dup origin rejected");
        Console.WriteLine($"PASS isolated staging {count}/{count} checks; no SQL connection.");
    }
}
