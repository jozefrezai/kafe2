[CmdletBinding()]
param([string]$Database,[switch]$Funnel,[switch]$KeepFixtureForBrowser)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Only current isolated preview DB is allowed'}
$base='http://127.0.0.1:5202'
$path=$base+'/api/discovery/ops'
function Need($condition,$text){if(!$condition){throw $text}}
function Api($session,$leaf,$status,$body,$origin=$base){
 $p=@{Uri="$path$leaf";Method='Post';WebSession=$session;Headers=@{Origin=$origin};ContentType='application/json';Body=($body|ConvertTo-Json -Compress -Depth 12);SkipHttpErrorCheck=$true;TimeoutSec=10}
 $r=Invoke-WebRequest @p
 Need ($r.StatusCode -eq $status) "POST $leaf -> $($r.StatusCode), expected $status"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
function Login($n){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 Api $session '/signin' 200 @{role=$n}|Out-Null
 $session
}
function Sql([string]$q){
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw 'Synthetic CMS fixture SQL failed'}
 @($r|Where-Object {$_.Trim()})
}

function Owner([int]$alias){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 Api $session '/signin' 200 @{role='owner';alias=$alias}|Out-Null
 $session
}
$a=Owner 1;$b=Owner 2;$manager=Login 'manager'
$ad=Invoke-RestMethod "$path/dashboard" -WebSession $a
$bd=Invoke-RestMethod "$path/dashboard" -WebSession $b
$branch=$ad.branches[0].id;$foreign=$bd.branches[0].id
Need ($branch -and $foreign -and $branch -ne $foreign) 'Two fixture branches required'
$city=[guid]::Parse(@(Sql "SELECT CONVERT(varchar(36),CityId) FROM dbo.Branches WHERE Id='$branch';")[0]).ToString('D')
$place=[guid]::NewGuid().ToString('D');$tariff=[guid]::NewGuid().ToString('D');$code='ad-'+[guid]::NewGuid().ToString('N').Substring(0,8)
$p='/growth-v2/ads'
Api $manager $p 403 @{action='list';branchId=$branch}|Out-Null
Api $b $p 404 @{action='list';branchId=$branch}|Out-Null
Api $a $p 409 @{action='list';branchId=$branch}|Out-Null
try{
 Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1)Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=6; INSERT v2.AdvertisingPlacements(Id,CityId,Code,Enabled) VALUES('$place','$city','$code',1); INSERT v2.AdvertisingTariffs(Id,PlacementId,Billing,Revision,UnitPriceRial,AttributionMinutes,EffectiveFromUtc) VALUES('$tariff','$place',2,1,1000,60,DATEADD(day,-1,SYSUTCDATETIME()));"|Out-Null
 $attr=@{action='preview';branchId=$branch;tariff=$tariff;from=[DateTimeOffset]::UtcNow.AddMinutes(90);until=[DateTimeOffset]::UtcNow.AddDays(8);budgetRial=15000;units=10}
 $bad=$attr.Clone();$bad.budgetRial=5000
 Api $a $p 409 $bad|Out-Null
 $quote=Api $a $p 200 $attr
 Need ($quote.sponsored -and $quote.estimated -eq 10000 -and !$quote.charged) 'Wrong price or ad distinction'
 $attr.action='draft'
 Api $a $p 400 $attr|Out-Null
 $attr.confirmed=$true
 $plan=Api $a $p 200 $attr
 Need ($plan.id -and !$plan.enabled -and !$plan.charged) 'Draft enabled or charged'
 Api $b $p 404 @{action='toggle';branchId=$foreign;flight=$plan.id;confirmed=$true;enable=$true}|Out-Null
 $on=Api $a $p 200 @{action='toggle';branchId=$branch;flight=$plan.id;confirmed=$true;enable=$true}
 Need ($on.enabled -and !$on.spentRial) 'Synthetic activation spent budget'
 $state=Api $a $p 200 @{action='list';branchId=$branch}
 $flight=$state.own|Where-Object id -eq $plan.id
 Need ($flight.sponsored -and !$flight.valid -and !$flight.invalid) 'Plan report missing or fake events included'
 if($Funnel){
  $cash=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
  $discover=$base+'/api/discovery/preview'
  function Customer([string]$rel,$body){
    Invoke-RestMethod -Uri "$discover$rel" -Method POST -WebSession $cash -ContentType 'application/json' -Headers @{Origin=$base} -Body ($body|ConvertTo-Json -Compress) -TimeoutSec 10
  }
  $otp=Customer '/challenge' @{account=1}
  Customer '/signin' @{account=1;challenge=$otp.challenge;code=$otp.sampleCode}|Out-Null
  $catalog=(Invoke-RestMethod "$base/api/discovery" -WebSession $cash).offers|Where-Object branchId -eq $branch|Select-Object -First 1
  $grid=Invoke-RestMethod "$base/api/discovery/branch/$($branch)?offerId=$($catalog.offerId)&party=2" -WebSession $cash
  Need ($grid.preview -and $grid.slots.Count -gt 3) 'Need synthetic slot'
  $order=Customer '/purchase' @{requestId=[guid]::NewGuid();branchId=$branch;offerId=$catalog.offerId;startsUtc=$grid.slots[3].startsUtc;party=2}
  Need $order.sample 'Expected a purely synthetic purchase'
  $booking=[guid]::Parse($order.bookingId).ToString('D')
  $viewTariff=[guid]::NewGuid().ToString('D');$buyTariff=[guid]::NewGuid().ToString('D')
  $adView=[guid]::NewGuid().ToString('D');$adBuy=[guid]::NewGuid().ToString('D')
  $real=[guid]::Parse($plan.id).ToString('D')
  Sql "
    DECLARE @now datetimeoffset=SYSUTCDATETIME(),@sale uniqueidentifier=(SELECT Id FROM dbo.Purchases WHERE BookingId='$booking');
    IF @sale IS NULL THROW 51511,'Missing synthetic order',1;
    INSERT v2.AdvertisingTariffs(Id,PlacementId,Billing,Revision,UnitPriceRial,AttributionMinutes,EffectiveFromUtc)
     VALUES('$viewTariff','$place',3,1,1000,60,DATEADD(day,-1,@now)),('$buyTariff','$place',4,1,1000,60,DATEADD(day,-1,@now));
    INSERT v2.AdvertisingFlights(Id,BranchId,TariffId,StartsUtc,EndsUtc,BudgetRial,SpentRial,Enabled)
     VALUES('$adView','$branch','$viewTariff',@now,DATEADD(day,1,@now),15000,0,0),('$adBuy','$branch','$buyTariff',@now,DATEADD(day,1,@now),15000,0,0);
    INSERT v2.AdvertisingEvents(Id,FlightId,PurchaseId,EventKey,Validation,ValidationReason,BillableRial,SeenUtc)
     VALUES(NEWID(),'$real',NULL,'demo-report-click',2,'internal-validation-accepted',0,@now),
           (NEWID(),'$real',NULL,'demo-report-click-rejected',3,'provider-validation-rejected',0,@now),
           (NEWID(),'$real',NULL,'demo-report-click-pending',1,NULL,0,@now),
           (NEWID(),'$adView',NULL,'demo-report-impression',2,'internal-validation-accepted',0,@now),
           (NEWID(),'$adBuy',NULL,'demo-report-attributed-click',2,'verified-attribution-click',0,@now),
           (NEWID(),'$adBuy',@sale,'demo-report-sale-a',2,'verified-attribution-purchase',0,@now),
           (NEWID(),'$adBuy',@sale,'demo-report-sale-dup',2,'verified-attribution-purchase',0,@now),
           (NEWID(),'$adBuy',@sale,'demo-report-sale-unproved',2,'internal-validation-accepted',0,@now);"|Out-Null
  $rows=(Api $a $p 200 @{action='list';branchId=$branch}).own
  $clicks=$rows|Where-Object id -eq $real
  $views=$rows|Where-Object id -eq $adView
  $sales=$rows|Where-Object id -eq $adBuy
  Need ($clicks.clicks -eq 1 -and $clicks.pending -eq 1 -and $clicks.invalid -eq 1 -and $null -eq $clicks.impressions -and $null -eq $clicks.purchases) 'Click validation or untracked metrics misclassified'
  Need ($views.impressions -eq 1 -and $null -eq $views.clicks) 'Impression was not classified independently'
  Need ($sales.clicks -eq 1 -and $sales.purchases -eq 1 -and !$sales.spentRial) 'Duplicate or unverified order inflated report'
  Need ($null -eq $sales.PSObject.Properties['purchaseId']) 'Private order identity leaked'
  $foreignRows=Api $b $p 200 @{action='list';branchId=$foreign}
  Need (@($foreignRows.own).Count -eq 0) 'Foreign branch report contained events'
  'PASS independent impression/click/purchase aggregates; duplicate synthetic purchase counted once, pending/rejected excluded, no private purchase ID and no billed amount.'
 }
 Api $a $p 200 @{action='toggle';branchId=$branch;flight=$plan.id;enable=$false}|Out-Null
}finally{
 if(!$KeepFixtureForBrowser){Sql 'UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=6;'|Out-Null}
}
'PASS scoped owner uses active tariff and explicit opt-in, budget insufficiency and other owner rejected; sponsored draft and local activation spend nothing.'
