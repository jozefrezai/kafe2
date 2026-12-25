using System.Net;
using System.Reflection;
using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;

const string Prefix = "NormalPortal:Customer:";
const string Key = "synthetic-only-key";
var count = 0;
void Check(bool valid, string name)
{
    if (!valid) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name); count++;
}
WebApplicationBuilder Make(string selected = "FreeSms", Action<Dictionary<string,string?>>? change = null)
{
    var config = new Dictionary<string,string?>
    {
        ["NormalPortal:Enabled"] = "true",
        ["ConnectionStrings:NormalPortal"] = "Server=tcp:127.0.0.1,1433;Database=Kafe2_Test_Phase01_000000000000;User ID=fixture;Password=synthetic-fixture-only;Encrypt=True;TrustServerCertificate=False;Persist Security Info=False",
        [Prefix+"Enabled"] = "true",
        [Prefix+"Sms:Enabled"] = "true",
        [Prefix+"Sms:Provider"] = selected,
        [Prefix+"Sms:ApiKey"] = Key,
        [Prefix+"Sms:Template"] = "synthetic-template",
        [Prefix+"Sms:Pattern"] = "login_pattern",
        [Prefix+"Sms:CodeVariable"] = "code",
        [Prefix+"OtpProofKeyBase64"] = Convert.ToBase64String(Enumerable.Repeat((byte)1,32).ToArray()),
        [Prefix+"IdentityKeyBase64"] = Convert.ToBase64String(Enumerable.Repeat((byte)2,32).ToArray()),
    };
    change?.Invoke(config);
    var b = WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Production",Args=[]});
    b.Configuration.Sources.Clear(); b.Configuration.AddInMemoryCollection(config);
    b.Logging.ClearProviders();
    var type = typeof(FreeSmsOfflineHandler).Assembly.GetType("Kafe2.Web.NormalPortalBootstrap",true)!;
    var register = type.GetMethod("Register",BindingFlags.NonPublic|BindingFlags.Static)!;
    if(register.Invoke(null,[b,null,null]) is not true) throw new InvalidOperationException("normal test registration was unavailable");
    return b;
}
int SenderCount(WebApplicationBuilder b) => b.Services.Count(s => s.ServiceType == typeof(ICustomerCodeSender));
bool CustomerAbsent(WebApplicationBuilder b) => SenderCount(b)==0 &&
    !b.Services.Any(s=>s.ServiceType==typeof(CustomerSessions)||s.ServiceType==typeof(CustomerOtpCodes));
using var free = new FreeSink();
using var kavenegar = new KavenegarSink();
var b=Make();
Check(CustomerAbsent(b),"configuration alone no sender or customer sessions");
free.Register(b.Services);
Check(SenderCount(b)==1 && b.Services.Count(s=>s.ServiceType==typeof(CustomerSessions))==1 &&
      b.Services.Count(s=>s.ServiceType==typeof(CustomerOtpCodes))==1,"explicit free terminal registers one provider");
free.Register(b.Services);kavenegar.Register(b.Services);
Check(SenderCount(b)==1,"repeat and wrong provider cannot duplicate");
b.Configuration[Prefix+"Sms:Provider"]="Kavenegar";kavenegar.Register(b.Services);
Check(SenderCount(b)==1,"mutated selector does not fallback");
using(var p=b.Services.BuildServiceProvider())
{
    var sender=p.GetRequiredService<ICustomerCodeSender>();
    Check(sender is FreeSmsCodeSender,"FreeSms selected type");
    await sender.SendAsync(Guid.NewGuid(),"+989000000001","012345",default);
}
Check(free.Calls==1&&kavenegar.Calls==0,"only selected terminal received send");
var kb=Make("Kavenegar");free.Register(kb.Services);Check(CustomerAbsent(kb),"wrong terminal cannot select Kavenegar");
kavenegar.Register(kb.Services);
using(var p=kb.Services.BuildServiceProvider())
{
    var sender=p.GetRequiredService<ICustomerCodeSender>();
    Check(sender is KavenegarCodeSender&&SenderCount(kb)==1,"existing Kavenegar selected type");
    await sender.SendAsync(Guid.NewGuid(),"+989000000001","012345",default);
}
Check(kavenegar.Calls==1&&free.Calls==1,"Kavenegar preserved terminal contract");
foreach(var field in new[]{"Enabled","Sms:Enabled","Sms:Provider","Sms:ApiKey","Sms:Pattern","Sms:CodeVariable","OtpProofKeyBase64","IdentityKeyBase64"})
{
    var missing=Make(change:x=>x.Remove(Prefix+field));free.Register(missing.Services);Check(CustomerAbsent(missing),"missing "+field+" closed");
}
foreach(var pair in new[]{("Enabled","false"),("Sms:Enabled","false"),("Sms:Provider","unknown"),("Sms:ApiKey","different-fake-key"),("Sms:Pattern","bad pattern"),("Sms:CodeVariable","123"),("OtpProofKeyBase64","invalid"),("IdentityKeyBase64",Convert.ToBase64String(Enumerable.Repeat((byte)1,32).ToArray()))})
{
    var bad=Make(change:x=>x[Prefix+pair.Item1]=pair.Item2);free.Register(bad.Services);Check(CustomerAbsent(bad),"invalid "+pair.Item1+" closed");
}
Console.WriteLine("TOTAL_COMPOSITION_CHECKS="+count+" SQL_CONNECTIONS=0 OUTBOUND_SMS=0");

sealed class FreeSink : FreeSmsOfflineHandler
{
    public override string SyntheticApiKey=>"synthetic-only-key";
    public int Calls {get;private set;}
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        Calls++;
        if(request.RequestUri?.AbsoluteUri!="https://api.free-sms.ir/v1/otp"||request.Method!=HttpMethod.Post)
            throw new HttpRequestException("unexpected fixture request");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(
            """{"kafe2_offline_fixture_receipt":"terminal-accepted-v1"}""",System.Text.Encoding.UTF8,"application/json")});
    }
}
sealed class KavenegarSink : OfflineSmsHandler
{
    public override string SyntheticApiKey=>"synthetic-only-key";
    public int Calls {get;private set;}
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        Calls++;
        if(request.RequestUri?.Host!="api.kavenegar.com"||request.Method!=HttpMethod.Post)throw new HttpRequestException("unexpected fixture request");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""{"return":{"status":200},"entries":[{"messageid":1}]}""")});
    }
}
