[CmdletBinding()]
param([string]$BaselineEvidence='docs/Reports/Evidence/phase04-final-regression.txt')
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 4
$l=Get-Content -LiteralPath $BaselineEvidence|Where-Object {$_ -match '^Test database: Kafe2_Test_Phase01_[a-f0-9]{12}$'}
if(@($l).Count -ne 1){throw 'Fresh V1 test database not identified'}
$source=$l.Substring(15)
$original=(& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $source)-join ';'
$before=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Select-Object -ExpandProperty Name)
& ./scripts/Test-Phase04BackupRestore.ps1 -Source $source
$delta=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Where-Object {$_.Name -notin $before -and $_.Name -match '^phase04-backup-[a-f0-9]{12}$'})
if($delta.Count -ne 1){throw 'Expected one new restore workspace'}
$target='Kafe2_Demo_'+$delta[0].Name.Substring(15)
if($target -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $target -eq $source){throw 'Fresh clone target not proven'}
if(((& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $target)-join ';') -ne $original){throw 'Restore does not preserve V1'}
$old=$env:KAFE2_V2_LOCALDB
$env:KAFE2_V2_LOCALDB=$target
try {
  function Migrate($to){
    $opts=@('tool','run','dotnet-ef','database','update')
    if($to){$opts+=$to}
    $opts+=@('--project','src/Kafe2.Infrastructure','--startup-project','src/Kafe2.Infrastructure','--context','KafeGrowthDbContext')
    & dotnet @opts
    if($LASTEXITCODE -ne 0){throw 'V2 migration command failed'}
  }
  function Query($q){
    $results=sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $target -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$q)
    if($LASTEXITCODE -ne 0){throw 'V2 flag validation failed'}
    ($results -join '').Trim()
  }
  function SafeFlags(){
    if((Query 'SELECT CONCAT(COUNT_BIG(*),''|'',SUM(CONVERT(int,Enabled)),''|'',SUM(CASE WHEN Feature=3 AND Enabled=0 THEN 1 ELSE 0 END)) FROM v2.FeatureActivations;') -ne '14|0|1'){
      throw 'Feature switches must all start off, including birthday'
    }
    if(((& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $target)-join ';') -ne $original){throw 'V1 changed during V2 action'}
  }
  Migrate 'InitialGrowthFlags'
  SafeFlags
  Migrate '0'
  if((Query "SELECT CASE WHEN OBJECT_ID(N'v2.FeatureActivations') IS NULL THEN 0 ELSE 1 END;") -ne '0'){throw 'V2 rollback left feature table'}
  if(((& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $target)-join ';') -ne $original){throw 'V1 changed during V2 rollback'}
  Migrate 'InitialGrowthFlags'
  SafeFlags
  if(((& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $source)-join ';') -ne $original){throw 'Original V1 fixture changed'}
  "PASS: initial isolated V2 schema upgrade, rollback and reapply; 14 independent flags off, birthday off, V1 fingerprints identical before and after."
  "V1 test source $source; working copy $target; no production DB used."
} finally {$env:KAFE2_V2_LOCALDB=$old}

