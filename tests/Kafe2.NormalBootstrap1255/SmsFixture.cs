using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kafe2.Web;

sealed class SmsFixture : OfflineSmsHandler
{
    public override string SyntheticApiKey => "fake-key-only";
    private const string Area="/ui13/customer";
    private string? expectedReceptor;
    private int calls;
    private string? received;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        // Terminal handler: no inner transport, sockets or forwarding.
        calls++;
        if(request.Method!=HttpMethod.Post || request.RequestUri?.AbsoluteUri!=
            "https://api.kavenegar.com/v1/fake-key-only/verify/lookup.json")
            throw new InvalidOperationException("Unexpected synthetic request format");
        var body=await request.Content!.ReadAsStringAsync(ct);
        var fields=body.Split('&').Select(x=>x.Split('=',2)).ToDictionary(x=>x[0],x=>x[1]);
        if(fields.Count!=4||fields["template"]!="login-otp"||expectedReceptor is null||fields["receptor"]!=expectedReceptor||
            fields["type"]!="sms"||fields["token"].Length!=6||!fields["token"].All(char.IsAsciiDigit))
            throw new InvalidOperationException("Unexpected synthetic form");
        received=fields["token"];
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent("""{"return":{"status":200},"entries":[{"messageid":42}]}""")};
    }

    private async Task SignIn(HttpClient client,string mobile)
    {
        var before=calls;
        expectedReceptor="0"+mobile[3..];
        using var challenge=await client.PostAsJsonAsync(Area+"/challenge",new {mobile});
        expectedReceptor=null;
        if(challenge.StatusCode!=HttpStatusCode.OK||calls!=before+1||received==null)
            throw new InvalidOperationException("Offline challenge was not captured exactly once");
        var body=await challenge.Content.ReadFromJsonAsync<JsonElement>();
        if(body.EnumerateObject().Count()!=1)throw new InvalidOperationException("Unexpected challenge payload");
        var id=body.GetProperty("challengeId").GetGuid();
        using var login=await client.PostAsJsonAsync(Area+"/signin",new {mobile,challengeId=id,code=received});
        received=null;
        if(login.StatusCode!=HttpStatusCode.NoContent)
            throw new InvalidOperationException("Offline sign-in");
    }

    private static async Task VerifySession(HttpClient client,bool active)
    {
        using var response=await client.GetAsync(Area+"/sessions");
        if(response.StatusCode!=(active?HttpStatusCode.OK:HttpStatusCode.Unauthorized))
            throw new InvalidOperationException("Unexpected offline customer session status");
        if(!active)return;
        var body=await response.Content.ReadFromJsonAsync<JsonElement>();
        var sessions=body.GetProperty("sessions");
        if(sessions.GetArrayLength()!=1||!sessions[0].GetProperty("isCurrent").GetBoolean())
            throw new InvalidOperationException("Expected only this customer's own session");
    }

    private static async Task SignOut(HttpClient client)
    {
        using var logout=await client.PostAsJsonAsync(Area+"/signout",new {});
        if(logout.StatusCode!=HttpStatusCode.NoContent)
            throw new InvalidOperationException("Offline sign-out");
        await VerifySession(client,false);
    }

    internal async Task Verify(HttpClient first,HttpClient second)
    {
        if(!(await first.GetStringAsync("/login")).Contains("ui13-customer.js")||calls!=0)
            throw new InvalidOperationException("Expected active offline customer form");
        await SignIn(first,"+989000000001");
        await VerifySession(first,true);
        await VerifySession(second,false);
        await SignIn(second,"+989000000002");
        await VerifySession(first,true);
        await VerifySession(second,true);
        await SignOut(first);
        await VerifySession(second,true);
        await SignOut(second);
        if(calls!=2)throw new InvalidOperationException("Unexpected offline delivery count");
        Console.WriteLine("PASS two offline customers have independent sessions and logout");
    }
}
