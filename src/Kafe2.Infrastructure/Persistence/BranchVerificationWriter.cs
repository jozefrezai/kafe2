using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace Kafe2.Infrastructure.Persistence;

/// <summary>Persists private verification data without placing the original identifiers in EF entities.</summary>
public sealed class BranchVerificationWriter(KafeDbContext db, IDataProtectionProvider protectorProvider)
{
    public async Task StoreAsync(Guid authenticatedOwnerId, Guid branchId, string legalName, string postalCode,
        string nationalId, string iban, string venueImageKey, CancellationToken ct = default)
    {
        if (authenticatedOwnerId == Guid.Empty || branchId == Guid.Empty || string.IsNullOrWhiteSpace(legalName) ||
            legalName.Length > 200 || postalCode is null || !Regex.IsMatch(postalCode, @"\A[0-9]{10}\z") ||
            string.IsNullOrWhiteSpace(venueImageKey) || venueImageKey.Length > 256)
            throw new ArgumentException("Invalid branch verification input.");
        if (!await new BranchAccessReader(db).CanOwnerReadAsync(authenticatedOwnerId, branchId, ct))
            throw new UnauthorizedAccessException("Branch ownership is required.");
        var (protectedId, protectedIban) = ProtectIdentifiers(protectorProvider, branchId, nationalId, iban);
        var existing = await db.Set<BranchVerification>().FindAsync([branchId], ct);
        if (existing is null) db.Add(existing = new BranchVerification { BranchId = branchId });
        existing.OwnerLegalName = legalName.Trim();
        existing.PostalCode = postalCode;
        existing.NationalIdCiphertext = protectedId;
        existing.IbanCiphertext = protectedIban;
        existing.VenueImageKey = venueImageKey;
        await db.SaveChangesAsync(ct);
    }

    public static (string NationalId, string Iban) ProtectIdentifiers(
        IDataProtectionProvider provider, Guid branchId, string nationalId, string iban)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (branchId == Guid.Empty || nationalId is null || !Regex.IsMatch(nationalId, @"\A[0-9]{10}\z") ||
            iban is null || !Regex.IsMatch(iban, @"\AIR[0-9]{24}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new ArgumentException("Identifiers must be normalized before protection.");
        var branch = provider.CreateProtector("KAFE2", "BranchVerification", "v1", branchId.ToString("N"));
        return (branch.CreateProtector("NationalId").Protect(nationalId),
            branch.CreateProtector("Iban").Protect(iban.ToUpperInvariant()));
    }
}
