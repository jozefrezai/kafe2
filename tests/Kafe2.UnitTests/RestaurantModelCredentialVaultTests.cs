using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class RestaurantModelCredentialVaultTests
{
    private static (ModelRouteVerification Route,ModelVaultSlot Slot) Fixture()
    {
        var slot=new ModelVaultSlot(Guid.NewGuid(),Guid.NewGuid(),RestaurantModelCredentialVault.ProtectedEnvelopeKind,null);
        var draft=new RestaurantModelRouteDraft(Guid.NewGuid(),RestaurantModelPurpose.Support,RestaurantModelProvider.OpenAi,
            "fixture-model",Guid.NewGuid(),slot.Id,null,0,100,10,20,5);
        return (new(Guid.NewGuid(),draft,true,new string('0',64)),slot);
    }

    [Fact]
    public void CredentialFailsClosedForWrongScopeAndUnavailableKeys()
    {
        var (route,slot)=Fixture();
        var vault=new RestaurantModelCredentialVault(new EphemeralDataProtectionProvider());
        var envelope=vault.Seal(route with {ConnectionVerified=false},slot,"synthetic-credential-only"u8)!;
        Assert.NotEmpty(envelope);
        Assert.NotNull(vault.Resolve(route,slot,envelope));
        Assert.Null(vault.Resolve(route with {ConnectionVerified=false},slot,envelope));
        Assert.Null(vault.Resolve(route with {ProviderRevisionId=Guid.NewGuid()},slot,envelope));
        Assert.Null(vault.Resolve(route with {Draft=route.Draft with {BranchId=Guid.NewGuid()}},slot,envelope));
        Assert.Null(vault.Resolve(route with {Draft=route.Draft with {Purpose=RestaurantModelPurpose.Discovery}},slot,envelope));
        Assert.Null(vault.Resolve(route with {Draft=route.Draft with {Provider=RestaurantModelProvider.OpenRouter}},slot,envelope));
        Assert.Null(vault.Resolve(route,slot with {LocatorId=Guid.NewGuid()},envelope));
        Assert.Null(vault.Resolve(route,slot with {Id=Guid.NewGuid()},envelope));
        Assert.Null(vault.Resolve(route,slot with {Kind=2},envelope));
        Assert.Null(vault.Resolve(route,slot with {RetiredUtc=DateTimeOffset.UtcNow},envelope));
        Assert.Null(vault.Resolve(route,slot,envelope[..^4]));
        Assert.Null(vault.Resolve(route,slot,new string('a',4097)));
        Assert.Null(new RestaurantModelCredentialVault(new EphemeralDataProtectionProvider()).Resolve(route,slot,envelope));
        Assert.Null(vault.Seal(route,slot,"line\r\nbreak"u8));
        Assert.Null(vault.Seal(route,slot,new byte[2049]));
    }

    [Fact]
    public void EncryptedDirectoryKeyRingSurvivesFreshProviderAndDoesNotWritePlaintextKeys()
    {
        var (route,slot)=Fixture();
        var dir=Directory.CreateTempSubdirectory("kafe2-credential-probe-");
        try{
            using var rsa=RSA.Create(2048);
            var certificateRequest=new CertificateRequest("CN=Local disposable test",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            using var cert=certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2),DateTimeOffset.UtcNow.AddMinutes(10));
            var first=RestaurantModelCredentialVault.ConfigureKeyRing(dir.FullName,cert)!;
            var envelope=new RestaurantModelCredentialVault(first).Seal(route,slot,"synthetic-protected-persisted"u8);
            Assert.NotNull(envelope);
            var file=Assert.Single(dir.GetFiles("key-*.xml"));
            var saved=File.ReadAllText(file.FullName);
            Assert.Contains("encryptedSecret",saved);
            Assert.DoesNotContain("<masterKey",saved);
            Assert.DoesNotContain("synthetic-protected-persisted",saved);
            var second=RestaurantModelCredentialVault.ConfigureKeyRing(dir.FullName,cert)!;
            Assert.NotNull(new RestaurantModelCredentialVault(second).Resolve(route,slot,envelope));
            using var publicOnly=X509CertificateLoader.LoadCertificate(cert.RawData);
            Assert.Null(RestaurantModelCredentialVault.ConfigureKeyRing(dir.FullName,publicOnly));
            Assert.Null(RestaurantModelCredentialVault.ConfigureKeyRing("missing-relative-path",cert));
        } finally {
            foreach(var file in dir.GetFiles("key-*.xml")) file.Delete();
            dir.Delete();
        }
    }
}
