using System.Net;
using System.Text;
using System.Text.Json;
using Kafe2.Application.Finance;
using Kafe2.Infrastructure.Persistence;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class ZarinpalV4ConnectorTests
{
    [Fact]
    public async Task DisabledByDefaultAndVerifiedAmountMatchesPersistedRequestUsingFakeHttp()
    {
        const string authority = "A00000000000000000000000000000000001";
        var profile = new ZarinpalConnectorProfile(Guid.NewGuid(), GatewayMoneyUnit.Rial, new Uri("https://callback.example.test/return"));
        var body = new FakeHttp();
        using var disabled = new ZarinpalV4Connector(profile, body);
        Assert.Equal(GatewayInvocation.Disabled, (await disabled.BeginAsync(40_000)).Outcome);
        Assert.Equal(0, body.Requests);
        using var connector = new ZarinpalV4Connector(profile with { ApprovedForLive = true }, body);
        body.Reply = "{\"data\":{\"code\":100,\"authority\":\"" + authority + "\"}}";
        var start = await connector.BeginAsync(40_000);
        Assert.Equal(GatewayInvocation.Accepted, start.Outcome);
        Assert.Equal("www.zarinpal.com", start.Redirect!.Host);
        Assert.Equal("https://api.zarinpal.com/pg/v4/payment/request.json", body.Address);
        Assert.Equal(40_000, body.PostedAmount);
        body.Reply = "{\"data\":{\"code\":101,\"ref_id\":987654}}";
        var receipt = await connector.VerifyAsync(authority, 40_000);
        Assert.Equal(BankReplyKind.Received, receipt!.Kind);
        Assert.Equal("987654", receipt.ProviderReference);
        Assert.Equal(40_000, receipt.Amount!.Value.Value);
        Assert.Equal("https://api.zarinpal.com/pg/v4/payment/verify.json", body.Address);
        Assert.Equal(authority, body.PostedAuthority);
        body.Reply = "{\"data\":{\"code\":100,\"ref_id\":987654,\"amount\":4000}}";
        Assert.Equal(BankReplyKind.Unknown, (await connector.VerifyAsync(authority, 40_000))!.Kind);
        Assert.Null(await connector.VerifyAsync("https://other.invalid", 40_000));
        Assert.Equal(3, body.Requests);
    }
    private sealed class FakeHttp : HttpMessageHandler
    {
        public string Reply { get; set; } = "{}";
        public string? Address { get; private set; }
        public string? PostedAuthority { get; private set; }
        public long PostedAmount { get; private set; }
        public int Requests { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Requests++;
            Address = req.RequestUri!.AbsoluteUri;
            using var json = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
            PostedAmount = json.RootElement.GetProperty("amount").GetInt64();
            PostedAuthority = json.RootElement.TryGetProperty("authority", out var a) ? a.GetString() : null;
            return new(HttpStatusCode.OK) { Content = new StringContent(Reply, Encoding.UTF8, "application/json") };
        }
    }
}
