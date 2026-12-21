[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 11
$proofs=@(Get-ChildItem artifacts -Directory -Filter 'phase12-install-*'|Where-Object Name -Match '^phase12-install-[a-f0-9]{12}$')
if($proofs.Count -ne 1){throw 'Exactly one V3 install fixture is needed; no existing demo will be used.'}
$source='Kafe2_Demo_'+$proofs[0].Name.Substring('phase12-install-'.Length)
$suffix=[guid]::NewGuid().ToString('N').Substring(0,12)
$name='Kafe2_Demo_'+$suffix
if($name -eq $source){throw 'Dedicated clone required.'}
$restore=(Get-Content scripts/Test-Phase04BackupRestore.ps1 -Raw).Replace('$root=(Split-Path -Parent $PSScriptRoot)','$root=(Get-Location).Path').Replace('$suffix=[guid]::NewGuid().ToString(''N'').Substring(0,12)',('$suffix='''+$suffix+''''))
& ([scriptblock]::Create($restore)) -Source $source *> artifacts/phase12-workers-restore.log
if(!(Get-Content artifacts/phase12-workers-restore.log -Raw).Contains('synthetic LocalDB backup verified and restored to a separate database')){throw 'Worker fixture restore did not verify.'}
$ports=@(5192..5200|Where-Object {-not (Get-NetTCPConnection -LocalPort $_ -State Listen -ErrorAction SilentlyContinue)}|Select-Object -First 2)
if($ports.Count -ne 2){throw 'Two free test ports required. Existing demos have not been stopped.'}
$exe=(Get-Command dotnet -CommandType Application).Source
$bundle=(Resolve-Path artifacts/V3/web).Path
$workers=@()
$previousName=$env:KAFE2_WEB_SANDBOX
$previousReport=$env:KAFE2_WEB_REPORT_WORKER
function Start-TestWorker([int]$port){
    $start=[Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.WorkingDirectory=$bundle
    $start.ArgumentList.Add((Join-Path $bundle 'Kafe2.Web.dll'))
    foreach($key in @($start.EnvironmentVariables.Keys)){
        if($key -match '^(KAFE2_|ConnectionStrings__|ASPNETCORE_|DOTNET_)'){$start.EnvironmentVariables.Remove([string]$key)}
    }
    $start.EnvironmentVariables['KAFE2_WEB_SANDBOX']=$name
    $start.EnvironmentVariables['KAFE2_WEB_PREVIEW_PORT']=[string]$port
    $start.EnvironmentVariables['KAFE2_WEB_GROWTH_PREVIEW']='isolated'
    $start.EnvironmentVariables['KAFE2_WEB_REPORT_WORKER']='isolated'
    $start.EnvironmentVariables['Logging__LogLevel__Default']='Warning'
    [Diagnostics.Process]::Start($start)
}
try{
    foreach($port in $ports){$workers+=Start-TestWorker $port}
    for($i=0;$i -lt 100;$i++){
        if(@($workers|Where-Object HasExited).Count){throw 'Isolated worker exited early.'}
        $owned=0
        for($n=0;$n -lt 2;$n++){
            $l=Get-NetTCPConnection -LocalPort $ports[$n] -State Listen -ErrorAction SilentlyContinue|Where-Object {$_.LocalAddress -eq '127.0.0.1' -and $_.OwningProcess -eq $workers[$n].Id}
            if($l){$owned++}
        }
        if($owned -eq 2){break}
        Start-Sleep -Milliseconds 150
    }
    if($owned -ne 2){throw 'Both literal loopback listener owners must be verified.'}
    function SqlFixture([string]$q){
        $r=& sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $name -b -W -h-1 -l 8 -Q ("SET NOCOUNT ON; "+$q)
        if($LASTEXITCODE){throw 'Isolated worker fixture SQL failed.'}
        @($r|Where-Object {$_.Trim()})
    }
    $sessions=@{}
    $actors=@{}
    $managerRows="SELECT CONVERT(varchar(36),Id) FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%';"
    foreach($port in $ports){
        $prior=@(SqlFixture $managerRows)
        $base="http://127.0.0.1:$port"
        $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
        $signin=Invoke-WebRequest "$base/api/discovery/ops/signin" -Method Post -WebSession $session -Headers @{Origin=$base} -ContentType 'application/json' -Body '{"role":"Manager"}' -SkipHttpErrorCheck -TimeoutSec 10
        if($signin.StatusCode -ne 200){throw "Dedicated management sign-in failed: $($signin.StatusCode)."}
        $sessions[$port]=$session
        $added=@(SqlFixture $managerRows | Where-Object {$_ -notin $prior})
        if($added.Count -ne 1 -or $added[0] -notmatch '^[0-9a-fA-F-]{36}$'){throw 'Cannot prove which new synthetic actor owns this session.'}
        $actors[$port]=[Guid]$added[0]
    }
    $first=$actors[$ports[0]]
    $second=$actors[$ports[1]]
    if($first -eq $second){throw 'Distinct manager fixture actors required.'}
    $null=SqlFixture "IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Reports.Growth') INSERT dbo.Permissions([Key]) VALUES('Reports.Growth'); INSERT dbo.RolePermissions(RoleId,PermissionKey) SELECT a.RoleId,'Reports.Growth' FROM dbo.ScopedRoleAssignments a WHERE a.UserId='$second' AND a.CityId IS NOT NULL AND a.BranchId IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.RolePermissions p WHERE p.RoleId=a.RoleId AND p.PermissionKey='Reports.Growth'); IF @@ROWCOUNT<>1 THROW 51000,'Wrong synthetic grant count',1;"
    $env:KAFE2_WEB_SANDBOX=$name
    $env:KAFE2_WEB_REPORT_WORKER='isolated'
    $test=(Get-Content scripts/Test-Phase07AutomaticReportWorker.ps1 -Raw).Replace('http://127.0.0.1:5202',("http://127.0.0.1:"+$ports[0]))
    $selector="(SELECT TOP(1) Id FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%' ORDER BY Id)"
    if(!$test.Contains($selector)){throw 'Report runner selection has changed; verify fixture binding.'}
    $test=$test.Replace($selector,("CONVERT(uniqueidentifier,'"+$first+"')"))
    $branchScope=@(SqlFixture "SELECT COUNT(*) FROM dbo.Branches b WHERE EXISTS (SELECT 1 FROM dbo.ScopedRoleAssignments g WHERE g.UserId='$first' AND g.CityId=b.CityId AND g.BranchId IS NULL);")
    if($branchScope.Count -ne 1 -or $branchScope[0] -notmatch '^[1-9][0-9]*$'){throw 'Expected true branch scope for the exact manager.'}
    if(!$test.Contains('$state.runs[0].branchCount -lt 2')){throw 'Expected historical branch threshold not found.'}
    $test=$test.Replace('$state.runs[0].branchCount -lt 2',('$state.runs[0].branchCount -ne '+[string][int]$branchScope[0]))
    & ([scriptblock]::Create($test)) -Database $name
    foreach($port in $ports){
        $base="http://127.0.0.1:$port"
        $list=Invoke-WebRequest "$base/api/discovery/ops/growth-v2/report-schedule" -Method Post -WebSession $sessions[$port] -Headers @{Origin=$base} -ContentType 'application/json' -Body '{"action":"list"}' -SkipHttpErrorCheck -TimeoutSec 10
        if($list.StatusCode -ne 200){throw "Dedicated management report route failed: $($list.StatusCode)."}
        $data=$list.Content|ConvertFrom-Json
        if(!$data.autoExecution){throw 'Dedicated worker flag was not active.'}
        if($port -eq $ports[0] -and @($data.runs).Count -ne 1){throw 'Originating manager did not see exactly one report.'}
        if($port -eq $ports[1] -and @($data.runs).Count -ne 0){throw 'Independent manager must not see the first manager report.'}
    }
    'PASS Phase 12: two independent packaged app processes and manager sessions on two literal loopback ports; automatic scheduling was enabled in both and one due report was recorded exactly once.'
} finally {
    $env:KAFE2_WEB_SANDBOX=$previousName
    $env:KAFE2_WEB_REPORT_WORKER=$previousReport
    foreach($p in $workers){if(!$p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
}

