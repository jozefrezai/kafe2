[CmdletBinding()]
param([ValidateSet(0,390,1366)][int]$Journey=0,[ValidatePattern('^(web|web-r[0-9]{1,3})$')][string]$Candidate='web',[switch]$Settle)
$ErrorActionPreference='Stop'
if($Settle -and (!$Journey -or $Candidate -ne 'web')){throw 'Settlement witness requires the exact final local package and a viewport.'}
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 11
$project=(Get-Location).Path
$out=Join-Path $project 'artifacts\phase12-connectivity'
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
$bundle=(Resolve-Path -LiteralPath ("artifacts/V3/"+$Candidate)).Path
$start=[Diagnostics.ProcessStartInfo]::new((Get-Command dotnet -CommandType Application).Source)
$start.UseShellExecute=$false
$start.CreateNoWindow=$true
$start.WorkingDirectory=$bundle
$start.ArgumentList.Add((Join-Path $bundle 'Kafe2.Web.dll'))
foreach($key in @($start.EnvironmentVariables.Keys)){if($key -match '^(KAFE2_|ConnectionStrings__|ASPNETCORE_|DOTNET_)'){$start.EnvironmentVariables.Remove([string]$key)}}
$start.EnvironmentVariables['KAFE2_WEB_SANDBOX']=$name
if($Journey){$start.EnvironmentVariables['KAFE2_WEB_GROWTH_PREVIEW']='isolated'}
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
    $scenario=if($Settle){'settlement'}else{'dispute'}
    & node tools/Test-Phase12BrowserConnectivity.cjs "http://127.0.0.1:$port" $Journey $scenario *> (Join-Path $out 'role-browser.log')
    $code=$LASTEXITCODE
    $lines=Get-Content (Join-Path $out 'role-browser.log')
    $lines | Where-Object {$_ -notlike 'SETTLEMENT_FIXTURE *'}
    if($code){exit $code}
    $after=CheckoutCounts
    if((0..2 | Where-Object {$after[$_]-$before[$_] -ne 1}).Count -ne 0){throw 'Duplicate or missing booking, purchase, or initial ledger document.'}
    if($Settle){
        $matchesFound=@($lines | Where-Object {$_ -cmatch '^SETTLEMENT_FIXTURE [0-9a-f-]{36}$'})
        if($matchesFound.Count -ne 1){throw 'Missing unique browser invoice witness.'}
        $trigger=Resolve-Path -LiteralPath 'artifacts/phase12-payout-build/bin/Kafe2.SandboxTrigger/release/Kafe2.SandboxTrigger.dll'
        $saved=$env:KAFE2_TRIGGER_DATABASE
        try {
            $env:KAFE2_TRIGGER_DATABASE=$name
            $witness=& dotnet $trigger --phase12-payout ($matchesFound[0].Split(' ')[1])
            $triggerExit=$LASTEXITCODE
            $witness | Where-Object {$_ -notlike 'SYNTHETIC_SETTLEMENT *'}
            if($triggerExit){throw "Isolated payout witness failed ($triggerExit)."}
        } finally { $env:KAFE2_TRIGGER_DATABASE=$saved }
    }
    'PASS: isolated SQL shows exactly one additional booking, purchase, and initial ledger document after both browser returns.' | Tee-Object -FilePath (Join-Path $out 'role-browser.log') -Append
} finally {
    if(!$process.HasExited){$process.Kill();$process.WaitForExit()}
    $process.Dispose()
}

