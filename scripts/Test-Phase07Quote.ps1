[CmdletBinding()]
param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Only the current disposable preview DB is allowed'}
$base='http://127.0.0.1:5202'
$path=$base+'/api/discovery/preview'
function Check($condition,$text){if(!$condition){throw $text}}
function Api($session,$method,$leaf,$status,$body,$origin=$base){
 $p=@{Uri="$path$leaf";Method=$method;WebSession=$session;Headers=@{Origin=$origin};SkipHttpErrorCheck=$true;TimeoutSec=10}
 if($null -ne $body){$p.ContentType='application/json';$p.Body=$body|ConvertTo-Json -Compress}
 $r=Invoke-WebRequest @p
 Check ($r.StatusCode -eq $status) "$method $leaf -> $($r.StatusCode), expected $status"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
function Login($n){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 $c=Api $session POST '/challenge' 200 @{account=$n}
 Api $session POST '/signin' 200 @{account=$n;challenge=$c.challenge;code=$c.sampleCode}|Out-Null
 $session
}
function Sql([string]$Query){
  $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$Query)
  if($LASTEXITCODE){throw 'Synthetic notice fixture SQL failed'}
  ($r|Where-Object {$_.Trim()}) -join ''
}

$one=Login 1
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$baseUri='http://127.0.0.1:5202'
$catalog=Invoke-RestMethod "$baseUri/api/v1/cities"
$branch=$null;$variant=$null;$city=$null
foreach($c in $catalog.items){
 $offers=Invoke-RestMethod "$baseUri/api/v1/cafes?cityId=$($c.id)&limit=25"
 foreach($venue in $offers.items){
  $menu=Invoke-RestMethod "$baseUri/api/v1/branches/$($venue.branchId)/menu"
  $item=$menu.items|Where-Object {$_.inStock -and $_.priceRial -gt 25000}|Select-Object -First 1
  if($item){$branch=$venue.branchId;$variant=$item;$city=$c.id;break}
 }
 if($null -ne $variant){break}
}
Check ($null -ne $variant) 'Expected a synthetic menu item'
$city=[guid]::Parse($city).ToString('D');$branch=[guid]::Parse($branch).ToString('D')
$service=[Guid]::NewGuid().ToString('D')
$code='DAY-'+[Guid]::NewGuid().ToString('N').Substring(0,8).ToUpperInvariant()
$poor=$code+'-B'
$e='/growth-v2/quote'
$req=@{branchId=$branch;variantId=$variant.variantId;quantity=2;priceRial=1}
Api $anon POST $e 401 $req|Out-Null
$r=Api $one POST $e 200 $req
Check ($r.total -eq (2*$variant.priceRial) -and !$r.reserved -and $r.serviceAfter -eq 0) 'Wrong price picked or optional service selected by default'
$no=$req.Clone();$no.serviceId=$service
Api $one POST $e 400 $no|Out-Null
$yes=$req.Clone();$yes.serviceId=$service;$yes.serviceConsent=$true
Api $one POST $e 409 $yes|Out-Null
$ok=$req.Clone();$ok.coupon=$code
Api $one POST $e 409 $ok|Out-Null
try{
 Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature IN(8,10); INSERT v2.CouponCampaigns(Id,CityId,BranchId,Code,StartsUtc,EndsUtc,FixedDiscountRial,PlatformFundingBasisPoints,BranchFundingBasisPoints,MinimumOrderRial,TotalLimit,PerCustomerLimit,ReservedCount,UsedCount,BudgetRial,HeldBudgetRial,SpentRial,Stackable,FirstPurchaseOnly,Enabled) VALUES(NEWID(),'$city','$branch','$code','2026-12-13T00:00:00+00:00','2026-12-20T00:00:00+00:00',10000,5000,5000,0,10,1,0,0,200000,0,0,0,0,1),(NEWID(),'$city','$branch','$poor','2026-12-13T00:00:00+00:00','2026-12-20T00:00:00+00:00',10000,5000,5000,0,10,1,0,0,500,0,0,0,0,1); INSERT v2.OptionalVenueServices(Id,BranchId,Code,Name,Enabled) VALUES('$service','$branch','$code','Synthetic service',1); INSERT v2.OptionalServiceTerms(Id,ServiceId,Revision,PriceRial,MinimumLeadMinutes,CapacityPerWindow,EffectiveFromUtc) VALUES(NEWID(),'$service',1,20000,10,4,'2026-12-13T00:00:00+00:00');" | Out-Null
 $bad=$req.Clone();$bad.coupon='MISSING-NOT-A-CODE'
 $m=Api $one POST $e 400 $bad
 Check ($m.reason -eq 'InvalidCode') 'Invalid coupon not explained'
 $cost=$req.Clone();$cost.coupon=$poor
 $m=Api $one POST $e 409 $cost
 Check ($m.reason -eq 'Budget') 'Budget exhaustion not distinguished'
 $r=Api $one POST $e 200 $ok
 Check ($r.couponDiscount -eq 10000 -and $r.total -eq 2*$variant.priceRial-10000 -and !$r.reserved) 'Server coupon totals incorrect'
 $r=Api $one POST $e 200 $yes
 Check ($r.serviceAfter -eq 20000 -and $r.total -eq 2*$variant.priceRial+20000) 'Consented optional service not quoted correctly'
 Check ((Sql 'SELECT COUNT(*) FROM v2.CouponReservations;') -eq '0') 'Read-only preview reserved a coupon'
}finally{
 Sql 'UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature IN(8,10);'|Out-Null
}
'PASS quote uses persisted menu price, validates missing code and exhausted budget, requires service consent, and does not reserve coupons or charge.'
