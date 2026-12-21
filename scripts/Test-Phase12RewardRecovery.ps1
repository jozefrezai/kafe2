$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 11
$b=Get-Content artifacts/V3-web-baseline.json -Raw | ConvertFrom-Json
$demo=Get-Content artifacts/V2/phase08-demo-running.json -Raw | ConvertFrom-Json
if($b.Fixture -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $b.Fixture -in @($b.Source,$demo.database)){throw 'Only the verified V3 test fixture may be cloned.'}
function Copy-Fixture($source) {
 $before=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*' | ForEach-Object Name)
 $proof=@(& ./scripts/Test-Phase04BackupRestore.ps1 -Source $source)
 $proof | ForEach-Object {Write-Host $_}
 $new=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*' | Where-Object Name -NotIn $before)
 if($new.Count -ne 1 -or $new[0].Name -notmatch '^phase04-backup-([a-f0-9]{12})$'){throw 'Could not identify unique restore.'}
 $clone='Kafe2_Demo_'+$Matches[1]
 if($clone -in @($b.Fixture,$b.Source,$demo.database,$source)){throw 'Only a fresh test clone may be changed.'}
 return $clone
}
function Run-Probe($clone,$mode){
 $env:KAFE2_V3_WEB_LOCALDB=$clone
 $out=@(dotnet run --project tools/Kafe2.Phase12WaitProbe --artifacts-path artifacts/phase12-reward-build -c Release -p:NuGetAudit=false -- $clone $mode)
 $exit=$LASTEXITCODE
 $out | ForEach-Object {Write-Host $_}
 if($exit -ne 0){throw "Reward proof failed: $exit"}
 $fp=@($out | Where-Object {$_ -like 'FINGERPRINT|*'})
 if($fp.Count -ne 1){throw 'Missing reward fingerprint'}
 return $fp[0]
}
$old=$env:KAFE2_V3_WEB_LOCALDB
try{
 $source=Copy-Fixture $b.Fixture
 $before=Run-Probe $source '--reward'
 $restored=Copy-Fixture $source
 $after=Run-Probe $restored '--restore-proof'
 if($before -cne $after){throw 'Reward fingerprint changed in independent restore.'}
 'PASS: source and independent restored reward balances and immutable IDs match after repeat operations.'
 'CHECKPOINT: P12 step 14 verified'
}finally{$env:KAFE2_V3_WEB_LOCALDB=$old}

