
param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '\AKafe2_Demo_[a-f0-9]{12}\z' -or $Database -cne $env:KAFE2_WEB_SANDBOX){throw 'Only current isolated preview DB is allowed'}
$base='http://127.0.0.1:5202';$ops="$base/api/discovery/ops";$path="$ops/growth-v2/report-schedule"
function Api($session,$url,$code,$body,$origin=$base){
 $r=Invoke-WebRequest $url -Method Post -WebSession $session -Headers @{Origin=$origin} -ContentType 'application/json' -Body ($body|ConvertTo-Json -Compress -Depth 10) -SkipHttpErrorCheck -TimeoutSec 16
 if($r.StatusCode -ne $code){throw "$url got $($r.StatusCode), expected $code"}
 if($r.Headers.'Content-Type' -match 'json'){return ($r.Content|ConvertFrom-Json)}
 if($r.Content -is [byte[]]){return ,$r.Content}
}
function Login($role){
 $s=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 $null=Api $s "$ops/signin" 200 @{role=$role}
 return $s
}
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$m=Login 'manager';$o=Login 'owner'
$null=Api $anon $path 401 @{action='list'}
$null=Api $m $path 403 @{action='list'} 'http://invalid.local'
$null=Api $o $path 403 @{action='list'}
$null=Api $m $path 403 @{action='list'}
$q=@"
SET NOCOUNT ON;
DECLARE @m uniqueidentifier=(SELECT TOP(1) Id FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%' ORDER BY Id);
DECLARE @r uniqueidentifier=(SELECT TOP(1) RoleId FROM dbo.ScopedRoleAssignments WHERE UserId=@m AND CityId IS NOT NULL AND BranchId IS NULL ORDER BY RoleId);
IF @r IS NULL THROW 51561,'Preview city role missing',1;
IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Reports.Growth') INSERT dbo.Permissions([Key]) VALUES('Reports.Growth');
INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES(@r,'Reports.Growth');
"@
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q $q
if($LASTEXITCODE){throw 'Synthetic manager scope setup failed'}
$null=Api $m $path 409 @{action='list'}
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q "SET NOCOUNT ON;UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%') WHERE Feature=13;"
if($LASTEXITCODE){throw 'Synthetic report toggle failed'}
$initial=Api $m $path 200 @{action='list'}
if($initial.schedule -or $initial.runs -or $initial.autoExecution){throw 'Unexpected schedule state'}
$null=Api $m $path 400 @{action='save';time='25:00';enabled=$true}
$save=Api $m $path 200 @{action='save';time='22:40';enabled=$true}
$target=$save.nextRunUtc;$id=$save.id
if(!$target -or !$id -or $save.autoExecution){throw 'Next run not set'}
$null=Api $m $path 409 @{action='save';time='22:41';enabled=$true}
$run=Api $m $path 200 @{action='run';id=$id;expected=$target}
if(!$run.runId -or $run.branches -lt 2 -or $run.transmitted -or [DateTimeOffset]$run.nextUtc -le [DateTimeOffset]$target){throw 'Expected simulated file creation and advance'}
$null=Api $m $path 409 @{action='run';id=$id;expected=$target}
$null=Api $o $path 403 @{action='file';run=$run.runId}
$null=Api $m $path 404 @{action='file';run=[Guid]::NewGuid()}
$direct=$path+'/file/'+$run.runId
$auth=Invoke-WebRequest $direct -WebSession $m -SkipHttpErrorCheck
$forbidden=Invoke-WebRequest $direct -WebSession $o -SkipHttpErrorCheck
$unauthorized=Invoke-WebRequest $direct -SkipHttpErrorCheck
if($auth.StatusCode -ne 200 -or $auth.Headers.'Content-Disposition' -notmatch 'attachment.*kafe2-daily-preview\.xlsx' -or
   $forbidden.StatusCode -ne 403 -or $unauthorized.StatusCode -ne 401){throw 'Direct private XLSX response failed'}
$bytes=[byte[]]$auth.Content
$mem=[IO.MemoryStream]::new($bytes);$zip=[IO.Compression.ZipArchive]::new($mem)
try{
 $reader=[IO.StreamReader]::new($zip.GetEntry('xl/worksheets/sheet1.xml').Open())
 try{$xml=$reader.ReadToEnd()}finally{$reader.Dispose()}
 if($xml -notmatch 'rightToLeft="1"' -or ([regex]::Matches($xml,'<row ')).Count -ne ($run.branches+1) -or $xml -match 'CustomerId|PrivateComment'){throw 'Not a bounded Persian private report'}
}finally{$zip.Dispose();$mem.Dispose()}
$state=Api $m $path 200 @{action='list'}
if($state.runs.Count -ne 1 -or $state.runs[0].id -ne $run.runId -or $state.schedule.id -ne $id){throw 'Run was not persisted exactly once'}
# Two cities share a time zone. Insert an unrelated schedule using the same actor,
# then deliberately move the test binding to prove an exact city match is required.
[guid]$id=[guid]::Parse($id)
[guid]$otherCity=[guid]::NewGuid()
[guid]$legacy=[guid]::NewGuid()
$q=@"
SET NOCOUNT ON;
DECLARE @home uniqueidentifier=(SELECT CityId FROM v2.PreviewReportScheduleCities WHERE ScheduleId='$id');
IF @home IS NULL THROW 51561,'Missing durable city binding',1;
INSERT dbo.Cities(Id,Name,TimeZoneId) SELECT '$otherCity',N'Phase 7 check city',TimeZoneId FROM dbo.Cities WHERE Id=@home;
INSERT v2.GrowthScheduledReports(Id,ManagerId,AreaId,ReportKey,TimeZoneId,ScheduleRule,Channel,NextRunUtc,Enabled)
SELECT '$legacy',ManagerId,AreaId,ReportKey,TimeZoneId,ScheduleRule,Channel,NextRunUtc,Enabled FROM v2.GrowthScheduledReports WHERE Id='$id';
"@
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q $q
if($LASTEXITCODE){throw 'Could not seed city identity fixture'}
$stable=Api $m $path 200 @{action='list'}
if($stable.schedule.id -ne $id -or $stable.runs.Count -ne 1){throw 'Legacy unbound schedule affected valid city'}
$null=Api $m $path 404 @{action='run';id=$legacy;expected=$state.schedule.nextRunUtc}
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q "UPDATE v2.PreviewReportScheduleCities SET CityId='$otherCity' WHERE ScheduleId='$id';"
if($LASTEXITCODE){throw 'Could not switch test binding'}
$empty=Api $m $path 200 @{action='list'}
if($empty.schedule -or $empty.runs){throw 'Another city reported as current city'}
$null=Api $m $path 404 @{action='run';id=$id;expected=$state.schedule.nextRunUtc}
$null=Api $m $path 404 @{action='file';run=$run.runId}
$foreignFile=Invoke-WebRequest $direct -WebSession $m -SkipHttpErrorCheck
if($foreignFile.StatusCode -ne 404){throw 'City-mismatched file still downloadable'}
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q "UPDATE v2.PreviewReportScheduleCities SET CityId=(SELECT TOP(1) CityId FROM dbo.ScopedRoleAssignments s JOIN v2.GrowthScheduledReports r ON s.UserId=r.ManagerId WHERE r.Id='$id' AND s.CityId IS NOT NULL AND s.BranchId IS NULL) WHERE ScheduleId='$id';"
if($LASTEXITCODE){throw 'Could not restore isolated binding'}
$restored=Api $m $path 200 @{action='list'}
if($restored.schedule.id -ne $id -or $restored.runs.Count -ne 1){throw 'Original scope not restored'}
'PASS schedule uses a persistent city binding; equal time zones cannot expose another city schedule or file; legacy schedule without a city is not run.'
$null=Api $m $path 200 @{action='save';id=$id;expected=$state.schedule.nextRunUtc;time='22:40';enabled=$false}
$stopped=Api $m $path 200 @{action='list'}
if($stopped.schedule.enabled -or $stopped.schedule.nextRunUtc -or $stopped.autoExecution){throw 'Stop did not persist'}
'PASS scoped private report schedule: auth, origin, role and feature gates; invalid time rejected; exact due run once; persisted RTL XLSX and owner blocked; next date advanced; pause persisted. No report transmitted.'
