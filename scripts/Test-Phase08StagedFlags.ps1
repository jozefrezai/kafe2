param([string]$Database,[guid]$CityOne,[guid]$CityTwo,$Cases)
$ErrorActionPreference='Stop'
if(!$IsWindows -or $Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Exact isolated V2 database required'}
if($CityOne -eq $CityTwo -or @($Cases).Count -ne 2){throw 'Two demo cities and paid cases required'}
$base='http://127.0.0.1:5202'
function Need($ok,$msg){if(!$ok){throw $msg}}
function Sql($q){
 $lines=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -W -h-1 -b -Q ("SET NOCOUNT ON; " + $q)
 if($LASTEXITCODE -ne 0){throw ('Fixture SQL failed: '+($lines -join ' '))}
 ($lines -join '').Trim()
}
function Money(){
 Sql @"
SELECT CONCAT((SELECT COUNT_BIG(*) FROM dbo.Purchases),'|',(SELECT COUNT_BIG(*) FROM dbo.LedgerDocuments),'|',
 (SELECT COUNT_BIG(*) FROM dbo.LedgerEntries),'|',(SELECT COALESCE(SUM(CONVERT(decimal(38,0),CASE WHEN Side=1 THEN AmountRial ELSE -AmountRial END)),0) FROM dbo.LedgerEntries),'|',
 (SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',STRING_AGG(CONVERT(nvarchar(max),CONCAT(CONVERT(varchar(36),Id),':',NominalRial,':',PayableRial)),N',') WITHIN GROUP (ORDER BY Id)),2) FROM dbo.Purchases));
"@
}
function PriorFlows(){
 foreach($i in 0,1){
  $city=if($i -eq 0){$CityOne}else{$CityTwo}
  $fixture=$Cases[$i]
  $c=(Invoke-RestMethod "$base/api/v1/search?cityId=$city" -TimeoutSec 8).items
  Need (@($c).Count -eq 1 -and $c[0].branchId -eq $fixture.branch) 'Search leaked'
  $u='/api/v1/branches/{0}/availability?offerId={1}&date=2026-12-14&party=2' -f $fixture.branch,$fixture.offer
  $details=Invoke-RestMethod ($base+$u) -TimeoutSec 8
  Need (@($details.slots).Count -gt 3) 'Prior capacity browse broken'
  $replay=Invoke-RestMethod -Uri "$base/api/discovery/preview/receipt" -WebSession $fixture.session -ContentType 'application/json' -Method Post -Headers @{Origin=$base} -Body (@{attemptId=$fixture.attempt;simulation='ok'}|ConvertTo-Json -Compress) -TimeoutSec 8
  Need ($replay.sample -and $replay.confirmed -and $replay.bookingId -eq $fixture.booking -and $replay.amountRial -eq $fixture.rial) 'Prior financial receipt was changed by an enabled growth module'
 }
}
Need ((Sql 'SELECT COUNT(*) FROM v2.FeatureActivations WHERE Enabled=0;') -eq '14') 'All fourteen flags must start disabled'
$before=Money
PriorFlows
foreach($flag in 1..14){
 try{
   Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=$flag; IF @@ROWCOUNT<>1 THROW 51000,'Fixture feature missing',1;"|Out-Null
   Need ((Sql 'SELECT COUNT(*) FROM v2.FeatureActivations WHERE Enabled=1;') -eq '1') 'Only one feature may be active'
   PriorFlows
   Need ((Money) -ceq $before) 'Toggling changed V1 ledger and prices'
 }finally{Sql "UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=$flag;"|Out-Null}
}
PriorFlows
Need ((Money) -ceq $before -and (Sql 'SELECT COUNT(*) FROM v2.FeatureActivations WHERE Enabled=0;') -eq '14') 'Phased run did not return to baseline'
'PASS: baseline off, 14 sequential single-module configurations and final off; both sample cities retained V1 search, available seats, matching replayed payment and exact core financial fingerprint. No providers or report workers activated.'
