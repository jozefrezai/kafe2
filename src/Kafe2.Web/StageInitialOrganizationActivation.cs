using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace Kafe2.Web;

// Initial three-organization synthetic stage only. Compile-time actual evidence pins intentionally
// EMPTY until independently authenticated actual postseed/A/B/C/retirement/postmarker proof review.
// Nothing in runtime settings can fill them. No diagnostic/seed/customer route or write in this gate.
internal static class StageInitialOrganizationActivation
{
    internal static readonly Guid Deployment=Guid.Parse("b0b6897f-0d71-4ffe-a33f-c9f9915ab29c");
    internal static readonly Guid SeedAttempt=Guid.Parse("ebe8d574-ad20-4fcb-9cea-e518522b4790");
    internal static readonly Guid ReconcileAttempt=Guid.Parse("27ad684a-b65f-4b1b-afde-34b8e3dd54a0");
    internal static readonly Guid MarkerAttempt=Guid.Parse("a1523385-c419-4597-9e97-4eb6b45e1207");
    private const string ApprovalPin="FFDF5E9747324716070C9BEC7D42B8B436941D58D7DABE6B217679D6897D4BA7";
    private const string ActualA="",ActualB="",ActualC="",ActualRetirement="",ActualReconcile="",ActualMarkerTls="",ActualPriorRuntime="",ActualFreshOwner="",ActualPlan="",ActualSeededUtc="",ActualCCheckedUtc="",ActualMarkerCheckedUtc="";
    internal static bool PinsReady=>ActualPins() is not null;
    internal sealed record Pins(string A,string B,string C,string Retirement,string Reconcile,string MarkerTls,string PriorRuntime,string FreshOwner,string Plan,DateTimeOffset SeededUtc,DateTimeOffset CCheckedUtc,DateTimeOffset MarkerCheckedUtc)
    {
        internal bool WellFormed => new[]{A,B,C,Retirement,Reconcile,MarkerTls,PriorRuntime,FreshOwner,Plan}.All(Hex)&&new[]{A,B,C,Retirement,Reconcile,MarkerTls,PriorRuntime,FreshOwner}.Distinct(StringComparer.Ordinal).Count()==8&&SeededUtc.Offset==TimeSpan.Zero&&CCheckedUtc.Offset==TimeSpan.Zero&&MarkerCheckedUtc.Offset==TimeSpan.Zero&&SeededUtc<CCheckedUtc&&CCheckedUtc<=MarkerCheckedUtc&&MarkerCheckedUtc-CCheckedUtc<=TimeSpan.FromMinutes(15);
    }
    private static Pins? ActualPins()
    {
        if(!DateTimeOffset.TryParseExact(ActualSeededUtc,"O",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var seed)||!DateTimeOffset.TryParseExact(ActualCCheckedUtc,"O",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var owner)||!DateTimeOffset.TryParseExact(ActualMarkerCheckedUtc,"O",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var marker))return null;
        var p=new Pins(ActualA,ActualB,ActualC,ActualRetirement,ActualReconcile,ActualMarkerTls,ActualPriorRuntime,ActualFreshOwner,ActualPlan,seed,owner,marker);
        return p.WellFormed?p:null;
    }
    internal sealed record Verified(Pins Evidence,DateTimeOffset ActivationDeadline,bool Actual)
    {
        internal bool IsFresh(DateTimeOffset now)=>now.Offset==TimeSpan.Zero&&now>=Evidence.MarkerCheckedUtc&&now<ActivationDeadline;
    }
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record ReconcileReceipt(Guid DeploymentId,Guid SeedAttemptId,Guid ReconcileAttemptId,string Outcome,string Reason,string Evidence,int Pid,int SeedPid,string IntentReceiptSha256,string IntentEnvelopeSha256,string BeginPhaseSha256,string CommitAckSha256,string PlanDigest,DateTimeOffset SeededUtc,string FreshBaselineSha256,bool ClientTlsCertificateVerified,string ServerEncryptionFlag,int ObjectsChecked,int ProvisionRights,int ExactHistoryRows,int ExactSeededRows,DateTimeOffset CheckedUtc,bool ReadOnlyRolledBack,bool IntentStillPinned);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record PermissionError(int Number,int Class);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record MarkerReceipt(Guid DeploymentId,Guid AttemptId,string Scope,string Outcome,string Reason,string OwnerReceiptSha256,string ApprovalSha256,bool ClientTlsCertificateVerified,string ServerEncryptionFlag,int ObjectsChecked,int ExpectedObjectRights,int ExactHistoryRows,bool MarkerExact,bool AuditExact,string MarkerWriteSha256,string RetirementSha256,string ReconcileSha256,string Evidence,DateTimeOffset CheckedUtc,string PriorReceiptSha256,string CurrentCheckpoint,string LastCompletedCheckpoint,string FailureCategory,int? SqlErrorNumber,PermissionError[] OptionalDmvErrors);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record PriorReceipt(Guid DeploymentId,Guid AttemptId,string Scope,string Outcome,string Reason,string OwnerReceiptSha256,string ApprovalSha256,bool ClientTlsCertificateVerified,string ServerEncryptionFlag,int ObjectsChecked,int ExpectedObjectRights,int ExactHistoryRows,bool VisibleMarkerAbsent,string Evidence,DateTimeOffset CheckedUtc,string PriorReceiptSha256,string CurrentCheckpoint,string LastCompletedCheckpoint,string FailureCategory,int? SqlErrorNumber,PermissionError[] OptionalDmvErrors);
    internal static bool ValidEncryption(string? flag,PermissionError[]? errors)=>flag=="Encrypted"&&errors is {Length:0}||flag=="Unavailable"&&errors is [{Number:371,Class:14}];
    private static bool Hex(string? value)=>value is {Length:64}&&value.All(x=>x is >= '0' and <= '9' or >= 'A' and <= 'F')&&value.Any(x=>x!='0');
    private static bool Strict<T>(byte[] bytes,out T? result) where T:class
    {
        result=null;using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=5});
        if(doc.RootElement.ValueKind!=JsonValueKind.Object||!Unique(doc.RootElement))return false;
        var expected=typeof(T).GetProperties().Select(p=>p.Name).ToHashSet(StringComparer.Ordinal);
        if(!doc.RootElement.EnumerateObject().Select(p=>p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(expected))return false;
        result=JsonSerializer.Deserialize<T>(bytes);return result is not null;
    }
    private static bool Unique(JsonElement e)
    {
        if(e.ValueKind==JsonValueKind.Object){var seen=new HashSet<string>(StringComparer.Ordinal);foreach(var p in e.EnumerateObject())if(!seen.Add(p.Name)||!Unique(p.Value))return false;}
        else if(e.ValueKind==JsonValueKind.Array){foreach(var v in e.EnumerateArray())if(!Unique(v))return false;}
        return true;
    }
    private static bool SafeDir(string path){for(var d=new DirectoryInfo(path);d is not null;d=d.Parent)if(!d.Exists||(d.Attributes&FileAttributes.ReparsePoint)!=0||d.LinkTarget is not null)return false;return true;}
    private static bool ReadPinned(string folder,string name,string pin,out byte[] bytes)
    {
        bytes=[];var f=new FileInfo(Path.Combine(folder,name));if(!f.Exists||f.Length is <1 or >65536||(f.Attributes&FileAttributes.ReparsePoint)!=0||f.LinkTarget is not null)return false;
        bytes=File.ReadAllBytes(f.FullName);return bytes.Length<=65536&&CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes),Convert.FromHexString(pin));
    }
    // Raw A/B/C/retirement are provider-authenticated receipts not yet available; exact independently
    // reviewed source hashes bind those bytes. Never manufacture a provider transcript parser before observing its actual format.
    private static Verified? Read(string folder,Pins p,DateTimeOffset now,bool actual)
    {
        try{
            if(!p.WellFormed||now.Offset!=TimeSpan.Zero||now<p.MarkerCheckedUtc||now-p.MarkerCheckedUtc>TimeSpan.FromMinutes(10)||!SafeDir(folder)||Directory.GetDirectories(folder).Length!=0)return null;
            string[] names=["owner-A-receipt.bin","owner-B-receipt.bin","owner-C-receipt.bin","provision-retirement.bin","seed-reconcile.json","postmarker-runtime.json","prior-runtime-receipt.json"];
            if(!Directory.GetFiles(folder).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal).SetEquals(names))return null;
            if(!ReadPinned(folder,names[0],p.A,out _)||!ReadPinned(folder,names[1],p.B,out _)||!ReadPinned(folder,names[2],p.C,out _)||!ReadPinned(folder,names[3],p.Retirement,out _)||!ReadPinned(folder,names[4],p.Reconcile,out var reconcile)||!ReadPinned(folder,names[5],p.MarkerTls,out var marker)||!ReadPinned(folder,names[6],p.PriorRuntime,out var prior))return null;
            if(!Strict<ReconcileReceipt>(reconcile,out var r)||r is null||r.DeploymentId!=Deployment||r.SeedAttemptId!=SeedAttempt||r.ReconcileAttemptId!=ReconcileAttempt||r.Outcome!="VerifiedCommitted"||r.Reason!="ExactCommittedRowsVerified"||r.Evidence!="independent-postseed-exact-readonly-rollback-v1"||r.Pid<=0||r.SeedPid<=0||r.Pid==r.SeedPid||!Hex(r.IntentReceiptSha256)||!Hex(r.IntentEnvelopeSha256)||!Hex(r.BeginPhaseSha256)||(!Hex(r.CommitAckSha256)&&r.CommitAckSha256!="ABSENT")||r.PlanDigest!=p.Plan||r.SeededUtc.Offset!=TimeSpan.Zero||r.SeededUtc!=p.SeededUtc||r.FreshBaselineSha256!=p.FreshOwner||!r.ClientTlsCertificateVerified||r.ServerEncryptionFlag is not ("Encrypted" or "Unavailable")||r.ObjectsChecked!=171||r.ProvisionRights!=24||r.ExactHistoryRows!=70||r.ExactSeededRows!=18||r.CheckedUtc.Offset!=TimeSpan.Zero||r.CheckedUtc<r.SeededUtc||r.CheckedUtc>p.CCheckedUtc||!r.ReadOnlyRolledBack||!r.IntentStillPinned)return null;
            if(!Strict<MarkerReceipt>(marker,out var m)||m is null||m.DeploymentId!=Deployment||m.AttemptId!=MarkerAttempt||m.Scope!="runtime"||m.Outcome!="Verified"||m.Reason!="Passed"||m.OwnerReceiptSha256!=p.C||m.ApprovalSha256!=ApprovalPin||!m.ClientTlsCertificateVerified||!ValidEncryption(m.ServerEncryptionFlag,m.OptionalDmvErrors)||m.ObjectsChecked!=172||m.ExpectedObjectRights!=23||m.ExactHistoryRows!=70||!m.MarkerExact||!m.AuditExact||m.MarkerWriteSha256!=p.B||m.RetirementSha256!=p.Retirement||m.ReconcileSha256!=p.Reconcile||m.Evidence!="postmarker-runtime-tls-verification-only-no-writes-no-activation-v1"||m.CheckedUtc.Offset!=TimeSpan.Zero||m.CheckedUtc!=p.MarkerCheckedUtc||m.PriorReceiptSha256!=p.PriorRuntime||m.CurrentCheckpoint!="Finished"||m.LastCompletedCheckpoint!="Finished"||m.FailureCategory!="None"||m.SqlErrorNumber is not null)return null;
            if(!Strict<PriorReceipt>(prior,out var t)||t is null||t.DeploymentId!=Deployment||t.AttemptId==Guid.Empty||t.AttemptId==MarkerAttempt||t.Scope!="runtime"||t.Outcome!="Verified"||t.Reason!="Passed"||t.OwnerReceiptSha256!="BC645A54327B6592A76BA442395014316A6668745E3435707A3690963AEB9532"||t.ApprovalSha256!=ApprovalPin||!t.ClientTlsCertificateVerified||!ValidEncryption(t.ServerEncryptionFlag,t.OptionalDmvErrors)||t.ObjectsChecked!=171||t.ExpectedObjectRights!=22||t.ExactHistoryRows!=70||!t.VisibleMarkerAbsent||t.Evidence!="restricted-sql-dmv-permission-verification-only-no-writes-no-activation-v3"||t.CheckedUtc.Offset!=TimeSpan.Zero||t.CheckedUtc>r.SeededUtc||!Hex(t.PriorReceiptSha256)||t.CurrentCheckpoint!="Finished"||t.LastCompletedCheckpoint!="Finished"||t.FailureCategory!="None"||t.SqlErrorNumber is not null)return null;
            // Marker proof freshness at startup and a short first-activation lease. Reproof required after lapse/restart.
            return new(p,p.MarkerCheckedUtc.AddHours(2),actual);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or CryptographicException or JsonException or NotSupportedException or System.Security.SecurityException){return null;}
    }
    internal static Verified? TryReadActual(string content,string binary,DateTimeOffset now)
    {
        var p=ActualPins();if(p is null)return null; // before file access, password/DP or SQL
        try{
            if(!Path.IsPathFullyQualified(content)||!Path.IsPathFullyQualified(binary)||content.StartsWith("//",StringComparison.Ordinal)||content.StartsWith(@"\\",StringComparison.Ordinal)||binary.StartsWith("//",StringComparison.Ordinal)||binary.StartsWith(@"\\",StringComparison.Ordinal))return null;
            var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(content));var bin=Path.TrimEndingDirectorySeparator(Path.GetFullPath(binary));var site=Directory.GetParent(root);
            if(root!=bin||Path.GetFileName(root)!="wwwroot"||site?.Name!="site120177"||!SafeDir(root))return null;
            return Read(Path.Combine(site.FullName,"private","proofs","kafe2-stage-initial-org-"+Deployment.ToString("N")),p,now,true);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or System.Security.SecurityException){return null;}
    }
    internal static Verified? TryReadSynthetic(string folder,Pins pins,DateTimeOffset now)=>Read(folder,pins,now,false);

    // Explicit dynamic endpoint allowlist for the initial three-role test. Safe immutable static assets/pages
    // can still be fetched; no stateful future route is authorized by prefix or HTTP GET alone.
    internal static bool AllowedInitialRequest(HttpRequest request)
    {
        if(request.PathBase.HasValue)return false;
        var path=request.Path.Value??"";var method=request.Method;
        if(method=="POST")return request.Query.Count==0&&(path=="/ui13/organization/signin"||RolePath(path,"/signin")||RolePath(path,"/signout")||RolePath(path,"/revoke-others"));
        if(method!="GET"&&method!="HEAD")return false;
        if(path.StartsWith("/ui13/",StringComparison.OrdinalIgnoreCase)||path.StartsWith("/api/",StringComparison.OrdinalIgnoreCase)){
            if(method!="GET"||request.Query.Count!=0)return false;
            if(RolePath(path,"/sessions")||RolePath(path,"/alternate-roles")||path=="/ui13/organization/owner/branches")return true;
            const string owner="/ui13/organization/owner/branches/";
            if(path.StartsWith(owner,StringComparison.Ordinal)&&Guid.TryParseExact(path[owner.Length..],"D",out var id)&&id!=Guid.Empty)return true;
            return path is "/ui13/appearance/manager" or "/ui13/appearance/marketer" or "/ui13/appearance/owner" or "/ui13/appearance/customer";
        }
        // Static files and explicit HTML pages only; no generic unknown-dynamic GET.
        if(path is "/" or "/index.html" or "/enter" or "/admin/login" or "/marketer/login" or "/owner/login" or "/login")return true;
        return StaticAssets.Contains(path,StringComparer.Ordinal);
    }
    private static bool RolePath(string path,string suffix)=>path=="/ui13/organization/manager"+suffix||path=="/ui13/organization/marketer"+suffix||path=="/ui13/organization/owner"+suffix;
    private static readonly string[] StaticAssets=["/ui13-enter.css","/ui13-enter.js","/ui13-organization.js","/ui13-brand.js","/ui13-ocean.css","/discovery.css","/ops-panels.css","/typography.css","/cafe-icon.svg","/ui13-login-icon-cup.svg","/ui13-manager-marketer-assignments.js","/ui13-manager-report-layout.js","/ui13-neighborhood-map.js","/ui13-manager-admission.js","/ui13-manager-appearance.js","/ui13-manager-ratings.js","/ui13-manager-no-show-refunds.js","/ui13-manager-invoice-disputes.js","/ui13-manager-map-readiness.js","/ui13-manager-commission-tiers.js","/ui13-manager-offer-floor.js","/ui13-marketer-operations.js","/ui13-marketer-registration.js","/ui13-marketer-commission-records.js","/ui13-owner-operations.js","/ui13-owner-identity.js","/ui13-owner-plan-readonly.js","/ui13-owner-today-reservations.js","/ui13-operational-notices.js","/ui13-step09-mobile-nav.mjs","/theme.js","/form-feedback.js","/street-map.js","/restaurant-plan-geometry.js","/discovery.js","/openfreemap.js","/cafe-192.png","/cafe-512.png","/maps/bushehr-streets.json","/fonts/Vazirmatn.woff2"];
}
