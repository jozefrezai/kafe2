[CmdletBinding()]
param(
 [Parameter(Mandatory)][ValidatePattern('^Kafe2_Demo_[a-f0-9]{12}$')][string]$Database,
 [DateTimeOffset]$SyntheticNowUtc = [DateTimeOffset]::UtcNow
)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 5
if($SyntheticNowUtc.Offset-ne [TimeSpan]::Zero){throw 'Use UTC for the test clock'}
$metaRoot=Join-Path (Get-Location).Path "artifacts/V2-maintenance/$Database"
[void](New-Item -ItemType Directory -Path $metaRoot -Force)
$marker=Join-Path $metaRoot 'last-verified.json'
if(Test-Path -LiteralPath $marker){
    $previous=Get-Content -LiteralPath $marker -Raw|ConvertFrom-Json
    $last=[DateTimeOffset]$previous.VerifiedUtc
    if($SyntheticNowUtc -lt $last){throw 'Test clock precedes the last successful run'}
    if(($SyntheticNowUtc-$last).TotalHours -lt 24){
       'PASS: no daily backup due yet; the prior verified backup is retained.'
       return
    }
}
$assets=@('branch-report-synthetic.pdf','branch-report-synthetic.xlsx')|ForEach-Object {
  (Resolve-Path -LiteralPath (Join-Path 'artifacts/V2-report-sample' $_)).Path
}
$filesAt=Join-Path $metaRoot ("files-"+[guid]::NewGuid().ToString('N').Substring(0,12)+'.zip')
$base=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Select-Object -ExpandProperty Name)
& ./scripts/Test-Phase04BackupRestore.ps1 -Source $Database
$delta=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Where-Object {$_.Name -notin $base -and $_.Name -match '^phase04-backup-[a-f0-9]{12}$'})
if($delta.Count -ne 1){throw 'Expected one restored clone'}
$restore='Kafe2_Demo_'+$delta[0].Name.Substring(15)
if($restore -eq $Database -or $restore -notmatch '^Kafe2_Demo_[a-f0-9]{12}$'){throw 'Unverified restore target'}
function Row-Signature([string]$db) {
    if($db -notin @($Database,$restore)){throw 'Only the disposable source and clone are permitted'}
    $q=@'
SET NOCOUNT ON;
SELECT CONCAT((SELECT COUNT_BIG(*) FROM v2.GiftCredits),'|',(SELECT COUNT_BIG(*) FROM v2.GrowthDeliveries),'|',
 (SELECT COUNT_BIG(*) FROM v2.GrowthSupportThreads),'|',(SELECT COUNT_BIG(*) FROM v2.CouponReservations),'|',
 (SELECT COUNT_BIG(*) FROM v2.GrowthRiskObservations),'|',(SELECT COUNT_BIG(*) FROM v2.DailyBranchActivity));
'@
    $result=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $db -b -W -h -1 -l 8 -Q $q
    if($LASTEXITCODE -ne 0){throw 'V2 restore signature could not be read'}
    ($result -join '').Trim()
}
$source=(Row-Signature $Database)
if($source -ne (Row-Signature $restore) -or $source -notmatch '^\d+\|\d+\|\d+\|\d+\|\d+\|\d+$'){throw 'V2 restore counts mismatch'}
Compress-Archive -LiteralPath $assets -DestinationPath $filesAt -CompressionLevel Optimal
$bin=[IO.Compression.ZipFile]::OpenRead($filesAt)
try {
 foreach($file in $assets){
   $record=$bin.GetEntry((Split-Path -Leaf $file))
   if(!$record){throw 'Attachment absent from backup'}
   $stream=$record.Open()
   try {
      if((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $file).Hash){throw 'Attachment checksum does not match'}
   } finally {$stream.Dispose()}
 }
} finally {$bin.Dispose()}
[ordered]@{
  VerifiedUtc=$SyntheticNowUtc.ToString('o')
  RestoreCounts=$source
  BackupDigest=(Get-FileHash (Join-Path $delta[0].FullName 'synthetic.bak')).Hash
  FileArchiveDigest=(Get-FileHash -LiteralPath $filesAt).Hash
  ReviewRetentionAfterUtc=$SyntheticNowUtc.AddDays(30).ToString('o')
} | ConvertTo-Json | Set-Content -LiteralPath $marker -Encoding utf8
"PASS: synthetic V2 database and two report files backed up, checked in an independent restored clone, no primary data touched."
"Transaction-log backup was not requested/executed in LocalDB. A 30-day retention review was recorded; this probe never deletes backups."
