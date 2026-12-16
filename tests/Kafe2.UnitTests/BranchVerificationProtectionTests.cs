using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class BranchVerificationProtectionTests
{
    [Fact]
    public void CiphertextIsBoundToBranchAndFieldPurpose()
    {
        var provider = new EphemeralDataProtectionProvider();
        var branch = Guid.NewGuid();
        const string fakeId = "0000000000";
        const string fakeIban = "IR000000000000000000000000";
        var (encryptedId, encryptedIban) = BranchVerificationWriter.ProtectIdentifiers(provider, branch, fakeId, fakeIban);
        Assert.NotEqual(fakeId, encryptedId);
        Assert.NotEqual(fakeIban, encryptedIban);
        var branchPurpose = provider.CreateProtector("KAFE2", "BranchVerification", "v1", branch.ToString("N"));
        Assert.Equal(fakeId, branchPurpose.CreateProtector("NationalId").Unprotect(encryptedId));
        Assert.Equal(fakeIban, branchPurpose.CreateProtector("Iban").Unprotect(encryptedIban));
        Assert.Throws<CryptographicException>(() => branchPurpose.CreateProtector("Iban").Unprotect(encryptedId));
        Assert.Throws<CryptographicException>(() => provider.CreateProtector(
            "KAFE2", "BranchVerification", "v1", Guid.NewGuid().ToString("N"), "NationalId").Unprotect(encryptedId));
    }
}
