param([switch]$OperationalDraftOnly)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 9
$b=Get-Content artifacts/V3-web-baseline.json -Raw | ConvertFrom-Json
$demo=Get-Content artifacts/V2/phase08-demo-running.json -Raw | ConvertFrom-Json
if($b.Fixture -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $b.Fixture -in @($b.Source,$demo.database)){throw 'Only the verified V3 test fixture may be cloned.'}
$before=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*' | ForEach-Object Name)
& ./scripts/Test-Phase04BackupRestore.ps1 -Source $b.Fixture
$new=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*' | Where-Object Name -NotIn $before)
if($new.Count -ne 1 -or $new[0].Name -notmatch '^phase04-backup-([a-f0-9]{12})$'){throw 'Could not identify the unique new test clone.'}
$clone='Kafe2_Demo_'+$Matches[1]
if($clone -in @($b.Fixture,$b.Source,$demo.database)){throw 'Only an independent test clone may be changed.'}
$old=$env:KAFE2_V3_WEB_LOCALDB
try{
 $env:KAFE2_V3_WEB_LOCALDB=$clone
 $build=if($env:KAFE2_CUSTOMER_V3_DEMO -eq '1'){'phase10-customer-build'}else{'phase10-probe-build'}
 $out=Join-Path (Join-Path (Get-Location) 'artifacts') $build
 if($OperationalDraftOnly -and $env:KAFE2_CUSTOMER_V3_DEMO -eq '1'){throw 'Choose one acceptance scenario.'}
 $probeArgs=if($OperationalDraftOnly){@('--','--operational-draft-acceptance')}else{@()}
 dotnet run --project tools/Kafe2.Phase10Probe --artifacts-path $out -c Release -p:NuGetAudit=false @probeArgs
 if($LASTEXITCODE){throw "Phase10 probe failed: $LASTEXITCODE"}
}finally{$env:KAFE2_V3_WEB_LOCALDB=$old}

