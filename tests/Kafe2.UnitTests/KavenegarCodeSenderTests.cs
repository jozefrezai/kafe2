using System.Net;
using Kafe2.Infrastructure.Persistence;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class KavenegarCodeSenderTests
{
    [Fact]
    public async Task TemplatesPostPrivateFieldsInBodyAndAcceptOnlyMessageReceipt()
    {
        var stub = new Stub("""{"return":{"status":200},"entries":[{"messageid":42}]}""");
        using var http = new HttpClient(stub);
        await new KavenegarCodeSender(http, "fake-key-only", "login-otp", true)
            .SendAsync(Guid.NewGuid(), "+989000000001", "012345", default);
        Assert.Equal(1, stub.Calls);
    }

    [Theory]
    [InlineData(true, """{"return":{"status":429},"entries":[]}""", 1)]
    [InlineData(true, """{"return":{"status":200},"entries":[{"messageid":0}]}""", 1)]
    [InlineData(false, "{}", 0)]
    public async Task FailureIsSanitizedAndNotRetried(bool enabled, string body, int calls)
    {
        var stub = new Stub(body);
        using var http = new HttpClient(stub);
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => new KavenegarCodeSender(http, "fake-key-only", "login-otp", enabled)
            .SendAsync(Guid.NewGuid(), "+989000000001", "012345", default));
        Assert.DoesNotContain("012345", e.Message);
        Assert.DoesNotContain("fake-key-only", e.Message);
        Assert.Equal(calls, stub.Calls);
    }

    private sealed class Stub(string body) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("https://api.kavenegar.com/v1/fake-key-only/verify/lookup.json", req.RequestUri!.AbsoluteUri);
            var form = await req.Content!.ReadAsStringAsync(cancellationToken);
            Assert.Contains("receptor=09000000001", form);
            Assert.Contains("token=012345", form);
            Assert.Contains("template=login-otp", form);
            return new(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }
}