[CmdletBinding()]
param([string]$Database,[switch]$TestAttempt)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Only current isolated preview DB is allowed'}
$base='http://127.0.0.1:5202'
$path=$base+'/api/discovery/ops'
function Need($condition,$text){if(!$condition){throw $text}}
function Api($session,$leaf,$status,$body,$origin=$base){
 $p=@{Uri="$path$leaf";Method='Post';WebSession=$session;Headers=@{Origin=$origin};ContentType='application/json';Body=($body|ConvertTo-Json -Compress -Depth 12);SkipHttpErrorCheck=$true;TimeoutSec=10}
 $r=Invoke-WebRequest @p
 Need ($r.StatusCode -eq $status) "POST $leaf -> $($r.StatusCode), expected $status"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
function Login($n){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 Api $session '/signin' 200 @{role=$n}|Out-Null
 $session
}
function Sql([string]$q){
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw 'Synthetic CMS fixture SQL failed'}
 @($r|Where-Object {$_.Trim()})
}

$lookup="SELECT CONVERT(varchar(36),Id) FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%';"
$old=@(Sql $lookup)
$manager=Login 'manager'
$owner=Login 'owner'
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$current=@(Sql $lookup)
$new=@($current|Where-Object {$_ -notin $old})
if($new.Count -eq 0 -and $current.Count -eq 1 -and $old.Count -eq 1 -and $current[0] -eq $old[0]){$new=$current}
Need ($new.Count -eq 1 -and $new[0] -match '^[a-fA-F0-9-]{36}$') 'Fresh manager not identifiable'
$user=[guid]::Parse($new[0]).ToString('D')
$assignment=[Guid]::NewGuid().ToString('D')
$role=[Guid]::NewGuid().ToString('D')
function Health($session,$status){
 $r=Invoke-WebRequest -Uri "$path/growth-v2/backup-health" -WebSession $session -SkipHttpErrorCheck -TimeoutSec 7
 Need ($r.StatusCode -eq $status) "Backup status expected $status received $($r.StatusCode)"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
$plan='/growth-v2/backup-plan'
$payload=@{expectedRevision=0;cadenceHours=48;retentionDays=21}
Api $anon $plan 401 $payload|Out-Null
Api $owner $plan 403 $payload|Out-Null
Health $anon 401|Out-Null
Health $owner 403|Out-Null
Health $manager 403|Out-Null
try{
 Sql "IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Maintenance.Backup.Read') INSERT dbo.Permissions([Key]) VALUES('Maintenance.Backup.Read'); INSERT dbo.AspNetRoles(Id) VALUES('$role'); INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES('$role','Maintenance.Backup.Read'); INSERT dbo.ScopedRoleAssignments(Id,UserId,RoleId,CityId,BranchId) VALUES('$assignment','$user','$role',NULL,NULL);"|Out-Null
 $result=Health $manager 200
 Need (!$result.autoExecution -and $result.transactionLog -eq 'Unsupported' -and $result.hostingStatus -eq 'Unsupported' -and $result.retentionDays -eq 30) 'Backup unsupported modes misrepresented'
 Need ($null -eq $result.PSObject.Properties['backupDigest'] -and $null -eq $result.PSObject.Properties['path']) 'Private backup metadata was exposed'
 Need (!$result.canConfigure -and $result.revision -eq 0) 'Read permission must not grant editing'
 Api $manager $plan 403 $payload|Out-Null
 Sql "IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Maintenance.Backup.Configure') INSERT dbo.Permissions([Key]) VALUES('Maintenance.Backup.Configure'); INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES('$role','Maintenance.Backup.Configure');"|Out-Null
 Api $manager $plan 403 $payload 'http://invalid.local'|Out-Null
 Api $manager $plan 400 @{expectedRevision=0;cadenceHours=25;retentionDays=21}|Out-Null
 Api $manager $plan 400 @{expectedRevision=0;cadenceHours=48;retentionDays=91}|Out-Null
 $saved=Api $manager $plan 200 $payload
 Need ($saved.revision -eq 1 -and !$saved.autoExecution) 'Save incorrectly activates a backup'
 Api $manager $plan 409 $payload|Out-Null
 $replay=Api $manager $plan 200 @{expectedRevision=1;cadenceHours=48;retentionDays=21}
 Need ($replay.unchanged -and $replay.revision -eq 1) 'Same plan created a duplicate revision'
 $changed=Health $manager 200
 Need ($changed.canConfigure -and $changed.revision -eq 1 -and $changed.retentionDays -eq 21 -and $changed.cadenceHours -eq 48 -and !$changed.autoExecution -and $changed.destination -eq 'LocalProtectedPreview' -and [bool]$changed.nextPlannedBackup) 'Saved plan or safety flags were not read'
 if($TestAttempt){
  Need ($changed.status -eq 'Verified' -and !$changed.lastFailure -and $changed.lastAttempt -eq 'Verified') 'Expected separate successful evidence'
  $successPath=Join-Path $PWD "artifacts/V2-maintenance/$Database/last-verified.json"
  $oldHash=(Get-FileHash -LiteralPath $successPath).Hash
  $at=[DateTimeOffset]$changed.lastVerified
  $due=[DateTimeOffset]$changed.nextPlannedBackup
  Need ($due -eq $at.AddHours(48) -and @($changed.scheduled|Where-Object kind -eq 'FullDatabase').Count -eq 0) 'Suggested work contradicted the saved cadence'
  & ./scripts/Invoke-Phase07BackupPreview.ps1 -Database $Database -VerifyIsolatedBackup
  & ./scripts/Invoke-Phase07BackupPreview.ps1 -Database $Database -SimulateFailure
  $failure=Health $manager 200
  Need ($failure.lastAttempt -eq 'Failed' -and $failure.failureTracking -eq 'LocalPreview' -and $failure.failureKind -eq 'SimulatedFailure') 'Sourced failure missing'
  Need ($failure.lastVerified -eq $changed.lastVerified -and $null -ne $failure.lastFailure -and $failure.lastFailure -gt $failure.lastVerified) 'Failure overwrote the last verified backup'
  Need ($oldHash -eq (Get-FileHash -LiteralPath $successPath).Hash -and $failure.isolatedRestore -eq 'Verified' -and !$failure.autoExecution) 'Previous verified marker was modified'
  Health $owner 403|Out-Null
  'PASS last successful restore and later simulated failure are separate; preserved marker, privacy and disabled auto execution confirmed.'
 }
 'PASS authorized backup plan persisted with fixed protected destination; invalid input, stale revision, foreign origin and read-only access rejected.'
 $marker=Join-Path $PWD "artifacts/V2-maintenance/$Database/last-verified.json"
 if(Test-Path -LiteralPath $marker){
    Need ($result.status -eq 'Verified' -and $null -ne $result.lastVerified -and $result.isolatedRestore -eq 'Verified') 'Backup marker was present but not verified'
 }else{
    Need ($result.status -eq 'Unverified' -and $null -eq $result.lastVerified) 'Nonexistent backup marked verified'
 }
}finally{
 Sql "DELETE FROM dbo.ScopedRoleAssignments WHERE Id='$assignment'; DELETE FROM dbo.RolePermissions WHERE RoleId='$role' AND PermissionKey IN ('Maintenance.Backup.Read','Maintenance.Backup.Configure'); DELETE FROM dbo.AspNetRoles WHERE Id='$role';"|Out-Null
}
"PASS backup state $($result.status); active execution disabled, private paths excluded, anonymous and unauthorized staff denied."
