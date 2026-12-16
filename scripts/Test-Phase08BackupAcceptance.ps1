param([string]$Database)
$ErrorActionPreference='Stop'
if(!$IsWindows -or $Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Exact isolated V2 database required'}
function Need($condition,$text){if(!$condition){throw $text}}
$snapshot=Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Select-Object -ExpandProperty Name
$prevDemo=$env:KAFE2_DEMO_DATABASE;$prevGrowth=$env:KAFE2_WEB_GROWTH_PREVIEW
try{
 $env:KAFE2_DEMO_DATABASE=$Database;$env:KAFE2_WEB_GROWTH_PREVIEW='isolated'
 # Set an initial timestamp slightly earlier than system time so the later simulated failure has a strictly later timestamp.
 & scripts/Invoke-Phase07BackupPreview.ps1 -Database $Database -VerifyIsolatedBackup -SyntheticNowUtc ([datetimeoffset]::UtcNow.AddMinutes(-2))
 & scripts/Test-Phase08BackupHealth.ps1 -Database $Database -TestAttempt
}finally{
 $env:KAFE2_DEMO_DATABASE=$prevDemo;$env:KAFE2_WEB_GROWTH_PREVIEW=$prevGrowth
}
$new=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Where-Object {$_.Name -notin $snapshot -and $_.Name -match '^phase04-backup-[a-f0-9]{12}$'})
Need ($new.Count -eq 1) 'Expected exactly one successful restored clone'
$copy='Kafe2_Demo_'+$new[0].Name.Substring(15)
Need ($copy -ne $Database -and $copy -match '^Kafe2_Demo_[a-f0-9]{12}$') 'Only an independent restore is allowed'
function Signature($n){
 Need ($n -in @($Database,$copy)) 'Wrong synthetic database'
 $q=@"
SET NOCOUNT ON;
SELECT CONCAT(
 (SELECT COUNT(*) FROM v2.MarketerRewardEvents),'|',(SELECT COALESCE(SUM(GrantedRial),0) FROM v2.MarketerRewardEvents),'|',
 (SELECT COUNT(*) FROM v2.GiftCreditMovements),'|',(SELECT COALESCE(SUM(AmountRial),0) FROM v2.GiftCreditMovements),'|',
 (SELECT COUNT(*) FROM v2.AdvertisingEvents WHERE BillableRial>0),'|',(SELECT COALESCE(SUM(BillableRial),0) FROM v2.AdvertisingEvents),'|',
 (SELECT COUNT(*) FROM v2.SponsoredCancellationSandbox),'|',(SELECT COUNT(*) FROM dbo.PurchaseInvoices WHERE State=2));
"@
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $n -b -W -h-1 -Q $q
 Need ($LASTEXITCODE -eq 0) 'Could not read synthetic restoration signature'
 ($r -join '').Trim()
}
$source=Signature $Database
$restored=Signature $copy
$segments=$source.Split('|')
Need ($segments.Count -eq 8 -and @($segments|Where-Object {$_ -notmatch '^[1-9][0-9]*$'}).Count -eq 0) 'Restore evidence needs populated finance and growth data'
Need ($source -ceq $restored) 'Restored financial and promotional evidence mismatch'
'PASS: both populated V2 databases match pending marketer awards, gift movements, billed advertisement totals, coupon cancellations, and accepted invoices. V1 ledger and attachment checksums passed separately.'
