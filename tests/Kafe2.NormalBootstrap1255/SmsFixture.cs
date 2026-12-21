using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kafe2.Web;

sealed class SmsFixture : OfflineSmsHandler
{
    public override string SyntheticApiKey => "fake-key-only";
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
        if(fields.Count!=4||fields["template"]!="login-otp"||fields["receptor"]!="09000000001"||
            fields["type"]!="sms"||fields["token"].Length!=6||!fields["token"].All(char.IsAsciiDigit))
            throw new InvalidOperationException("Unexpected synthetic form");
        received=fields["token"];
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent("""{"return":{"status":200},"entries":[{"messageid":42}]}""")};
    }

    internal async Task Verify(HttpClient client)
    {
        const string area="/ui13/customer";
        const string mobile="+989000000001";
        if(!(await client.GetStringAsync("/login")).Contains("ui13-customer.js")||calls!=0)
            throw new InvalidOperationException("Expected active offline customer form");
        using var challenge=await client.PostAsJsonAsync(area+"/challenge",new {mobile});
        if(challenge.StatusCode!=HttpStatusCode.OK||calls!=1||received==null)
            throw new InvalidOperationException("Offline challenge was not captured exactly once");
        var body=await challenge.Content.ReadFromJsonAsync<JsonElement>();
        if(body.EnumerateObject().Count()!=1)throw new InvalidOperationException("Unexpected challenge payload");
        var id=body.GetProperty("challengeId").GetGuid();
        using var login=await client.PostAsJsonAsync(area+"/signin",new {mobile,challengeId=id,code=received});
        received=null;
        if(login.StatusCode!=HttpStatusCode.NoContent || (await client.GetAsync(area+"/sessions")).StatusCode!=HttpStatusCode.OK)
            throw new InvalidOperationException("Offline sign-in");
        using var logout=await client.PostAsJsonAsync(area+"/signout",new {});
        if(logout.StatusCode!=HttpStatusCode.NoContent || (await client.GetAsync(area+"/sessions")).StatusCode!=HttpStatusCode.Unauthorized||calls!=1)
            throw new InvalidOperationException("Offline sign-out");
        Console.WriteLine("Offline TestServer /login -> challenge 200, terminal fake handler 1, signin 204, sessions 200, logout 204, sessions 401; no external transport");
    }
}
