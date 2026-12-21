using System.Net;
using System.Text.Json;
using Kafe2.Application.Auth;

namespace Kafe2.Infrastructure.Persistence;

/// <summary>One template send, with no logging, retry, or redirects for the configured transport.</summary>
public sealed class KavenegarCodeSender(HttpClient http, string? apiKey = null, string? template = null, bool enabled = false)
    : ICustomerCodeSender
{
    private static readonly HttpClient Direct = new(new SocketsHttpHandler { AllowAutoRedirect = false,
        UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 16384 };

    public static KavenegarCodeSender ForConfiguredProvider(string? key, string? approvedTemplate, bool explicitlyEnabled = false) =>
        new(Direct, key, approvedTemplate, explicitlyEnabled);

    public static bool IsValidConfiguration(string? key, string? approvedTemplate)
    {
        static bool Token(string? value, int min, int max) => value is not null && value.Length >= min &&
            value.Length <= max && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
        return Token(key, 10, 160) && Token(approvedTemplate, 1, 60);
    }

    public async Task SendAsync(Guid deliveryId, string destination, string code, CancellationToken cancellationToken)
    {
        if (!enabled || !IsValidConfiguration(apiKey, template) || deliveryId == Guid.Empty ||
            destination is not { Length: 13 } || !destination.StartsWith("+989", StringComparison.Ordinal) ||
            !destination[3..].All(char.IsAsciiDigit) || code is not { Length: 6 } || !code.All(char.IsAsciiDigit))
            throw NotConfirmed();

        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://api.kavenegar.com/v1/{apiKey}/verify/lookup.json")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["receptor"] = "0" + destination[3..], ["token"] = code, ["template"] = template!, ["type"] = "sms"
            })
        };
        request.Headers.Accept.ParseAdd("application/json");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (reply.StatusCode != HttpStatusCode.OK || reply.Content.Headers.ContentLength is > 16384) throw NotConfirmed();
            await using var stream = await reply.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream(2048);
            var chunk = new byte[2048];
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(), timeout.Token)) > 0)
            {
                if (buffer.Length + read > 16384) throw NotConfirmed();
                buffer.Write(chunk, 0, read);
            }
            using var json = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), new JsonDocumentOptions { MaxDepth = 8 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("return", out var result) ||
                result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("status", out var status) ||
                status.ValueKind != JsonValueKind.Number || !status.TryGetInt32(out var state) || state != 200 ||
                !root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array ||
                entries.GetArrayLength() != 1 || entries[0].ValueKind != JsonValueKind.Object ||
                !entries[0].TryGetProperty("messageid", out var message) || message.ValueKind != JsonValueKind.Number ||
                !message.TryGetInt64(out var messageId) || messageId <= 0)
                throw NotConfirmed();
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException ||
                                  e is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw NotConfirmed();
        }
    }

    private static HttpRequestException NotConfirmed() => new("SMS provider acceptance could not be verified.");
}