[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 10
$project=(Get-Location).Path
$out=Join-Path $project 'artifacts\phase11-role-browser'
[void](New-Item $out -ItemType Directory -Force)
$ports=@(5192,5193,5194,5195,5196,5197,5200)
$port=$ports | Where-Object {-not (Get-NetTCPConnection -LocalPort $_ -State Listen -ErrorAction SilentlyContinue)} | Select-Object -First 1
if(!$port){throw 'No available test port; existing local previews are unchanged.'}
$baseline=Get-Content artifacts/V3-web-baseline.json -Raw|ConvertFrom-Json
$suffix=[guid]::NewGuid().ToString('N').Substring(0,12)
$name="Kafe2_Demo_$suffix"
if($name -in @($baseline.Fixture,$baseline.Source)){throw 'Expected fresh synthetic database name.'}
$copy=(Get-Content ./scripts/Test-Phase04BackupRestore.ps1 -Raw).Replace('$root=(Split-Path -Parent $PSScriptRoot)','$root=(Get-Location).Path').Replace('$suffix=[guid]::NewGuid().ToString(''N'').Substring(0,12)',('$suffix='''+$suffix+''''))
& ([scriptblock]::Create($copy)) -Source $baseline.Fixture *> (Join-Path $out 'restore.log')
$restore=Get-Content (Join-Path $out 'restore.log') -Raw
if(!$restore.Contains('synthetic LocalDB backup verified and restored to a separate database')){throw 'Synthetic restore did not verify.'}
& dotnet build src/Kafe2.Web/Kafe2.Web.csproj --artifacts-path (Join-Path $out 'build') -c Release -p:NuGetAudit=false *> (Join-Path $out 'build.log')
if($LASTEXITCODE){Get-Content (Join-Path $out 'build.log') -Tail 30;exit 1}
$start=[Diagnostics.ProcessStartInfo]::new((Get-Command dotnet -CommandType Application).Source)
$start.UseShellExecute=$false
$start.CreateNoWindow=$true
$start.WorkingDirectory=Join-Path $project 'src\Kafe2.Web'
$start.ArgumentList.Add((Join-Path $out 'build\bin\Kafe2.Web\release\Kafe2.Web.dll'))
foreach($key in @($start.EnvironmentVariables.Keys)){if($key -match '^(KAFE2_|ConnectionStrings__|ASPNETCORE_|DOTNET_)'){$start.EnvironmentVariables.Remove([string]$key)}}
$start.EnvironmentVariables['KAFE2_WEB_SANDBOX']=$name
$start.EnvironmentVariables['KAFE2_WEB_PREVIEW_PORT']=[string]$port
$start.EnvironmentVariables['Logging__LogLevel__Default']='Warning'
$start.EnvironmentVariables['ASPNETCORE_ENVIRONMENT']='Development'
$start.RedirectStandardOutput=$true
$start.RedirectStandardError=$true
$process=[Diagnostics.Process]::Start($start)
$process.BeginOutputReadLine();$process.BeginErrorReadLine()
try {
    for($i=0;$i -lt 100;$i++){
        if($process.HasExited){throw "Isolated site exited ($($process.ExitCode))."}
        $listener=Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue | Where-Object {$_.LocalAddress -eq '127.0.0.1' -and $_.OwningProcess -eq $process.Id}
        if($listener){break}
        Start-Sleep -Milliseconds 150
    }
    if(!$listener){throw 'Local isolated listener ownership not confirmed.'}
    if($name -cnotmatch '^Kafe2_Demo_[a-f0-9]{12}$'){throw 'SQL accounting assertion requires disposable synthetic database.'}
    function CheckoutCounts {
        $raw=& sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $name -b -h-1 -W -s ',' -Q "SET NOCOUNT ON; SELECT (SELECT COUNT(*) FROM dbo.Bookings), (SELECT COUNT(*) FROM dbo.Purchases), (SELECT COUNT(*) FROM dbo.LedgerDocuments WHERE EventKey LIKE 'checkout:initial:%');"
        if($LASTEXITCODE -ne 0 -or ($raw -join '').Trim() -notmatch '^([0-9]+),([0-9]+),([0-9]+)$'){throw 'Could not read isolated checkout counts.'}
        @([int]$Matches[1],[int]$Matches[2],[int]$Matches[3])
    }
    $before=CheckoutCounts
    & node tools/Test-Phase11RoleBrowser.cjs "http://127.0.0.1:$port" *> (Join-Path $out 'role-browser.log')
    $code=$LASTEXITCODE
    Get-Content (Join-Path $out 'role-browser.log')
    if($code){exit $code}
    $after=CheckoutCounts
    if((0..2 | Where-Object {$after[$_]-$before[$_] -ne 1}).Count -ne 0){throw 'Duplicate or missing booking, purchase, or initial ledger document.'}
    'PASS: isolated SQL shows exactly one additional booking, purchase, and initial ledger document after both browser returns.' | Tee-Object -FilePath (Join-Path $out 'role-browser.log') -Append
} finally {
    if(!$process.HasExited){$process.Kill();$process.WaitForExit()}
    $process.Dispose()
}
