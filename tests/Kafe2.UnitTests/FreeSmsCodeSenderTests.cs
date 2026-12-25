using System.Net;
using System.Text.Json;
using Kafe2.Infrastructure.Persistence;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class FreeSmsCodeSenderTests
{
    private const string Key = "synthetic-only-key";
    private const string Pattern = "identity_otp_v1";
    private const string Variable = "code";
    private const string Phone = "+989000000001";
    private const string Code = "012345";
    private const string OfflineReceipt = """{"kafe2_offline_fixture_receipt":"terminal-accepted-v1"}""";

    [Fact]
    public async Task TerminalContractPostsOnlyDocumentedAppGeneratedFieldsWithLeadingZero()
    {
        using var stub = new Stub(OfflineReceipt);
        using var sender = Sender(stub);
        await sender.SendAsync(Guid.NewGuid(), Phone, Code, default);
        Assert.Equal(1, stub.Calls);
    }

    [Fact]
    public async Task ExactApprovedVariableIsNotHardCodedOrDuplicated()
    {
        using var stub = new Stub(OfflineReceipt, variable: "verify_code");
        using var sender = new FreeSmsCodeSender(stub, Key, Pattern, "verify_code", true);
        await sender.SendAsync(Guid.NewGuid(), Phone, Code, default);
        Assert.Equal(1, stub.Calls);
    }

    [Theory]
    [InlineData("+98900000001", Code)]
    [InlineData("+9890000000011", Code)]
    [InlineData("09000000001", Code)]
    [InlineData("+98900000000۱", Code)]
    [InlineData("+989000000 01", Code)]
    [InlineData("+12025550183", Code)]
    [InlineData(Phone, "12345")]
    [InlineData(Phone, "1234567")]
    [InlineData(Phone, "۰12345")]
    [InlineData(Phone, " 12345")]
    public async Task NoncanonicalPhoneAndOtpNeverReachTerminal(string phone, string code)
    {
        using var stub = new Stub(OfflineReceipt);
        using var sender = Sender(stub);
        await Denied(sender.SendAsync(Guid.NewGuid(), phone, code, default));
        Assert.Equal(0, stub.Calls);
    }

    [Theory]
    [InlineData(null, Pattern, Variable, true)]
    [InlineData("synthetic-other-key", Pattern, Variable, true)]
    [InlineData(Key, "", Variable, true)]
    [InlineData(Key, "a b", Variable, true)]
    [InlineData(Key, Pattern, "", true)]
    [InlineData(Key, Pattern, "code\r\nX", true)]
    [InlineData(Key, Pattern, Variable, false)]
    [InlineData("a\r\nbbbbbbbbb", Pattern, Variable, true)]
    public async Task MissingUnsafeOrDisabledConfigurationNeverSends(string? key, string? pattern, string? variable, bool enabled)
    {
        using var stub = new Stub(OfflineReceipt);
        using var sender = new FreeSmsCodeSender(stub, key, pattern, variable, enabled);
        await Denied(sender.SendAsync(Guid.NewGuid(), Phone, Code, default));
        Assert.Equal(0, stub.Calls);
    }
    [Fact]
    public async Task EmptyDeliveryIdNeverSends()
    {
        using var stub = new Stub(OfflineReceipt);
        using var sender = Sender(stub);
        await Denied(sender.SendAsync(Guid.Empty, Phone, Code, default));
        Assert.Equal(0, stub.Calls);
    }

    [Theory]
    [InlineData(201, OfflineReceipt)]
    [InlineData(204, OfflineReceipt)]
    [InlineData(301, OfflineReceipt)]
    [InlineData(302, OfflineReceipt)]
    [InlineData(307, OfflineReceipt)]
    [InlineData(308, OfflineReceipt)]
    [InlineData(401, OfflineReceipt)]
    [InlineData(429, OfflineReceipt)]
    [InlineData(500, OfflineReceipt)]
    [InlineData(503, OfflineReceipt)]
    [InlineData(200, "{}")]
    [InlineData(200, """{"status":"sent","expires_in":120}""")]
    [InlineData(200, """{"status":true,"code":200}""")]
    [InlineData(200, """{"message_id":"42"}""")]
    [InlineData(200, """{"kafe2_offline_fixture_receipt":"terminal-accepted-v1","accepted":false}""")]
    [InlineData(200, """{"kafe2_offline_fixture_receipt":"terminal-accepted-v1","kafe2_offline_fixture_receipt":"terminal-accepted-v1"}""")]
    [InlineData(200, """{"kafe2_offline_fixture_receipt":"terminal-accepted-v1","kafe2_offline_fixture_receipt":"rejected"}""")]
    [InlineData(200, """{"kafe2_offline_fixture_receipt":true}""")]
    [InlineData(200, """{"kafe2_offline_fixture_receipt":"unverified"}""")]
    [InlineData(200, """{"kafe2_offline_fixture_receipt":""")]
    public async Task UnverifiedStatusBodyAndRedirectFailClosedWithoutRetry(int status, string body)
    {
        using var stub = new Stub(body, (HttpStatusCode)status);
        using var sender = Sender(stub);
        await Denied(sender.SendAsync(Guid.NewGuid(), Phone, Code, default));
        Assert.Equal(1, stub.Calls);
    }

    [Fact]
    public async Task OversizedOrWrongContentTypeFailsClosed()
    {
        using var big = new Stub(new string(' ', 16_385));
        using var plain = new Stub(OfflineReceipt, media: "text/plain");
        using var a = Sender(big); using var b = Sender(plain);
        await Denied(a.SendAsync(Guid.NewGuid(), Phone, Code, default));
        await Denied(b.SendAsync(Guid.NewGuid(), Phone, Code, default));
        Assert.Equal(1, big.Calls); Assert.Equal(1, plain.Calls);
    }

    [Theory]
    [InlineData("network")]
    [InlineData("timeout")]
    [InlineData("unexpected")]
    public async Task NetworkOrTransportTimeoutIsSanitizedAndNeverRetried(string failureKind)
    {
        using var stub = new Stub(OfflineReceipt, failure: failureKind switch
            { "timeout" => new TaskCanceledException(Key + Code + Phone),
              "unexpected" => new NotSupportedException(Key + Code + Phone),
              _ => new HttpRequestException(Key + Code + Phone) });
        using var sender = Sender(stub);
        await Denied(sender.SendAsync(Guid.NewGuid(), Phone, Code, default));
        Assert.Equal(1, stub.Calls);
    }
    [Fact]
    public async Task CallerCancellationIsSanitizedBeforeAndDuringTerminal()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var before = new Stub(OfflineReceipt);
        using var first = Sender(before);
        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            first.SendAsync(Guid.NewGuid(), Phone, Code, cts.Token));
        Assert.Equal(cts.Token, cancelled.CancellationToken); Assert.Equal(0, before.Calls);
        using var during = new CancellationTokenSource();
        using var stub = new Stub(OfflineReceipt, cancel: during);
        using var sender = Sender(stub);
        cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.SendAsync(Guid.NewGuid(), Phone, Code, during.Token));
        Assert.Equal(during.Token, cancelled.CancellationToken); Assert.Equal(1, stub.Calls);
        Assert.Null(cancelled.InnerException); Assert.DoesNotContain(Key, cancelled.ToString());
        Assert.DoesNotContain(Code, cancelled.ToString()); Assert.DoesNotContain(Phone, cancelled.ToString());
    }

    [Fact]
    public async Task OversizedStreamingReceiptWithoutContentLengthFailsClosed()
    {
        using var stub = new UnknownLengthStub();
        using var sender = new FreeSmsCodeSender(stub, Key, Pattern, Variable, true);
        await Denied(sender.SendAsync(Guid.NewGuid(), Phone, Code, default));
        Assert.Equal(1, stub.Calls);
    }

    private sealed class UnknownLengthStub : FreeSmsOfflineTransport
    {
        public override string SyntheticApiKey => Key;
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls++;
            // An otherwise valid synthetic marker followed by whitespace, with no Content-Length.
            var stream = new UnknownLengthStream(System.Text.Encoding.UTF8.GetBytes(OfflineReceipt + new string(' ',16_384)));
            var content = new StreamContent(stream);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            Assert.Null(content.Headers.ContentLength);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class UnknownLengthStream(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
    }

    [Fact]
    public async Task RealAdapterDeadlineCancelsTerminalWithoutSecondSend()
    {
        using var stub = new BlockingStub();
        using var sender = new FreeSmsCodeSender(stub, Key, Pattern, Variable, true);
        await Denied(sender.SendAsync(Guid.NewGuid(), Phone, Code, default));
        Assert.Equal(1, stub.Calls); Assert.True(stub.CancellationObserved);
    }

    [Fact]
    public async Task DefaultConstructionStaysClosed()
    {
        using var stub = new Stub(OfflineReceipt);
        using var sender = new FreeSmsCodeSender(stub);
        await Denied(sender.SendAsync(Guid.NewGuid(), Phone, Code, default));
        Assert.Equal(0, stub.Calls);
    }

    private sealed class BlockingStub : FreeSmsOfflineTransport
    {
        public override string SyntheticApiKey => Key;
        public int Calls { get; private set; }
        public bool CancellationObserved { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls++;
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            catch (OperationCanceledException) { CancellationObserved = ct.IsCancellationRequested; throw; }
            throw new InvalidOperationException("Unreachable");
        }
    }

    private static FreeSmsCodeSender Sender(Stub stub) => new(stub, Key, Pattern, Variable, true);
    private static async Task Denied(Task task)
    {
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => task);
        Assert.Equal("Free-SMS provider acceptance could not be verified.", error.Message);
        Assert.Null(error.InnerException); Assert.DoesNotContain(Key, error.ToString());
        Assert.DoesNotContain(Code, error.ToString()); Assert.DoesNotContain(Phone, error.ToString());
    }

    private sealed class Stub(string body, HttpStatusCode status = HttpStatusCode.OK,
        string variable = Variable, string media = "application/json", Exception? failure = null,
        CancellationTokenSource? cancel = null) : FreeSmsOfflineTransport
    {
        public override string SyntheticApiKey => Key;
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("https://api.free-sms.ir/v1/otp", req.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
            Assert.Equal(Key, req.Headers.Authorization.Parameter);
            Assert.Equal("application/json", req.Content!.Headers.ContentType!.MediaType);
            Assert.Equal("utf-8", req.Content.Headers.ContentType.CharSet);
            using var json = JsonDocument.Parse(await req.Content.ReadAsByteArrayAsync(ct));
            var root = json.RootElement;
            Assert.Equal(new[]{ "params", "pattern_code", "to" }, root.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            Assert.Equal("09000000001", root.GetProperty("to").GetString());
            Assert.Equal(Pattern, root.GetProperty("pattern_code").GetString());
            var parameters = root.GetProperty("params");
            Assert.Single(parameters.EnumerateObject());
            Assert.Equal(JsonValueKind.String, parameters.GetProperty(variable).ValueKind);
            Assert.Equal(Code, parameters.GetProperty(variable).GetString());
            if (cancel is not null) { cancel.Cancel(); throw new OperationCanceledException(Key + Code + Phone); }
            if (failure is not null) throw failure;
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, media) };
            if ((int)status is >= 300 and < 400) response.Headers.Location = new Uri("https://invalid.example/never");
            return response;
        }
    }
}
