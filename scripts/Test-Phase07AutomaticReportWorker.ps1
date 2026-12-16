param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '\AKafe2_Demo_[a-f0-9]{12}\z' -or $Database -cne $env:KAFE2_WEB_SANDBOX -or
   $env:KAFE2_WEB_REPORT_WORKER -cne 'isolated'){throw 'Only isolated synthetic auto-worker fixture is allowed'}
$base='http://127.0.0.1:5202';$ops="$base/api/discovery/ops";$path="$ops/growth-v2/report-schedule"
function Api($session,$url,$code,$body){
 $r=Invoke-WebRequest $url -Method Post -WebSession $session -Headers @{Origin=$base} -ContentType 'application/json' -Body ($body|ConvertTo-Json -Compress) -SkipHttpErrorCheck -TimeoutSec 10
 if($r.StatusCode -ne $code){throw "$url got $($r.StatusCode), expected $code"}
 if($r.Headers.'Content-Type' -match 'json'){return ($r.Content|ConvertFrom-Json)}
}
function Sql([string]$Q){
 $rows=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$Q)
 if($LASTEXITCODE){throw 'Isolated schedule worker SQL failed'}
 return @($rows|Where-Object {$_.Trim()})
}
$m=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$null=Api $m "$ops/signin" 200 @{role='Manager'}
$remote=[guid]::NewGuid();$denied=[guid]::NewGuid();$legacy=[guid]::NewGuid();$pause=[guid]::NewGuid()
$null=Sql @"
DECLARE @m uniqueidentifier=(SELECT TOP(1) Id FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%' ORDER BY Id);
DECLARE @role uniqueidentifier, @city uniqueidentifier;
SELECT TOP(1) @role=RoleId,@city=CityId FROM dbo.ScopedRoleAssignments WHERE UserId=@m AND CityId IS NOT NULL AND BranchId IS NULL ORDER BY RoleId;
IF @role IS NULL OR @city IS NULL THROW 51561,'Synthetic city role missing',1;
IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Reports.Growth') INSERT dbo.Permissions([Key]) VALUES('Reports.Growth');
IF NOT EXISTS(SELECT 1 FROM dbo.RolePermissions WHERE RoleId=@role AND PermissionKey='Reports.Growth')
 INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES(@role,'Reports.Growth');
UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=@m WHERE Feature=13;
DECLARE @zone nvarchar(100)=(SELECT TimeZoneId FROM dbo.Cities WHERE Id=@city), @past datetimeoffset=DATEADD(minute,-1,SYSUTCDATETIME());
INSERT dbo.Cities(Id,Name,TimeZoneId) VALUES('$remote',N'Phase 7 unauthorized city',@zone);
INSERT v2.GrowthScheduledReports(Id,ManagerId,ReportKey,TimeZoneId,ScheduleRule,Channel,NextRunUtc,Enabled)
 VALUES('$denied',@m,'branch-ledger-daily',@zone,'daily@08:05',3,@past,1),
 ('$legacy',@m,'branch-ledger-daily',@zone,'daily@08:06',3,@past,1),
 ('$pause',@m,'branch-ledger-daily',@zone,'daily@08:07',3,@past,0);
INSERT v2.PreviewReportScheduleCities(ScheduleId,CityId) VALUES('$denied','$remote');
"@
$initial=Api $m $path 200 @{action='list'}
if($initial.schedule -or !$initial.autoExecution){throw 'Initial auto mode state or scope mismatch'}
$save=Api $m $path 200 @{action='save';time='08:40';enabled=$true}
$id=[guid]$save.id
if(!$id -or !$save.autoExecution){throw 'No automatic schedule'}
$null=Sql "INSERT v2.PreviewReportScheduleCities(ScheduleId,CityId) SELECT '$pause',CityId FROM v2.PreviewReportScheduleCities WHERE ScheduleId='$id'; IF @@ROWCOUNT<>1 THROW 51561,'Missing exact paused schedule binding',1; UPDATE v2.GrowthScheduledReports SET NextRunUtc=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE Id='$id'; IF @@ROWCOUNT<>1 THROW 51561,'Missing due schedule',1;"
# No UI or HTTP trigger for execution. Wait for the worker within its own bounded tick interval.
for($i=0;$i -lt 20;$i++){
 if(@(Sql "SELECT COUNT(*) FROM v2.ScheduledReportRuns WHERE ScheduleId='$id';")[0] -eq '1'){break}
 Start-Sleep -Milliseconds 400
}
# Keep the paused control city-bound across a further worker tick to verify the pause independently.
Start-Sleep -Milliseconds 4300
$decision=Sql "SELECT CONVERT(varchar(20),SUM(CASE WHEN ScheduleId='$id' THEN 1 ELSE 0 END))+'|'+CONVERT(varchar(20),SUM(CASE WHEN ScheduleId IN ('$denied','$legacy','$pause') THEN 1 ELSE 0 END))+'|'+CONVERT(varchar(20),SUM(CASE WHEN NotificationQueued=1 THEN 1 ELSE 0 END)) FROM v2.ScheduledReportRuns;"
if(@($decision)[0] -ne '1|0|0'){throw "Unexpected exact-once/scope or notice counts: $decision"}
$null=Sql "DELETE FROM v2.PreviewReportScheduleCities WHERE ScheduleId='$pause';"
$state=Api $m $path 200 @{action='list'}
if(@($state.runs).Count -ne 1 -or $state.runs[0].branchCount -lt 2){throw 'Automatic worker did not create an expected report'}
$run=[guid]$state.runs[0].id
if([datetimeoffset]$state.schedule.nextRunUtc -le [datetimeoffset]::UtcNow){throw 'Next run did not advance beyond now'}
$a=Invoke-WebRequest "$path/file/$run" -WebSession $m -SkipHttpErrorCheck
if($a.StatusCode -ne 200 -or ((!$a.Content) -or $a.Headers.'Content-Disposition' -notmatch 'attachment')){throw 'Own private workbook unavailable'}
Start-Sleep -Milliseconds 4300
$counts=Sql "SELECT CONVERT(varchar(20),SUM(CASE WHEN ScheduleId='$id' THEN 1 ELSE 0 END))+'|'+CONVERT(varchar(20),SUM(CASE WHEN ScheduleId IN ('$denied','$legacy','$pause') THEN 1 ELSE 0 END))+'|'+CONVERT(varchar(20),SUM(CASE WHEN NotificationQueued=1 THEN 1 ELSE 0 END)) FROM v2.ScheduledReportRuns;"
if(@($counts)[0] -ne '1|0|0'){throw "Unexpected exact-once/scope or notice counts: $counts"}
'PASS automatic tick (no manual run request): one due report in authorized city, no report for unbound or unauthorized city sharing time zone, no paused report, no second run on later tick, private XLSX and no notice.'
