using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kafe2.Application.Finance;

namespace Kafe2.Infrastructure.Persistence;

public enum GatewayInvocation { Disabled, Invalid, Accepted, AwaitInquiry }
public sealed record ZarinpalStart(GatewayInvocation Outcome, string? Authority = null, Uri? Redirect = null);
public sealed record ZarinpalConnectorProfile(Guid MerchantId, GatewayMoneyUnit Unit, Uri ServerCallback,
    bool ApprovedForLive = false);

/// <summary>Provider-specific adapter. No startup registration, credentials or network calls in tests.</summary>
public sealed class ZarinpalV4Connector : IDisposable
{
    private const int BodyLimit = 8192;
    private static readonly Uri RequestUri = new("https://api.zarinpal.com/pg/v4/payment/request.json");
    private static readonly Uri VerifyUri = new("https://api.zarinpal.com/pg/v4/payment/verify.json");
    private static readonly Uri PayBase = new("https://www.zarinpal.com/pg/StartPay/");
    private readonly ZarinpalConnectorProfile profile;
    private readonly HttpClient http;

    public ZarinpalV4Connector(ZarinpalConnectorProfile profile)
        : this(profile, new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false })
    { }

    internal ZarinpalV4Connector(ZarinpalConnectorProfile profile, HttpMessageHandler verifiedTransport)
    {
        ArgumentNullException.ThrowIfNull(profile);
        this.profile = profile;
        http = new HttpClient(verifiedTransport, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(9) };
    }

    public async Task<ZarinpalStart> BeginAsync(long amountRial, CancellationToken ct = default)
    {
        if (!profile.ApprovedForLive) return new(GatewayInvocation.Disabled);
        if (!ValidProfile() || !TryAmount(amountRial, out var amount)) return new(GatewayInvocation.Invalid);
        using var json = await TryPostAsync(RequestUri, new { merchant_id = profile.MerchantId.ToString("D"),
            amount = amount.Value, callback_url = profile.ServerCallback.AbsoluteUri, description = "Kafe2 order" }, ct);
        if (json is null || !TryData(json.RootElement, out var data, out var code) || code != 100 ||
            !data.TryGetProperty("authority", out var value) || value.ValueKind != JsonValueKind.String ||
            !ValidAuthority(value.GetString()))
            return new(GatewayInvocation.AwaitInquiry);
        var authority = value.GetString()!;
        return new(GatewayInvocation.Accepted, authority, new Uri(PayBase, authority));
    }

    // Only use the saved server authority and amount from the original request, never query-string values.
    public async Task<VerifiedBankReply?> VerifyAsync(string persistedAuthority, long persistedAmountRial,
        CancellationToken ct = default)
    {
        if (!profile.ApprovedForLive || !ValidProfile() || !ValidAuthority(persistedAuthority) ||
            !TryAmount(persistedAmountRial, out var amount)) return null;
        var merchant = profile.MerchantId.ToString("D");
        using var json = await TryPostAsync(VerifyUri, new { merchant_id = merchant, authority = persistedAuthority,
            amount = amount.Value }, ct);
        if (json is null || !TryData(json.RootElement, out var data, out var code) || code is not (100 or 101) ||
            !data.TryGetProperty("ref_id", out var refJson) || !TryReference(refJson, out var reference))
            return new("zarinpal-v4", persistedAuthority, merchant, BankReplyKind.Unknown, null, null);
        // Verify presents the expected amount to Zarinpal; if a response includes amount it must also agree.
        if (data.TryGetProperty("amount", out var value) &&
            (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var observed) || observed != amount.Value))
            return new("zarinpal-v4", persistedAuthority, merchant, BankReplyKind.Unknown, null, null);
        return new("zarinpal-v4", persistedAuthority, merchant, BankReplyKind.Received, amount, reference);
    }

    private bool ValidProfile() => profile.MerchantId != Guid.Empty && profile.ServerCallback is { IsAbsoluteUri: true } url &&
        url.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) && url.UserInfo.Length == 0 &&
        url.Fragment.Length == 0 && url.Query.Length == 0 && !url.IsLoopback && Enum.IsDefined(profile.Unit);
    private bool TryAmount(long rial, out GatewayAmount amount)
    {
        amount = default;
        if (rial <= 0 || profile.Unit == GatewayMoneyUnit.Toman && rial % 10 != 0) return false;
        amount = GatewayAmount.FromRials(rial, profile.Unit);
        return true;
    }
    private static bool ValidAuthority(string? text) => text is { Length: >= 20 and <= 80 } && text.All(char.IsAsciiLetterOrDigit);
    private static bool TryReference(JsonElement node, out string reference)
    {
        reference = "";
        if (node.ValueKind == JsonValueKind.Number && node.TryGetInt64(out var n) && n > 0) reference = n.ToString(CultureInfo.InvariantCulture);
        else if (node.ValueKind == JsonValueKind.String && node.GetString() is { Length: >0 and <=40 } v &&
            v.All(char.IsAsciiDigit) && v.Any(c => c != '0')) reference = v;
        return reference.Length > 0;
    }
    private static bool TryData(JsonElement root, out JsonElement data, out int code)
    {
        data = default; code = 0;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out data) &&
            data.ValueKind == JsonValueKind.Object && data.TryGetProperty("code", out var number) &&
            number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out code);
    }

    private async Task<JsonDocument?> TryPostAsync(Uri url, object body, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(9));
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > BodyLimit) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var content = new MemoryStream();
            var buffer = new byte[2048];
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
            {
                if (content.Length + read > BodyLimit) return null;
                content.Write(buffer, 0, read);
            }
            return JsonDocument.Parse(content.ToArray(), new JsonDocumentOptions { MaxDepth = 16 });
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public void Dispose() => http.Dispose();
}
