using Kafe2.Application.Growth;
using Xunit;
namespace Kafe2.UnitTests;

public sealed class GrowthBackupPolicyTests
{
    private static readonly DateTimeOffset Now=new(2026,12,14,9,0,0,TimeSpan.Zero);
    [Fact]
    public void ManagedHostIsNeverSentAppControlledBackupWork()
    {
        var times=new BackupTimes(null,null,null,null,null);
        Assert.Equal(BackupWorkKind.HostStatusCheck,Assert.Single(GrowthBackupPolicy.Due(new(MaintenanceMode.ManagedByHost,true,true,true,true),times,Now)).Kind);
        Assert.Empty(GrowthBackupPolicy.Due(new(MaintenanceMode.ManagedByHost,true,true,true,false),times,Now));
    }
    [Fact]
    public void UnsupportedLogBackupAndMissingFullPrerequisiteRemainOff()
    {
        var options=new BackupCapabilities(MaintenanceMode.AppControlled,true,false,true,false);
        var times=new BackupTimes(null,null,null,null,null);
        Assert.Equal(new[]{BackupWorkKind.FullDatabase,BackupWorkKind.AttachmentFiles},GrowthBackupPolicy.Due(options,times,Now).Select(x=>x.Kind));
        Assert.DoesNotContain(GrowthBackupPolicy.Due(options with {TransactionLog=true},times,Now),x=>x.Kind==BackupWorkKind.TransactionLog);
        var supported=GrowthBackupPolicy.Due(options with {TransactionLog=true},times with {FullUtc=Now.AddHours(-2),LogUtc=Now.AddMinutes(-15)},Now);
        Assert.Contains(supported,x=>x.Kind==BackupWorkKind.TransactionLog&&x.RetentionDays==30);
        Assert.Contains(supported,x=>x.Kind==BackupWorkKind.IsolatedRestoreCheck);
    }
    [Fact]
    public void RestoreNeedsFreshReverificationSeparatePermissionAndExactVerifiedChecksum()
    {
        var sha=new string('a',64);
        var request=new RestoreCheck(Guid.NewGuid(),true,true,true,true,Now.AddMinutes(-5),Now,sha,sha);
        Assert.True(GrowthBackupPolicy.MayRunIsolatedRestore(request));
        Assert.False(GrowthBackupPolicy.MayRunIsolatedRestore(request with {HasDistinctRestorePermission=false}));
        Assert.False(GrowthBackupPolicy.MayRunIsolatedRestore(request with {ConfirmedIsolatedTarget=false}));
        Assert.False(GrowthBackupPolicy.MayRunIsolatedRestore(request with {ReverifiedUtc=Now.AddMinutes(-6)}));
        Assert.False(GrowthBackupPolicy.MayRunIsolatedRestore(request with {ConfirmedDigest=new string('b',64)}));
    }
}

