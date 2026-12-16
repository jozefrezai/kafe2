namespace Kafe2.Application.Growth;

public enum MaintenanceMode { AppControlled, ManagedByHost }
public enum BackupWorkKind { FullDatabase, TransactionLog, AttachmentFiles, IsolatedRestoreCheck, HostStatusCheck }
public sealed record BackupCapabilities(MaintenanceMode Mode,bool FullDatabase,bool TransactionLog,bool AttachmentFiles,bool HostStatusReadable);
public sealed record BackupTimes(DateTimeOffset? FullUtc,DateTimeOffset? LogUtc,DateTimeOffset? FilesUtc,DateTimeOffset? RestoreTestUtc,
    DateTimeOffset? HostStatusUtc);
public sealed record BackupWork(BackupWorkKind Kind,DateTimeOffset DueUtc,int RetentionDays);
public sealed record RestoreCheck(Guid Actor,bool SuperAdmin,bool HasDistinctRestorePermission,bool ConfirmedIsolatedTarget,
    bool ChecksumValidated,DateTimeOffset? ReverifiedUtc,DateTimeOffset NowUtc,string BackupDigest,string ConfirmedDigest);

public static class GrowthBackupPolicy
{
    public static IReadOnlyList<BackupWork> Due(BackupCapabilities capabilities,BackupTimes last,DateTimeOffset now)
    {
        if(now.Offset!=TimeSpan.Zero||!Enum.IsDefined(capabilities.Mode))return [];
        var work=new List<BackupWork>();
        if(capabilities.Mode==MaintenanceMode.ManagedByHost)
        {
            if(capabilities.HostStatusReadable)Add(BackupWorkKind.HostStatusCheck,last.HostStatusUtc,TimeSpan.FromHours(1),0);
            return work;
        }
        if(capabilities.FullDatabase)
        {
            Add(BackupWorkKind.FullDatabase,last.FullUtc,TimeSpan.FromDays(1),30);
            if(last.FullUtc is { } full&&full<=now)Add(BackupWorkKind.IsolatedRestoreCheck,last.RestoreTestUtc,TimeSpan.FromDays(7),30);
        }
        // Do not schedule an unsupported log backup; it requires an existing full backup.
        if(capabilities.FullDatabase&&capabilities.TransactionLog&&last.FullUtc is { } backup&&backup<=now)
            Add(BackupWorkKind.TransactionLog,last.LogUtc,TimeSpan.FromMinutes(15),30);
        if(capabilities.AttachmentFiles)Add(BackupWorkKind.AttachmentFiles,last.FilesUtc,TimeSpan.FromDays(1),30);
        return work.OrderBy(x=>x.Kind).ToArray();

        void Add(BackupWorkKind kind,DateTimeOffset? completed,TimeSpan cadence,int retention)
        {
            if(completed is { } when&&(when.Offset!=TimeSpan.Zero||when>now))return;
            if(completed is null||now-completed.Value>=cadence)work.Add(new(kind,completed?.Add(cadence)??now,retention));
        }
    }

    /// <summary>Applies only to an explicit isolated recovery check. This policy does not run restore commands.</summary>
    public static bool MayRunIsolatedRestore(RestoreCheck x)=>
        x.Actor!=Guid.Empty&&x.SuperAdmin&&x.HasDistinctRestorePermission&&x.ConfirmedIsolatedTarget&&x.ChecksumValidated&&
        x.NowUtc.Offset==TimeSpan.Zero&&x.ReverifiedUtc is { } at&&at.Offset==TimeSpan.Zero&&
        x.NowUtc>=at&&x.NowUtc-at<=TimeSpan.FromMinutes(5)&&Digest(x.BackupDigest)&&Digest(x.ConfirmedDigest)&&
        StringComparer.OrdinalIgnoreCase.Equals(x.BackupDigest,x.ConfirmedDigest);

    private static bool Digest(string value)=>value?.Length==64&&value.All(char.IsAsciiHexDigit);
}

