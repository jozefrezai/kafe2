using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Kafe2.Web;

// Stage runtime only, no seeding or key generation. Separate authorized sealing/ACL proof
// must already have happened outside the runtime. Never accepts the diagnostic proof scope.
internal sealed class IsolatedStageDataProtection : IDisposable
{
    private const string Prefix="IsolatedStage:DataProtection";
    private const string ReceiptEvidence="sealed-normal-stage-ring-v1";
    private readonly X509Certificate2 certificate;
    private readonly DateTimeOffset deadline;
    internal IDataProtectionProvider Provider { get; }
    internal bool IsUsableNow=>CanUseAt(DateTimeOffset.UtcNow);
    internal bool CanUseAt(DateTimeOffset now)=>now<deadline;
    private IsolatedStageDataProtection(X509Certificate2 cert,IDataProtectionProvider provider,DateTimeOffset deadline)
    {
        certificate=cert;this.deadline=deadline;
        Provider=new DeadlineProvider(provider,()=>IsUsableNow);
    }
    public void Dispose()=>certificate.Dispose();
    internal static string Scope(Guid deployment)=>"Kafe2.Stage.NormalPortal.v1."+deployment.ToString("N");
    // These are attestations supplied only after independent provider evidence review.
    // Config pins are NOT themselves proof of Windows ACLs, credentials or provider trust.
    internal sealed record Receipt(Guid DeploymentId,string CertificateSha256,string Discriminator,string RingSha256,
        string SentinelSha256,string ProviderAclEvidenceSha256,string CertificateHostEvidenceSha256,string StorageHostEvidenceSha256,string AclDiagnosticSha256,string ProviderAclReviewerKeySha256,string ProviderRawManifestSha256,
        string Evidence,int CreatedPid,int VerifiedPid);
    internal sealed record CertificateHostEvidence(Guid DiagnosticId,string Gate,string Legacy,string Documented,string Evidence);
    internal sealed record StorageHostEvidence(Guid ProofId,string CertificatePin,string AppScope,string RingHash,string SentinelHash,int CreatedPid,int VerifiedPid);

    // Actual runtime is fixed to the reviewed deployment and its restricted runtime principal.
    // Actual initial three-organization stage only. Strict process namespace before private
    // file reads or any SQL. Later discovery/customer/test profiles require separate review.
    internal static bool ActualNormalConfigAllowed(IConfiguration c)
    {
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"NormalPortal","NormalPortal:Enabled","IsolatedStage","IsolatedStage:Enabled","IsolatedStage:ExpectedCatalog","IsolatedStage:RuntimeUser","IsolatedStage:DeploymentId","ConnectionStrings","ConnectionStrings:NormalPortal",Prefix};
        foreach(var f in new[]{"Mode","ExpectedHost","CertificateSha256","CertificatePassword","ReceiptSha256","ProviderAclEvidenceSha256","CertificateHostEvidenceSha256","StorageHostEvidenceSha256","AclDiagnosticSha256","ProviderAclReviewerKeySha256","ProviderRawManifestSha256"})allowed.Add(Prefix+":"+f);
        return Keys(c).All(k=>!k.StartsWith("KAFE2_",StringComparison.OrdinalIgnoreCase)&&!k.Equals("NormalPublicDiscovery",StringComparison.OrdinalIgnoreCase)&&!k.StartsWith("NormalPublicDiscovery:",StringComparison.OrdinalIgnoreCase)&&
            (!(k.Equals("IsolatedStage",StringComparison.OrdinalIgnoreCase)||k.StartsWith("IsolatedStage:",StringComparison.OrdinalIgnoreCase)||
               k.Equals("NormalPortal",StringComparison.OrdinalIgnoreCase)||k.StartsWith("NormalPortal:",StringComparison.OrdinalIgnoreCase)||
               k.Equals("ConnectionStrings",StringComparison.OrdinalIgnoreCase)||k.StartsWith("ConnectionStrings:",StringComparison.OrdinalIgnoreCase))||allowed.Contains(k)));
    }
    private static IEnumerable<string> Keys(IConfiguration c){foreach(var child in c.GetChildren()){yield return child.Path;foreach(var path in Keys(child))yield return path;}}
    // This guard is pure/metadata-only and runs before private evidence reads and before SQL.
    internal static bool MatchesActualScope(IConfiguration c,string content,string binary)
    {
        try
        {
            if(!ActualNormalConfigAllowed(c)||c["NormalPortal:Enabled"]!="true"||c["IsolatedStage:Enabled"]!="verified-synthetic-stage-v1"||c["IsolatedStage:ExpectedCatalog"]!="db89674"||c["IsolatedStage:RuntimeUser"]!="db89674_runtime"||
                c["IsolatedStage:DeploymentId"]!="b0b6897f-0d71-4ffe-a33f-c9f9915ab29c"||
                !string.Equals(c[Prefix+":CertificateSha256"],"954AF59924CDFC83EE2C987DCB22DA44C73811672B79E7C657BF120145F61D48",StringComparison.OrdinalIgnoreCase)||
                !string.Equals(c[Prefix+":ReceiptSha256"],"53C85E1EAB788851D49784355E584EC18E6DFDAB5016EFCF6F418CCA835B4C53",StringComparison.OrdinalIgnoreCase)||
                !string.Equals(c[Prefix+":ProviderAclEvidenceSha256"],"FFDF5E9747324716070C9BEC7D42B8B436941D58D7DABE6B217679D6897D4BA7",StringComparison.OrdinalIgnoreCase)||
                !string.Equals(c[Prefix+":AclDiagnosticSha256"],"DF550732664706D92F426FD0696011D22C629E1F16968E4E69FFA8D74D16A1B2",StringComparison.OrdinalIgnoreCase)||
                !string.Equals(c[Prefix+":ProviderAclReviewerKeySha256"],"0CB381D969BD590D1361083C29790A7E8CE921C29B894F3EFE8E269D7FC1F1B3",StringComparison.OrdinalIgnoreCase)||
                !string.Equals(c[Prefix+":ProviderRawManifestSha256"],"DBE96FA03EA07E3C10304514B500E200FC88431C976585C46A3EE63542EC7574",StringComparison.OrdinalIgnoreCase)||
                !string.Equals(c[Prefix+":CertificateHostEvidenceSha256"],"EA99311BD979C365B3AACA108885FD27175B5464E0141552F27B19A4F3EC01FC",StringComparison.OrdinalIgnoreCase)||
                !string.Equals(c[Prefix+":StorageHostEvidenceSha256"],"0B5771EB553C3F2ED78CB1A1CC9FFC78296C830402A28B525F4E2008ED29F2B7",StringComparison.OrdinalIgnoreCase)||
                !LocalAbsolute(content)||!LocalAbsolute(binary))return false;
            var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(content));
            var bin=Path.TrimEndingDirectorySeparator(Path.GetFullPath(binary));
            return root.Equals(bin,StringComparison.OrdinalIgnoreCase)&&Path.GetFileName(root).Equals("wwwroot",StringComparison.OrdinalIgnoreCase)&&
                Directory.GetParent(root)?.Name.Equals("site120177",StringComparison.OrdinalIgnoreCase)==true&&SafeDir(root);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or System.Security.SecurityException){return false;}
    }
    internal static IsolatedStageDataProtection? TryOpen(IConfiguration c,string content,string binary)=>
        MatchesActualScope(c,content,binary)?TryOpenCore(c,content,binary,StageProviderAclAttestation.ActualSiteEvidence):null;

    // Internal policy seam used only by the isolated source-linked synthetic test harness.
    // Program calls the fixed actual-site wrapper above; no config or HTTP input selects this.
    internal static IsolatedStageDataProtection? TryOpenCore(IConfiguration c,string content,string binary,StageProviderAclAttestation.EvidencePolicy evidence)
    {
        X509Certificate2? cert=null;
        try
        {
            if(c["IsolatedStage:Enabled"]!="verified-synthetic-stage-v1"||c["NormalPortal:Enabled"]!="true"||
                c[Prefix+":Mode"]!="verified-sealed-stage-v1"||c[Prefix+":ExpectedHost"]!=IsolatedStageProfile.SiteHost||
                !Guid.TryParseExact(c["IsolatedStage:DeploymentId"],"D",out var id)||id==Guid.Empty||
                Has(c,"IsolatedStage:Provisioning")||Has(c,"IsolatedStage:StorageProof")||Has(c,"IsolatedStage:StorageDiagnostic")||Has(c,"IsolatedStage:CertificateDiagnostic")||Has(c,"IsolatedStage:AclDiagnostic")||Has(c,"IsolatedStage:NormalRingSeal")||
                Has(c,"NormalPortal:Customer"))return null;
            string[] fields=["Mode","ExpectedHost","CertificateSha256","CertificatePassword","ReceiptSha256","ProviderAclEvidenceSha256","CertificateHostEvidenceSha256","StorageHostEvidenceSha256","AclDiagnosticSha256","ProviderAclReviewerKeySha256","ProviderRawManifestSha256"];
            if(c.AsEnumerable().Where(x=>x.Key.StartsWith(Prefix+":",StringComparison.OrdinalIgnoreCase)).Any(x=>!fields.Contains(x.Key[(Prefix.Length+1)..],StringComparer.OrdinalIgnoreCase)))return null;
            var pin=c[Prefix+":CertificateSha256"];var receiptPin=c[Prefix+":ReceiptSha256"];var aclPin=c[Prefix+":ProviderAclEvidenceSha256"];var certHostPin=c[Prefix+":CertificateHostEvidenceSha256"];var storagePin=c[Prefix+":StorageHostEvidenceSha256"];var diagnosticPin=c[Prefix+":AclDiagnosticSha256"];var reviewerPin=c[Prefix+":ProviderAclReviewerKeySha256"];var rawManifestPin=c[Prefix+":ProviderRawManifestSha256"];
            if(!Hex(pin)||!Hex(receiptPin)||!Hex(aclPin)||!Hex(certHostPin)||!Hex(storagePin)||!Hex(diagnosticPin)||!Hex(reviewerPin)||!Hex(rawManifestPin)||c[Prefix+":CertificatePassword"] is not {Length:>=24 and <=128} password||string.IsNullOrWhiteSpace(password))return null;
            if(!LocalAbsolute(content)||!LocalAbsolute(binary))return null;
            var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(content));var bin=Path.TrimEndingDirectorySeparator(Path.GetFullPath(binary));
            if(!root.Equals(bin,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(root).Equals("wwwroot",StringComparison.OrdinalIgnoreCase)||!SafeDir(root))return null;
            var marker=Path.Combine(root,IsolatedStageProfile.MarkerFile);if(!SafeFile(marker,128)||File.ReadAllText(marker)!=IsolatedStageProfile.MarkerValue||File.Exists(Path.Combine(root,"Kafe2.AnonymousPreview")))return null;
            var privateRoot=Path.Combine(Directory.GetParent(root)!.FullName,"private");var token=id.ToString("N");
            var certDir=Path.Combine(privateRoot,"certs");var ringDir=Path.Combine(privateRoot,"keys","kafe2-stage-normal-"+token);var proofDir=Path.Combine(privateRoot,"proofs","kafe2-stage-normal-"+token);
            if(!SafeDir(privateRoot)||!SafeDir(certDir)||!SafeDir(ringDir)||!SafeDir(proofDir))return null;
            var certPath=Path.Combine(certDir,"kafe2-stage-normal-"+token+".pfx");var receiptPath=Path.Combine(proofDir,"verified.json");var sentinelPath=Path.Combine(proofDir,"sentinel.bin");
            var hostEvidencePath=Path.Combine(proofDir,"certificate-host-evidence.json");var aclEvidencePath=Path.Combine(proofDir,"provider-acl-evidence.json");var storageEvidencePath=Path.Combine(proofDir,"storage-host-evidence.json");
            if(!SafeFile(certPath,65536)||!SafeFile(receiptPath,8192)||!SafeFile(sentinelPath,4096)||!SafeFile(hostEvidencePath,8192)||!SafeFile(aclEvidencePath,8192)||!SafeFile(storageEvidencePath,8192))return null;
            var hostEvidenceBytes=File.ReadAllBytes(hostEvidencePath);var aclEvidenceBytes=File.ReadAllBytes(aclEvidencePath);var storageEvidenceBytes=File.ReadAllBytes(storageEvidencePath);
            if(!Matches(SHA256.HashData(hostEvidenceBytes),certHostPin!)||!Matches(SHA256.HashData(aclEvidenceBytes),aclPin!)||!Matches(SHA256.HashData(storageEvidenceBytes),storagePin!))return null;
            var hostEvidence=JsonSerializer.Deserialize<CertificateHostEvidence>(hostEvidenceBytes);
            var aclDeadline=StageProviderAclAttestation.Verify(proofDir,id,aclPin!,diagnosticPin!,reviewerPin!,rawManifestPin!,DateTimeOffset.UtcNow,evidence);
            if(aclDeadline is null)return null;
            var storageEvidence=JsonSerializer.Deserialize<StorageHostEvidence>(storageEvidenceBytes);
            if(!ValidStorageEvidence(storageEvidence,id,pin!))return null;
            if(hostEvidence is null||hostEvidence.DiagnosticId==Guid.Empty||hostEvidence.Gate!="CertificateChecked"||hostEvidence.Documented!="Pass"||hostEvidence.Legacy is not ("ImportRefused" or "Pass")||hostEvidence.Evidence!="certificate-only-no-persisted-keys-no-sql")return null;
            var receiptBytes=File.ReadAllBytes(receiptPath);if(!Matches(SHA256.HashData(receiptBytes),receiptPin!))return null;
            var receipt=JsonSerializer.Deserialize<Receipt>(receiptBytes);
            if(receipt is null||receipt.DeploymentId!=id||receipt.Discriminator!=Scope(id)||receipt.Evidence!=ReceiptEvidence||receipt.CreatedPid<=0||receipt.VerifiedPid<=0||receipt.CreatedPid==receipt.VerifiedPid||
                !EqualHex(receipt.CertificateSha256,pin!)||!EqualHex(receipt.ProviderAclEvidenceSha256,aclPin!)||!EqualHex(receipt.CertificateHostEvidenceSha256,certHostPin!)||!EqualHex(receipt.StorageHostEvidenceSha256,storagePin!)||!EqualHex(receipt.AclDiagnosticSha256,diagnosticPin!)||!EqualHex(receipt.ProviderAclReviewerKeySha256,reviewerPin!)||!EqualHex(receipt.ProviderRawManifestSha256,rawManifestPin!)||!Hex(receipt.RingSha256)||!Hex(receipt.SentinelSha256))return null;
            var now=DateTimeOffset.UtcNow;
            // Exactly one initial sealed key, no revocation/extra files/directory, no auto-rotation.
            // Short-lived stage only. Renewal requires separate seal/review; never regenerate here.
            var candidateFiles=Directory.GetFiles(ringDir);if(candidateFiles.Length!=1||Directory.GetDirectories(ringDir).Length!=0)return null;
            var keyPath=candidateFiles[0];var filename=Path.GetFileName(keyPath);
            if(!filename.StartsWith("key-",StringComparison.Ordinal)||Path.GetExtension(filename)!=".xml"||!Guid.TryParseExact(filename[4..^4],"D",out var keyId)||!SafeFile(keyPath,1024*1024))return null;
            var keyBytes=File.ReadAllBytes(keyPath);using(var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {hash.AppendData(Encoding.UTF8.GetBytes(filename));hash.AppendData(SHA256.HashData(keyBytes));if(!Matches(hash.GetHashAndReset(),receipt.RingSha256))return null;}
            using var input=new MemoryStream(keyBytes);using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=1024*1024});
            var element=XElement.Load(reader);
            if(element.Name!="key"||!Guid.TryParse((string?)element.Attribute("id"),out var actual)||actual!=keyId||
                !DateTimeOffset.TryParse((string?)element.Element("activationDate"),out var activation)||activation>now||
                !DateTimeOffset.TryParse((string?)element.Element("expirationDate"),out var expiration)||expiration<=now.AddMinutes(30)||
                element.Descendants().Count(e=>e.Name.LocalName=="encryptedSecret")!=1||element.Descendants().Any(e=>e.Name.LocalName=="masterKey"))return null;
            // Only the provider-documented, independently proven ephemeral Windows flag combination.
            var flags=X509KeyStorageFlags.MachineKeySet|X509KeyStorageFlags.EphemeralKeySet;
            try{using var unexpected=X509CertificateLoader.LoadPkcs12FromFile(certPath,"incorrect-"+Guid.NewGuid().ToString("N"),flags);return null;}catch(CryptographicException){}
            cert=X509CertificateLoader.LoadPkcs12FromFile(certPath,password,flags);
            if(!cert.HasPrivateKey||cert.GetNameInfo(X509NameType.SimpleName,false)!="KAFE2 stage normal portal "+token||!cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData)||
                cert.NotBefore.ToUniversalTime()>now.UtcDateTime||cert.NotAfter.ToUniversalTime()<=now.UtcDateTime.AddMinutes(30)||cert.NotAfter.ToUniversalTime()-cert.NotBefore.ToUniversalTime()>TimeSpan.FromDays(31)||!Matches(cert.GetCertHash(HashAlgorithmName.SHA256),pin!))return null;
            using(var rsa=cert.GetRSAPrivateKey())if(rsa is null||rsa.KeySize is <2048 or >4096)return null;
            var heldCertificate=cert;
            // Snapshot exact reviewed XML; no later filesystem mutation can be read by this process.
            // The read-only repository throws on write even if DP generation were accidentally enabled.
            var provider=DataProtectionProvider.Create(new DirectoryInfo(ringDir),b=>{
                b.SetApplicationName(Scope(id)).ProtectKeysWithCertificate(heldCertificate).UnprotectKeysWithAnyCertificate(heldCertificate).DisableAutomaticKeyGeneration();
                b.Services.Configure<KeyManagementOptions>(o=>o.XmlRepository=new ReadOnlyRing(element));
            });
            var protector=provider.CreateProtector("Kafe2.Stage.NormalPortal.Seal.v1",token);
            var sentinel=protector.Unprotect(File.ReadAllBytes(sentinelPath));
            try{
                if(sentinel.Length!=32||!Matches(SHA256.HashData(sentinel),receipt.SentinelSha256))return null;
            }finally{CryptographicOperations.ZeroMemory(sentinel);}
            var test=RandomNumberGenerator.GetBytes(32);byte[]? round=null;
            try{round=protector.Unprotect(protector.Protect(test));if(!CryptographicOperations.FixedTimeEquals(test,round))return null;}
            finally{CryptographicOperations.ZeroMemory(test);if(round is not null)CryptographicOperations.ZeroMemory(round);}
            var certExpiry=new DateTimeOffset(cert.NotAfter.ToUniversalTime());
            var firstDeadline=expiration<certExpiry?expiration:certExpiry;var deadline=(firstDeadline<aclDeadline.Value?firstDeadline:aclDeadline.Value).AddMinutes(-30);
            var lease=new IsolatedStageDataProtection(cert,provider,deadline);cert=null;return lease;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or CryptographicException or JsonException or XmlException or NotSupportedException or System.Security.SecurityException){return null;}
        finally{cert?.Dispose();}
    }
    // Every protection operation also checks the immutable activation deadline.
    // Existing authenticated HTTP requests are separately blocked by stage middleware.
    internal sealed class DeadlineProvider(IDataProtectionProvider inner,Func<bool> active):IDataProtectionProvider
    {
        public IDataProtector CreateProtector(string purpose)
        {
            Check(active);return new DeadlineProtector(inner.CreateProtector(purpose),active);
        }
        private static void Check(Func<bool> active){if(!active())throw new CryptographicException("Sealed stage key deadline elapsed.");}
        private sealed class DeadlineProtector(IDataProtector inner,Func<bool> active):IDataProtector
        {
            public IDataProtector CreateProtector(string purpose){Check(active);return new DeadlineProtector(inner.CreateProtector(purpose),active);}
            public byte[] Protect(byte[] plaintext){Check(active);return inner.Protect(plaintext);}
            public byte[] Unprotect(byte[] protectedData){Check(active);return inner.Unprotect(protectedData);}
        }
    }
    private sealed class ReadOnlyRing(XElement content):IXmlRepository
    {
        public IReadOnlyCollection<XElement> GetAllElements()=>[new XElement(content)];
        public void StoreElement(XElement element,string friendlyName)=>throw new InvalidOperationException("Sealed stage key ring is read only.");
    }
    internal static bool ValidStorageEvidence(StorageHostEvidence? storage,Guid deployment,string normalPin)=>storage is not null&&storage.ProofId!=Guid.Empty&&storage.ProofId!=deployment&&storage.AppScope=="Kafe2.Stage.StorageProof."+storage.ProofId.ToString("N")&&Hex(storage.CertificatePin)&&!EqualHex(storage.CertificatePin,normalPin)&&Hex(storage.RingHash)&&Hex(storage.SentinelHash)&&storage.CreatedPid>0&&storage.VerifiedPid>0&&storage.CreatedPid!=storage.VerifiedPid;
    private static bool Has(IConfiguration c,string p)=>c.AsEnumerable().Any(x=>x.Key.Equals(p,StringComparison.OrdinalIgnoreCase)||x.Key.StartsWith(p+":",StringComparison.OrdinalIgnoreCase));
    private static bool Hex(string? value)=>value is {Length:64}&&value.All(char.IsAsciiHexDigit);
    private static bool EqualHex(string? a,string b)=>Hex(a)&&Matches(Convert.FromHexString(a!),b);
    private static bool Matches(byte[] bytes,string expected)=>Hex(expected)&&CryptographicOperations.FixedTimeEquals(bytes,Convert.FromHexString(expected));
    private static bool LocalAbsolute(string p)=>Path.IsPathFullyQualified(p)&&!p.StartsWith(@"\\",StringComparison.Ordinal)&&!p.StartsWith("//",StringComparison.Ordinal);
    private static bool SafeDir(string p){for(var d=new DirectoryInfo(p);d is not null;d=d.Parent)if(!d.Exists||(d.Attributes&FileAttributes.ReparsePoint)!=0||d.LinkTarget is not null)return false;return true;}
    private static bool SafeFile(string p,long max){var f=new FileInfo(p);return f.Exists&&f.Length>0&&f.Length<=max&&(f.Attributes&FileAttributes.ReparsePoint)==0&&f.LinkTarget is null;}
}
