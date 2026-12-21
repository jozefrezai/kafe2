using System.Globalization;
using System.Text.Json;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class InvoiceDisputeSelectionProtectionTests
{
    private readonly EphemeralDataProtectionProvider provider = new();
    private readonly OrganizationSessionPrincipal manager = new(Guid.NewGuid(), DateTimeOffset.UtcNow.AddMinutes(10));
    private readonly Guid purchase = Guid.NewGuid();
    private readonly InvoiceDisputeSelection selection = new(Guid.NewGuid(), Guid.NewGuid(), 2);

    private ITimeLimitedDataProtector Purpose(string purpose = "CorrectionSelection") =>
        provider.CreateProtector("KAFE2", "ManagerInvoiceDispute", purpose, "v1",
            manager.UserId.ToString("N"), manager.ExpiresUtc.UtcTicks.ToString(CultureInfo.InvariantCulture))
            .ToTimeLimitedDataProtector();

    [Fact]
    public void RoundTripPreservesSelectionAndOneRetryKeyPerIssue()
    {
        var sut = new Ui13InvoiceDisputeSelectionProtector(provider);
        var reference = sut.Issue(manager, purchase, selection, manager.ExpiresUtc);
        var value = sut.Read(manager, reference);
        Assert.True(value.HasValue);
        Assert.Equal(purchase, value.Value.PurchaseId);
        Assert.Equal(selection, value.Value.Selection);
        Assert.NotEqual(Guid.Empty, value.Value.RequestKey);
        Assert.Equal(value, new Ui13InvoiceDisputeSelectionProtector(provider).Read(manager, reference));
        var next = sut.Read(manager, sut.Issue(manager, purchase, selection, manager.ExpiresUtc));
        Assert.True(next.HasValue);
        Assert.NotEqual(value.Value.RequestKey, next.Value.RequestKey);
    }

    [Fact]
    public void IsolatesIdentityPurposeAndSessionExpiry()
    {
        var sut = new Ui13InvoiceDisputeSelectionProtector(provider);
        var reference = sut.Issue(manager, purchase, selection, manager.ExpiresUtc);
        Assert.NotNull(reference);
        Assert.Null(sut.Read(manager with { UserId = Guid.NewGuid() }, reference));
        Assert.Null(sut.Read(manager with { ExpiresUtc = manager.ExpiresUtc.AddMinutes(1) }, reference));
        var payload = JsonSerializer.SerializeToUtf8Bytes(new InvoiceCorrectionReference(purchase, selection, Guid.NewGuid()));
        Assert.Null(sut.Read(manager, WebEncoders.Base64UrlEncode(Purpose("Other").Protect(payload, manager.ExpiresUtc))));
        var bytes = WebEncoders.Base64UrlDecode(reference);
        bytes[^1] ^= 1;
        Assert.Null(sut.Read(manager, WebEncoders.Base64UrlEncode(bytes)));
    }

    [Fact]
    public void EnforcesEarlierDeadlineAndRejectsExpiredOrOverlongProtectedPayloads()
    {
        var sut = new Ui13InvoiceDisputeSelectionProtector(provider);
        var earlier = manager.ExpiresUtc.AddMinutes(-5);
        foreach (var requested in new[] { earlier, manager.ExpiresUtc.AddHours(1) })
        {
            var reference = sut.Issue(manager, purchase, selection, requested);
            Assert.NotNull(reference);
            var plain = Purpose().Unprotect(WebEncoders.Base64UrlDecode(reference), out var expiry);
            Assert.Equal(requested == earlier ? earlier : manager.ExpiresUtc, expiry);
            Assert.Null(sut.Read(manager, WebEncoders.Base64UrlEncode(Purpose().Protect(plain, DateTimeOffset.UtcNow.AddMinutes(-1)))));
            Assert.Null(sut.Read(manager, WebEncoders.Base64UrlEncode(Purpose().Protect(plain, manager.ExpiresUtc.AddHours(1)))));
        }
    }

    [Fact]
    public void MissingOrInvalidInputsReturnNoSelection()
    {
        var sut = new Ui13InvoiceDisputeSelectionProtector(provider);
        var past = DateTimeOffset.UtcNow.AddMinutes(-1);
        Assert.Null(sut.Issue(null, purchase, selection, manager.ExpiresUtc));
        Assert.Null(sut.Issue(manager, purchase, selection, past));
        Assert.Null(sut.Issue(manager with { ExpiresUtc = past }, purchase, selection, manager.ExpiresUtc));
        Assert.Null(sut.Issue(manager, Guid.Empty, selection, manager.ExpiresUtc));
        Assert.Null(sut.Issue(manager, purchase, selection with { Revision = 0 }, manager.ExpiresUtc));
        foreach (var input in new string?[] { null, "", " ", "?", "AA", new string('A', 2049) })
            Assert.Null(sut.Read(manager, input));
        Assert.Null(sut.Read(manager, WebEncoders.Base64UrlEncode(Purpose().Protect("{}"u8.ToArray(), manager.ExpiresUtc))));
    }
}
