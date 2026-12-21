using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace Kafe2.Web;

internal readonly record struct InvoiceCorrectionReference(
    Guid PurchaseId, InvoiceDisputeSelection Selection, Guid RequestKey);

// A selection is never evidence of current permission or invoice eligibility.
internal sealed class Ui13InvoiceDisputeSelectionProtector(IDataProtectionProvider provider)
{
    private ITimeLimitedDataProtector Scope(OrganizationSessionPrincipal manager) =>
        provider.CreateProtector("KAFE2", "ManagerInvoiceDispute", "CorrectionSelection", "v1",
            manager.UserId.ToString("N"), manager.ExpiresUtc.UtcTicks.ToString(CultureInfo.InvariantCulture))
            .ToTimeLimitedDataProtector();

    private static bool Valid(Guid purchaseId, InvoiceDisputeSelection selection) =>
        purchaseId != Guid.Empty && selection.CaseId != Guid.Empty &&
        selection.InvoiceId != Guid.Empty && selection.Revision > 0;

    internal string? Issue(OrganizationSessionPrincipal? manager, Guid purchaseId,
        InvoiceDisputeSelection selection, DateTimeOffset requestedExpiry)
    {
        if (manager is null || manager.UserId == Guid.Empty || !Valid(purchaseId, selection)) return null;
        var expiry = requestedExpiry < manager.ExpiresUtc ? requestedExpiry : manager.ExpiresUtc;
        if (expiry <= DateTimeOffset.UtcNow) return null;

        var payload = new InvoiceCorrectionReference(purchaseId, selection, Guid.NewGuid());
        return WebEncoders.Base64UrlEncode(Scope(manager).Protect(JsonSerializer.SerializeToUtf8Bytes(payload), expiry));
    }

    internal InvoiceCorrectionReference? Read(OrganizationSessionPrincipal? manager, string? reference)
    {
        if (manager is null || manager.UserId == Guid.Empty || manager.ExpiresUtc <= DateTimeOffset.UtcNow ||
            string.IsNullOrWhiteSpace(reference) || reference.Length > 2048) return null;
        try
        {
            var bytes = WebEncoders.Base64UrlDecode(reference);
            if (WebEncoders.Base64UrlEncode(bytes) != reference) return null;
            var plain = Scope(manager).Unprotect(bytes, out var expiry);
            if (expiry > manager.ExpiresUtc || expiry <= DateTimeOffset.UtcNow) return null;
            var value = JsonSerializer.Deserialize<InvoiceCorrectionReference>(plain);
            return Valid(value.PurchaseId, value.Selection) && value.RequestKey != Guid.Empty ? value : null;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException or ArgumentException)
        {
            return null;
        }
    }
}
