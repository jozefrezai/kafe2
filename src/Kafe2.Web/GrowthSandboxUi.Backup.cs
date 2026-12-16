using System.Text.Json;
using System.Text.RegularExpressions;
using Kafe2.Application.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal static async Task<IResult> BackupHealth(KafeDbContext core,Guid actor,string role,string contentRoot,CancellationToken ct)
    {
        if(role!="Manager")return Results.StatusCode(403);
        await using var db=Open(core);
        var wasGranted=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
               WHERE s.UserId={actor} AND p.PermissionKey='Maintenance.Backup.Read' AND s.CityId IS NULL AND s.BranchId IS NULL
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct)==1;
        if(!wasGranted)return Results.StatusCode(403);
        var name=db.Database.GetDbConnection().Database;
        var marker=await BackupMarker(contentRoot,name,ct);
        var failure=await BackupFailureMarker(contentRoot,name,ct);
        var now=TimeProvider.System.GetUtcNow();
        var plan=await ReadBackupPlan(db,ct);
        var canConfigure=await BackupPermission(db,actor,"Maintenance.Backup.Configure",ct)==1;
        var nextPlannedBackup=marker?.VerifiedUtc.AddHours(plan.CadenceHours)??now;
        var work=GrowthBackupPolicy.Due(new(MaintenanceMode.AppControlled,true,false,false,false),
            new(marker?.VerifiedUtc,null,marker?.VerifiedUtc,marker?.VerifiedUtc,null),now);
        return Results.Ok(new { preview=true,status=marker is null?"Unverified":"Verified",
            lastVerified=marker?.VerifiedUtc,lastFailure=failure?.FailedUtc,failureKind=failure?.Kind,
            failureTracking="LocalPreview",lastAttempt=marker is null&&failure is null?"Unverified":failure is not null&&(marker is null||failure.FailedUtc>=marker.VerifiedUtc)?"Failed":"Verified",
            reviewRetentionAfter=marker?.ReviewRetentionAfterUtc, retentionDays=plan.RetentionDays,
            plan.Revision, plan.CadenceHours, canConfigure, nextPlannedBackup,
            destination="LocalProtectedPreview", scheduled=work.Where(w=>w.Kind!=BackupWorkKind.FullDatabase).Select(w=>new{kind=w.Kind.ToString(),w.DueUtc})
                .Concat(nextPlannedBackup<=now?new[]{new{kind="FullDatabase",DueUtc=nextPlannedBackup},new{kind="AttachmentFiles",DueUtc=nextPlannedBackup}}:[]),
            autoExecution=false, transactionLog="Unsupported", hostingStatus="Unsupported",
            isolatedRestore=marker is null?"Unverified":"Verified" });
    }
    private static FileInfo? PreviewBackupFile(string root,string db,string leaf)
    {
        if(!Regex.IsMatch(db,@"\AKafe2_Demo_[a-f0-9]{12}\z",RegexOptions.CultureInvariant))return null;
        var app=new DirectoryInfo(root);
        // A loopback preview may run from source or from an explicitly named V2 bundle.
        // Never allow an arbitrary marker dir, a copy outside the checkout, or package user input to select it.
        var parent=app.Parent;
        DirectoryInfo? repo=null;
        if(app.Name.Equals("Kafe2.Web",StringComparison.OrdinalIgnoreCase)&&
            parent?.Name.Equals("src",StringComparison.OrdinalIgnoreCase)==true)
            repo=parent.Parent;
        else if((app.Name.Equals("web",StringComparison.OrdinalIgnoreCase)||
                 app.Name.Equals("web-acceptance",StringComparison.OrdinalIgnoreCase))&&
            parent?.Name.Equals("V2",StringComparison.OrdinalIgnoreCase)==true&&
            parent.Parent?.Name.Equals("artifacts",StringComparison.OrdinalIgnoreCase)==true)
            repo=parent.Parent.Parent;
        if(repo is null||!File.Exists(Path.Combine(repo.FullName,"Kafe2.sln")))return null;
        try{
            for(var d=app;d is not null&&d.FullName.StartsWith(repo.FullName+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);d=d.Parent)
                if(!d.Exists||d.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){return null;}
        var folder=Path.Combine(repo.FullName,"artifacts","V2-maintenance",db);
        var info=new FileInfo(Path.Combine(folder,leaf));
        try{
            for(var d=info.Directory;d is not null&&d.FullName.StartsWith(repo.FullName+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);d=d.Parent)
                if(!d.Exists||d.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
            return info.Exists&&!info.Attributes.HasFlag(FileAttributes.ReparsePoint)?info:null;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){return null;}
    }
    private sealed record FailedBackup(DateTimeOffset FailedUtc,string Kind);
    private static async Task<FailedBackup?> BackupFailureMarker(string root,string db,CancellationToken ct)
    {
        var info=PreviewBackupFile(root,db,"last-failure.json");
        if(info is null)return null;
        try{
            if(info.Length is <50 or >1024)return null;
            using var json=JsonDocument.Parse(await File.ReadAllTextAsync(info.FullName,ct));
            var p=json.RootElement;
            if(!p.TryGetProperty("Version",out var version)||version.ValueKind!=JsonValueKind.Number||
                !version.TryGetInt32(out var v)||v!=1||!p.TryGetProperty("Preview",out var preview)||preview.ValueKind!=JsonValueKind.True||
                !p.TryGetProperty("FailedUtc",out var utc)||!utc.TryGetDateTimeOffset(out var when)||when.Offset!=TimeSpan.Zero||
                when>TimeProvider.System.GetUtcNow()||!p.TryGetProperty("Kind",out var value)||value.ValueKind!=JsonValueKind.String||
                value.GetString() is not ("SimulatedFailure" or "BackupVerificationFailed"))return null;
            return new(when,value.GetString()!);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){return null;}
    }

    private sealed record VerifiedBackup(DateTimeOffset VerifiedUtc,DateTimeOffset ReviewRetentionAfterUtc);
    private static async Task<VerifiedBackup?> BackupMarker(string root,string db,CancellationToken ct)
    {
        var info=PreviewBackupFile(root,db,"last-verified.json");
        if(info is null)return null;
        try{
            if(!info.Exists||info.Length is <80 or >8192||info.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
            using var json=JsonDocument.Parse(await File.ReadAllTextAsync(info.FullName,ct));
            var p=json.RootElement;
            if(!p.TryGetProperty("VerifiedUtc",out var a)||!a.TryGetDateTimeOffset(out var at)||at.Offset!=TimeSpan.Zero||at>TimeProvider.System.GetUtcNow()||
                !p.TryGetProperty("ReviewRetentionAfterUtc",out var b)||!b.TryGetDateTimeOffset(out var retention)||retention!=at.AddDays(30)||
                !Digest(p,"BackupDigest")||!Digest(p,"FileArchiveDigest"))return null;
            return new(at,retention);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){return null;}

        static bool Digest(JsonElement p,string key)=>p.TryGetProperty(key,out var item)&&item.ValueKind==JsonValueKind.String&&
            item.GetString() is {Length:64} value&&value.All(char.IsAsciiHexDigit);
    }
}

