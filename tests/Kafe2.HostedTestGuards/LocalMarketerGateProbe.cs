using System.Net;
using System.Security.Cryptography;
using System.Text;
using Kafe2.Web;
using Microsoft.AspNetCore.Http;

internal static class LocalMarketerGateProbe
{
    internal static void Run()
    {
        const string password="isolated-test-string";
        var digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password)));
        var gate=new LocalMarketerGate("1",digest);
        var context=new DefaultHttpContext();
        context.Request.Scheme="http";context.Request.Host=new HostString("127.0.0.1",5201);
        context.Connection.RemoteIpAddress=IPAddress.Loopback;
        bool Sign(string? role="Marketer",string? name="b",string? input=password,int? alias=null)
            =>gate.AuthorizeSignIn(context,role,alias,name,input);
        Check(Sign() && Sign("marketer",alias:1) && gate.AcceptsAuthenticatedRole("Marketer"),
            "loopback marketer opt-in requires the configured exact credentials");
        Check(!Sign(name:"B")&&!Sign(name:"b ")&&!Sign(input:null)&&!Sign(input:"wrong")&&!Sign(input:new string('x',129)) &&
            !Sign(alias:2)&&!Sign(role:"manager")&&!Sign(role:"Owner")&&!Sign(role:"Customer")&&!Sign(role:"2")&&
            !gate.AcceptsAuthenticatedRole(null)&&!gate.AcceptsAuthenticatedRole("Manager")&&!gate.AcceptsAuthenticatedRole("Owner"),
            "invalid username, password, alias, anonymous state and non-marketer roles are rejected");
        Check(!new LocalMarketerGate("1",null).AuthorizeSignIn(context,"Marketer",1,"b",password) &&
            !new LocalMarketerGate("1","bad").AcceptsAuthenticatedRole("Marketer") &&
            !new LocalMarketerGate("invalid-mode",digest).AuthorizeSignIn(context,"Marketer",1,"b",password),
            "missing or invalid configuration fails closed");
        context.Connection.RemoteIpAddress=IPAddress.Parse("192.0.2.1");
        Check(!Sign(),"forged loopback Host cannot authorize a remote socket");
        context.Connection.RemoteIpAddress=IPAddress.Loopback;context.Request.Host=new HostString("example.test",5201);
        Check(!Sign(),"a loopback socket with a foreign Host is refused");
        context.Request.Host=new HostString("127.0.0.1",5201);
        var owner=new LocalMarketerGate(null,null,"1",digest);
        Check(owner.AuthorizeSignIn(context,"Owner",1,"cafe",password) && owner.AcceptsAuthenticatedRole("Owner") &&
            !owner.AuthorizeSignIn(context,"Owner",2,"cafe",password) &&
            !owner.AuthorizeSignIn(context,"Marketer",1,"b",password) && !owner.AcceptsAuthenticatedRole("Marketer"),
            "owner preview accepts only the configured owner credentials and alias");
        var conflicted=new LocalMarketerGate("1",digest,"1",digest);
        Check(conflicted.RestrictsSessions && conflicted.DedicatedRole is null &&
            !conflicted.AcceptsAuthenticatedRole("Owner") && !conflicted.AcceptsAuthenticatedRole("Marketer") &&
            !conflicted.AuthorizeSignIn(context,"Owner",1,"cafe",password) &&
            !conflicted.AuthorizeSignIn(context,"Marketer",1,"b",password),
            "competing role mode configuration fails closed for both roles");
        Check(new LocalMarketerGate(null,null).AuthorizeSignIn(context,"Manager",1,null,null) &&
            new LocalMarketerGate("0",null).AcceptsAuthenticatedRole("Owner"),
            "default allows the original synthetic role chooser");
    }
    private static void Check(bool ok,string label) { if(!ok)throw new Exception(label);Console.WriteLine("PASS: "+label); }
}
