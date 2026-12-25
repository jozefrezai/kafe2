using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Kafe2.Application.Auth;

namespace Kafe2.Infrastructure.Persistence;

/// <summary>
/// Candidate for Free-SMS's documented app-generated pattern OTP transport. The provider's
/// public documents disagree on request and receipt contracts, so there is deliberately
/// no live network factory. Only an explicitly composed offline contract fixture can send.
/// </summary>
public sealed class FreeSmsCodeSender : ICustomerCodeSender, IDisposable
{
    private static readonly Uri Endpoint = new("https://api.free-sms.ir/v1/otp", UriKind.Absolute);
    private const int MaximumResponseBytes = 16_384;
    private readonly HttpClient http;
    private readonly string? apiKey, pattern, codeVariable;
    private readonly bool enabled;

    public FreeSmsCodeSender(FreeSmsOfflineTransport terminal, string? apiKey = null,
        string? pattern = null, string? codeVariable = null, bool enabled = false)
    {
        ArgumentNullException.ThrowIfNull(terminal);
        // No real handler, configured URI, fallback provider, or automatic redirects/retries.
        http = new HttpClient(terminal, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        this.apiKey = apiKey;
        this.pattern = pattern;
        this.codeVariable = codeVariable;
        this.enabled = enabled && string.Equals(apiKey, terminal.SyntheticApiKey, StringComparison.Ordinal);
    }

    public static bool IsValidConfiguration(string? key, string? approvedPattern, string? approvedVariable)
    {
        // Conservative ASCII subsets until the provider confirms its exact token shapes.
        return key is { Length: >= 10 and <= 160 } &&
            key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~' or '+' or '/' or '=') &&
            approvedPattern is { Length: >= 1 and <= 64 } &&
            approvedPattern.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') &&
            approvedVariable is { Length: >= 1 and <= 32 } && char.IsAsciiLetter(approvedVariable[0]) &&
            approvedVariable.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    }

    public async Task SendAsync(Guid deliveryId, string destination, string code, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) throw Cancelled(cancellationToken);
        if (!enabled || !IsValidConfiguration(apiKey, pattern, codeVariable) || deliveryId == Guid.Empty ||
            destination is not { Length: 13 } || !destination.StartsWith("+989", StringComparison.Ordinal) ||
            !destination[3..].All(char.IsAsciiDigit) || code is not { Length: 6 } || !code.All(char.IsAsciiDigit))
            throw NotConfirmed();

        // The API expects the domestic mobile number. OTP is a string, preserving leading zeros.
        var body = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["to"] = "0" + destination[3..],
            ["pattern_code"] = pattern!,
            ["params"] = new Dictionary<string, string>(StringComparer.Ordinal) { [codeVariable!] = code }
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new ByteArrayContent(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Accept.ParseAdd("application/json");
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            // 2xx or a generic "sent" is NOT approved delivery evidence. The response below
            // is intentionally a test-only marker, never a claimed Free-SMS wire response.
            if (response.StatusCode != HttpStatusCode.OK ||
                response.Content.Headers.ContentType?.MediaType != "application/json" ||
                response.Content.Headers.ContentLength is > MaximumResponseBytes) throw NotConfirmed();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream(2048);
            var chunk = new byte[2048];
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(), timeout.Token)) > 0)
            {
                if (buffer.Length + read > MaximumResponseBytes) throw NotConfirmed();
                buffer.Write(chunk, 0, read);
            }
            using var json = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length),
                new JsonDocumentOptions { MaxDepth = 4 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw NotConfirmed();
            var fields = root.EnumerateObject().ToArray();
            if (fields.Length != 1 || fields[0].Name != "kafe2_offline_fixture_receipt" ||
                fields[0].Value.ValueKind != JsonValueKind.String ||
                fields[0].Value.GetString() != "terminal-accepted-v1") throw NotConfirmed();
            timeout.Token.ThrowIfCancellationRequested();
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw Cancelled(cancellationToken);
        }
        catch (Exception)
        {
            // Never disclose exception text/inner exceptions, request contents, key, or phone.
            // Ambiguous ACK is an unconfirmed send; caller's existing OTP logic remains closed.
            throw NotConfirmed();
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(body);
        }
    }

    public void Dispose() => http.Dispose();
    private static HttpRequestException NotConfirmed() => new("Free-SMS provider acceptance could not be verified.");
    private static OperationCanceledException Cancelled(CancellationToken ct) => new("Free-SMS request cancelled.", ct);
}

/// <summary>Test-only terminal contract sink, with no production implementation in the app.</summary>
public abstract class FreeSmsOfflineTransport : HttpMessageHandler
{
    public abstract string SyntheticApiKey { get; }
}
