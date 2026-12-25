using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace Kafe2.Web;

// External trust boundary: operator/reviewer public key pin must be independently approved.
// This code verifies signed approval bytes, not provider authorship itself. Reviewer must
// authenticate the provider response and independently corroborate the exact claims; no
// self-generated local boolean can promote ambiguous host ACLs to accepted evidence.
internal static class StageProviderAclAttestation
{
    internal const string Site="site120177";
    // Exact current authorized stage evidence. A new stage or diagnostic requires independently
    // reviewed source/config changes. No trust in an uploader-selected diagnostic or first reply.
    internal sealed record EvidencePolicy(Guid DeploymentId,string DiagnosticSha256,string FirstRawReplySha256,string SecondRawReplySha256,string TicketId,string IndependentReviewSha256,string CanonicalManifestSha256,int RequiredReplies);
    internal static readonly EvidencePolicy ActualSiteEvidence=new(Guid.Parse("b0b6897f-0d71-4ffe-a33f-c9f9915ab29c"),"DF550732664706D92F426FD0696011D22C629E1F16968E4E69FFA8D74D16A1B2", "3183985DAB24F55C64F2470B3362DB3914E6AA781D54A7D87C27400773183FD3", "955265E002E2AB69DBCDECDBBACFFAFc30E92106B5562A8A578051F5C10CE4B4", "13416", "BCAEF1FD354495CCFAEFF73E4F66644BC936A060FEFC5AA6F17EE154C86AC4AA", "DBE96FA03EA07E3C10304514B500E200FC88431C976585C46A3EE63542EC7574",2);
    internal sealed record RawReply(string RawSha256,string MessageIdSha256,string AuthenticatedDomain,bool DkimPass,bool SpfPass,bool DmarcPass,DateTimeOffset ObservedUtc);
    internal sealed record RawManifest(string TicketId,string ExpectedSite,string ExpectedHost,Guid DeploymentId,string AclDiagnosticSha256,string IndependentReviewSha256,string Evidence,RawReply[] Replies);
    internal sealed record AclNode(string Node,string Decision,int Allows,int Denies,int BroadAllows,int UnknownAllows,int TrustedAllows,int ProcessAllows,int OpaqueRules);
    internal sealed record Diagnostic(Guid DiagnosticId,string Gate,string Identity,AclNode[] Nodes,bool ProbeReadWrite,string Evidence);
    internal sealed record Approval(Guid DeploymentId,string ExpectedSite,string ExpectedHost,Guid AclDiagnosticId,string AclDiagnosticSha256,string ProviderResponseSha256,
        Guid ReviewerApprovalId,string ReviewerKeySha256,DateTimeOffset ProviderResponseUtc,DateTimeOffset ReviewedUtc,DateTimeOffset ExpiresUtc,string Evidence,
        bool ProviderResponseAuthenticated,bool DedicatedProcessIdentityConfirmed,bool UnknownAllowPrincipalsResolved,bool OwnerAndAncestorControlResolved,
        bool PrivateFileAndDirectoryInheritanceConfirmed,bool ProviderUploadedPfxAclGuaranteed,bool NoOtherTenantReadWrite,bool NoCrossSiteProcessIdentitySharing,bool ProviderOperatorAndRetentionReviewed);
    internal static DateTimeOffset? Verify(string proof,Guid deployment,string approvalPin,string diagnosticPin,string reviewerKeyPin,string rawManifestPin,DateTimeOffset now,EvidencePolicy evidence)
    {
        try{
            var approvalPath=Path.Combine(proof,"provider-acl-evidence.json");var diagnosticPath=Path.Combine(proof,"acl-diagnostic-evidence.json");var keyPath=Path.Combine(proof,"provider-acl-reviewer.spki");var sigPath=Path.Combine(proof,"provider-acl-attestation.sig");var rawManifestPath=Path.Combine(proof,"provider-raw-response-manifest.json");
            if(!SafeDir(proof)||!SafeFile(approvalPath,8192)||!SafeFile(diagnosticPath,8192)||!SafeFile(keyPath,8192)||!SafeFile(sigPath,1024)||!SafeFile(rawManifestPath,16384)||!Hex(approvalPin)||!Hex(diagnosticPin)||!Hex(reviewerKeyPin)||!Hex(rawManifestPin)||!EqualHex(diagnosticPin,evidence.DiagnosticSha256)||!EqualHex(rawManifestPin,evidence.CanonicalManifestSha256)||deployment!=evidence.DeploymentId||evidence.RequiredReplies<2||evidence.RequiredReplies>8)return null;
            var approvalBytes=File.ReadAllBytes(approvalPath);var diagnosticBytes=File.ReadAllBytes(diagnosticPath);var keyBytes=File.ReadAllBytes(keyPath);var signature=File.ReadAllBytes(sigPath);var rawManifestBytes=File.ReadAllBytes(rawManifestPath);
            if(!Matches(SHA256.HashData(approvalBytes),approvalPin)||!Matches(SHA256.HashData(diagnosticBytes),diagnosticPin)||!Matches(SHA256.HashData(keyBytes),reviewerKeyPin)||!Matches(SHA256.HashData(rawManifestBytes),rawManifestPin))return null;
            using var reviewer=RSA.Create();reviewer.ImportSubjectPublicKeyInfo(keyBytes,out var read);
            if(read!=keyBytes.Length||reviewer.KeySize is <3072 or >4096||signature.Length!=reviewer.KeySize/8||!reviewer.VerifyData(approvalBytes,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pss))return null;
            if(!UniqueJson(approvalBytes)||!UniqueJson(diagnosticBytes)||!UniqueJson(rawManifestBytes))return null;
            var strict=new JsonSerializerOptions{UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
            var diagnostic=JsonSerializer.Deserialize<Diagnostic>(diagnosticBytes,strict);var approval=JsonSerializer.Deserialize<Approval>(approvalBytes,strict);
            var manifest=JsonSerializer.Deserialize<RawManifest>(rawManifestBytes,strict);
            if(diagnostic is null||approval is null||manifest is null||deployment==Guid.Empty||diagnostic.DiagnosticId==Guid.Empty||diagnostic.Gate!="IdentityOrAclAmbiguous"||diagnostic.Identity!="SharedOrCustom"||diagnostic.Evidence!="private-acl-read-only-no-keys-no-sql"||!diagnostic.ProbeReadWrite||diagnostic.Nodes is not {Length:10})return null;
            string[] nodes=["site-parent","private-root","certs","keys","proofs","certs-sample-file","keys-sample-dir","keys-sample-file","proofs-sample-dir","proofs-sample-file"];
            if(diagnostic.Nodes.Any(n=>n is null)||!diagnostic.Nodes.Select(n=>n.Node).Order(StringComparer.Ordinal).SequenceEqual(nodes.Order(StringComparer.Ordinal))||diagnostic.Nodes.Any(n=>n.Decision!="IdentityUnverified"||n.BroadAllows!=0||n.OpaqueRules!=0||!Bounded(n.Allows)||!Bounded(n.Denies)||!Bounded(n.TrustedAllows)||!Bounded(n.UnknownAllows)||!Bounded(n.ProcessAllows)||n.UnknownAllows<1||n.ProcessAllows<1||(long)n.Allows!=(long)n.UnknownAllows+n.TrustedAllows+n.ProcessAllows))return null;
            if(manifest.TicketId!=evidence.TicketId||manifest.ExpectedSite!=Site||manifest.ExpectedHost!=IsolatedStageProfile.SiteHost||manifest.DeploymentId!=deployment||!EqualHex(manifest.AclDiagnosticSha256,diagnosticPin)||!EqualHex(manifest.IndependentReviewSha256,evidence.IndependentReviewSha256)||manifest.Evidence!="authenticated-provider-raw-response-manifest-v1"||manifest.Replies is null||manifest.Replies.Length<evidence.RequiredReplies||manifest.Replies.Length>8||manifest.Replies.Any(x=>x is null||!Hex(x.RawSha256)||!Hex(x.MessageIdSha256)||x.AuthenticatedDomain!="monsterasp.net"||!x.DkimPass||!x.SpfPass||!x.DmarcPass||x.ObservedUtc>approval.ReviewedUtc||x.ObservedUtc>now)||
                manifest.Replies.Select(x=>x.RawSha256).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=manifest.Replies.Length||manifest.Replies.Select(x=>x.MessageIdSha256).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=manifest.Replies.Length||!manifest.Replies.Any(x=>EqualHex(x.RawSha256,evidence.FirstRawReplySha256))||!manifest.Replies.Any(x=>EqualHex(x.RawSha256,evidence.SecondRawReplySha256))||
                !EqualHex(approval.ProviderResponseSha256,rawManifestPin))return null;
            if(approval.DeploymentId!=deployment||approval.ExpectedSite!=Site||approval.ExpectedHost!=IsolatedStageProfile.SiteHost||approval.AclDiagnosticId!=diagnostic.DiagnosticId||!EqualHex(approval.AclDiagnosticSha256,diagnosticPin)||!Hex(approval.ProviderResponseSha256)||approval.ReviewerApprovalId==Guid.Empty||!EqualHex(approval.ReviewerKeySha256,reviewerKeyPin)||approval.Evidence!="provider-private-isolation-attested-v2"||
                !approval.ProviderResponseAuthenticated||!approval.DedicatedProcessIdentityConfirmed||!approval.UnknownAllowPrincipalsResolved||!approval.OwnerAndAncestorControlResolved||!approval.PrivateFileAndDirectoryInheritanceConfirmed||!approval.ProviderUploadedPfxAclGuaranteed||!approval.NoOtherTenantReadWrite||!approval.NoCrossSiteProcessIdentitySharing||!approval.ProviderOperatorAndRetentionReviewed)return null;
            // Short-lived attestation; review cannot predate response or be in the future.
            if(approval.ProviderResponseUtc>approval.ReviewedUtc||approval.ReviewedUtc>now||approval.ReviewedUtc-approval.ProviderResponseUtc>TimeSpan.FromDays(7)||approval.ExpiresUtc<=now.AddMinutes(30)||approval.ExpiresUtc-approval.ReviewedUtc>TimeSpan.FromDays(7))return null;
            return approval.ExpiresUtc;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or CryptographicException or JsonException or NotSupportedException or System.Security.SecurityException){return null;}
    }
    private static bool UniqueJson(byte[] bytes)
    {
        using var document=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=12});
        bool Check(JsonElement e)
        {
            if(e.ValueKind==JsonValueKind.Object){var names=new HashSet<string>(StringComparer.Ordinal);foreach(var p in e.EnumerateObject())if(!names.Add(p.Name)||!Check(p.Value))return false;}
            if(e.ValueKind==JsonValueKind.Array)foreach(var child in e.EnumerateArray())if(!Check(child))return false;
            return true;
        }
        return Check(document.RootElement);
    }
    private static bool Bounded(int count)=>count is >=0 and <=4096;
    private static bool Hex(string? value)=>value is {Length:64}&&value.All(char.IsAsciiHexDigit);
    private static bool EqualHex(string? a,string b)=>Hex(a)&&Matches(Convert.FromHexString(a!),b);
    private static bool Matches(byte[] bytes,string expected)=>Hex(expected)&&CryptographicOperations.FixedTimeEquals(bytes,Convert.FromHexString(expected));
    private static bool SafeDir(string p){for(var d=new DirectoryInfo(p);d is not null;d=d.Parent)if(!d.Exists||(d.Attributes&FileAttributes.ReparsePoint)!=0||d.LinkTarget is not null)return false;return true;}
    private static bool SafeFile(string p,long max){var f=new FileInfo(p);return f.Exists&&f.Length>0&&f.Length<=max&&(f.Attributes&FileAttributes.ReparsePoint)==0&&f.LinkTarget is null;}
}
