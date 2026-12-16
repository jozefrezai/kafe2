param([Parameter(Mandatory)][ValidatePattern('^Kafe2_Demo_[a-f0-9]{12}$')][string]$Source)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& scripts/Confirm-PhaseGate.ps1 -Phase 8
$fixture=Get-Content 'artifacts/V2/phase08-demo-running.json' -Raw|ConvertFrom-Json
if($Source -eq $fixture.database){throw 'Do not touch the live local demo fixture'}
$prior=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Select-Object -ExpandProperty Name)
& scripts/Test-Phase04BackupRestore.ps1 -Source $Source
$delta=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Where-Object {$_.Name -notin $prior -and $_.Name -match '^phase04-backup-[a-f0-9]{12}$'})
if($delta.Count -ne 1){throw 'Exactly one independent clone is required'}
$target='Kafe2_Demo_'+$delta[0].Name.Substring(15)
if($target -eq $Source -or $target -eq $fixture.database -or $target -notmatch '^Kafe2_Demo_[a-f0-9]{12}$'){throw 'Invalid independent work scope'}
function ReadSql($db,$q){
 if($db -notin @($Source,$target)){throw 'Only dedicated acceptance fixtures are allowed'}
 $v=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $db -b -W -h-1 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw ('Fixture SQL check failed: '+($v -join ' '))}
 ($v -join '').Trim()
}
$amounts=@"
SELECT CONCAT(
 (SELECT COUNT(*) FROM dbo.Purchases),'|',(SELECT COUNT(*) FROM dbo.Bookings WHERE State=2),'|',
 (SELECT COUNT(*) FROM dbo.PurchaseInvoices WHERE State=2),'|',
 (SELECT COUNT(*) FROM dbo.LedgerDocuments),'|',(SELECT COUNT(*) FROM dbo.LedgerEntries),'|',
 (SELECT COALESCE(SUM(CASE WHEN e.Side=2 THEN e.AmountRial ELSE -e.AmountRial END),0) FROM dbo.LedgerEntries e JOIN dbo.LedgerAccounts a ON a.Id=e.AccountId WHERE a.Kind=5),'|',
 (SELECT COALESCE(SUM(CASE WHEN e.Side=2 THEN e.AmountRial ELSE -e.AmountRial END),0) FROM dbo.LedgerEntries e JOIN dbo.LedgerAccounts a ON a.Id=e.AccountId WHERE a.Kind=3),'|',
 (SELECT COUNT(*) FROM v2.GiftCredits),'|',(SELECT COALESCE(SUM(IssuedRial),0) FROM v2.GiftCredits),'|',
 (SELECT COUNT(*) FROM v2.CouponCampaigns),'|',(SELECT COUNT(*) FROM v2.MarketerRewardEvents));
"@
$original=ReadSql $Source $amounts
$r=$original -split '\|'
if($r.Count -ne 11 -or @($r|Where-Object {$_ -notmatch '^[1-9][0-9]*$'}).Count){throw "Incomplete financial baseline: $original"}
if((ReadSql $target $amounts) -cne $original){throw 'Independent clone totals mismatch'}
ReadSql $target "SET XACT_ABORT ON; BEGIN TRAN; UPDATE dbo.Businesses SET Type=2 WHERE Id=(SELECT TOP(1) b.BusinessId FROM dbo.Branches b JOIN dbo.Cities c ON c.Id=b.CityId WHERE c.Name='Synthetic City Two' ORDER BY b.Id); IF @@ROWCOUNT<>1 THROW 51000,'Sample restaurant fixture not unique',1; COMMIT;"|Out-Null
if((ReadSql $target 'SELECT CONCAT((SELECT COUNT(*) FROM dbo.Businesses WHERE Type=1),''|'',(SELECT COUNT(*) FROM dbo.Businesses WHERE Type=2));') -ne '1|1'){throw 'Require one fictional cafe and restaurant'}
if((ReadSql $target $amounts) -cne $original -or (ReadSql $Source $amounts) -cne $original){throw 'Baseline amounts changed'}
$manifest=[ordered]@{Version=1;Fixture=$target;Source=$Source;RunUtc=[datetimeoffset]::UtcNow.ToString('o');Fingerprint=$original;Cafe=1;Restaurant=1;NativeMobile='Deferred'}
$manifest|ConvertTo-Json|Set-Content artifacts/V3-web-baseline.json -Encoding utf8
"Orders=$($r[0]); active=$($r[1]); acceptedInvoices=$($r[2]); documents=$($r[3]); ledgerLines=$($r[4]); branchPayableRial=$($r[5]); customerWalletRial=$($r[6]); giftCount=$($r[7]); giftIssuedRial=$($r[8]); couponPrograms=$($r[9]); marketerAwards=$($r[10])."
'PASS starting baseline: copied populated V2, retained exact financial totals in both samples, created restaurant classification only in the isolated V3 fixture. V3 migrations not applied; local demo untouched.'
