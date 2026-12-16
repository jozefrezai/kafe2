using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web.Api;
using Microsoft.AspNetCore.DataProtection;

internal static class VisitKeyPersistenceProbe
{
    internal static (VisitCredentialHasher Hasher,PreviewVisitCodeDeriver Deriver) Run()
    {
        using var rsa=RSA.Create(2048);
        var certRequest=new CertificateRequest("CN=Kafe2 Synthetic Test Ring",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        certRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment,false));
        using var cert=certRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddDays(1));
        var ring=Directory.CreateTempSubdirectory("Kafe2-Visit-TestRing-");
        IDataProtectionProvider NewHost(string scope)=>DataProtectionProvider.Create(ring,
            setup=>setup.SetApplicationName(scope).ProtectKeysWithCertificate(cert));
        var first=NewHost("Kafe2-Visit-Synthetic-Probe");
        var envelope=PreviewVisitKeyEnvelope.Create(first);
        var original=PreviewVisitKeyEnvelope.Open(first,envelope);
        var restarted=PreviewVisitKeyEnvelope.Open(NewHost("Kafe2-Visit-Synthetic-Probe"),envelope);
        var scopeMismatch=NewHost("Kafe2-Visit-Other-Application");
        var booking=Guid.NewGuid();
        var row=original.Deriver.NewRowId();
        foreach(var kind in new[]{EntryCredentialKind.ShortCode,EntryCredentialKind.Qr})
        {
            var value=original.Deriver.Derive(booking,kind,row);
            if(restarted.Deriver.Derive(booking,kind,row)!=value ||
               restarted.Hasher.Digest(booking,kind,value)!=original.Hasher.Digest(booking,kind,value))
                throw new InvalidOperationException("Restart changed a valid synthetic visit credential.");
        }
        if(!ring.GetFiles("key-*.xml").Any(f=>File.ReadAllText(f.FullName).Contains("encryptedSecret",StringComparison.Ordinal)))
            throw new InvalidOperationException("Synthetic key ring is missing encrypted key material.");
        Console.WriteLine("PASS: certificate-protected key ring reopens separately and preserves synthetic QR, PIN and verification digest");
        var corrupt=Convert.FromBase64String(envelope);
        corrupt[^1]^=1;
        CheckDenied(()=>PreviewVisitKeyEnvelope.Open(first,Convert.ToBase64String(corrupt)));
        CheckDenied(()=>PreviewVisitKeyEnvelope.Open(scopeMismatch,envelope));
        CheckDenied(()=>PreviewVisitKeyEnvelope.Open(first,null));
        Console.WriteLine("PASS: missing, tampered, and differently scoped protected visit keys fail closed without replacement");
        return restarted;
    }

    private static void CheckDenied(Action attempt)
    {
        try{attempt();}
        catch(InvalidOperationException){return;}
        throw new InvalidOperationException("Invalid visit key configuration was accepted.");
    }
}
