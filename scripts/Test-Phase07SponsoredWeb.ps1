param([string]$Database,[switch]$SeedOnly,[switch]$WithService)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX -or
   $Database -ne $env:KAFE2_SPONSORED_WEB_FIXTURE){throw 'Only current isolated fixture allowed'}
$base='http://127.0.0.1:5202'
$api=$base+'/api/discovery/preview'
function Check($x,$m){if(!$x){throw $m}}
function Send($session,$method,$leaf,$status,$body,$origin=$base){
 $p=@{Uri=$api+$leaf;Method=$method;WebSession=$session;Headers=@{Origin=$origin};SkipHttpErrorCheck=$true;TimeoutSec=10}
 if($null -ne $body){$p.ContentType='application/json';$p.Body=$body|ConvertTo-Json -Compress}
 $r=Invoke-WebRequest @p
 Check ($r.StatusCode -eq $status) "$method $leaf -> $($r.StatusCode), expected $status. $($r.Content)"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
function Login($n){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 $c=Send $session POST '/challenge' 200 @{account=$n}
 Send $session POST '/signin' 200 @{account=$n;challenge=$c.challenge;code=$c.sampleCode}|Out-Null
 $session
}
function Sql($query){
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$query)
 if($LASTEXITCODE){throw 'Isolated SQL fixture failed'}
 ($r|Where-Object {$_.Trim()}) -join ''
}
$c=(Invoke-RestMethod "$base/api/v1/cities").items[0]
$venue=$null;$item=$null;$offer=$null;$slot=$null
foreach($candidate in (Invoke-RestMethod "$base/api/v1/cafes?cityId=$($c.id)&limit=25").items){
 $venue=Invoke-RestMethod "$api/growth-v2/venue/$($candidate.branchId)"
 $offer=$venue.offers|Where-Object active|Select-Object -First 1
 $item=(Invoke-RestMethod "$base/api/v1/branches/$($candidate.branchId)/menu").items|Where-Object {$_.inStock -and $_.priceRial -ge 750000}|Sort-Object priceRial|Select-Object -First 1
 if($item -and $offer){
  $slot=(Invoke-RestMethod "$base/api/v1/branches/$($candidate.branchId)/availability?offerId=$($offer.id)&date=$($venue.calendar.localDate)&party=2").slots|Select-Object -First 1
  if($slot){break}
 }
}
Check ($item -and $slot -and $venue.canHoldCoupon) 'Missing reachable synthetic slot'
$branch=[guid]::Parse($venue.branch.id).ToString('D');$city=[guid]::Parse($c.id).ToString('D')
$code='TEST-WEB'
Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=8; INSERT v2.CouponCampaigns(Id,CityId,BranchId,Code,StartsUtc,EndsUtc,FixedDiscountRial,PlatformFundingBasisPoints,BranchFundingBasisPoints,MinimumOrderRial,TotalLimit,PerCustomerLimit,ReservedCount,UsedCount,BudgetRial,HeldBudgetRial,SpentRial,Stackable,FirstPurchaseOnly,Enabled) VALUES(NEWID(),'$city','$branch','$code','2026-12-13T00:00:00+00:00','2026-12-20T00:00:00+00:00',10000,5000,5000,0,10,1,0,0,200000,0,0,1,0,1);"|Out-Null
$service=[guid]::NewGuid()
$extra=@{}
if($WithService){
 Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=10; INSERT v2.OptionalVenueServices(Id,BranchId,Code,Name,Enabled) VALUES('$service','$branch','WEB-EXTRA','Synthetic extra service',1); INSERT v2.OptionalServiceTerms(Id,ServiceId,Revision,PriceRial,MinimumLeadMinutes,CapacityPerWindow,EffectiveFromUtc) VALUES(NEWID(),'$service',1,50000,0,10,'2026-12-13T00:00:00+00:00');"|Out-Null
 $extra=@{serviceId=$service;serviceConsent=$true}
}
if($SeedOnly){"PASS coupon fixture prepared without consuming a sign-in challenge.";return}
$one=Login 1;$other=Login 2;$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$date=[datetimeoffset]$slot.startsUtc
$quoteBody=@{branchId=$branch;offerId=$offer.id;variantId=$item.variantId;quantity=1;coupon=$code}+$extra
$quote=Send $one POST '/growth-v2/quote' 200 $quoteBody
if($WithService){Check ($quote.serviceAfter -gt 0 -and $quote.serviceRevision -eq 1 -and $quote.serviceUnitRial -eq 50000) 'No selected service price in quote'}
Check ($quote.couponDiscount -eq 10000 -and !$quote.reserved) 'Quote changed or reserved too soon'
$req=@{requestId=[guid]::NewGuid();branchId=$branch;offerId=$offer.id;variantId=$item.variantId;quantity=1;party=2;startsUtc=$date.ToUniversalTime().ToString('o');coupon=$code;expectedRial=$quote.total}
$req+=$extra
if($WithService){$req.serviceRevision=$quote.serviceRevision;$req.serviceUnitRial=$quote.serviceUnitRial}
$leaf='/growth-v2/coupon-hold'
if($WithService){
 $unconsented=$req.Clone();$unconsented.serviceConsent=$false
 Send $one POST $leaf 400 $unconsented|Out-Null
 $stale=$req.Clone();$stale.serviceRevision++
 Send $one POST $leaf 409 $stale|Out-Null
 Check ((Sql 'SELECT COUNT(*) FROM v2.OptionalServiceSelections;') -eq '0') 'Unconsented or stale request booked service'
}
Send $anon POST $leaf 401 $req|Out-Null
Send $one POST $leaf 403 $req 'http://invalid.local'|Out-Null
$wrong=$req.Clone();$wrong.expectedRial++
Send $one POST $leaf 409 $wrong|Out-Null
Check ((Sql 'SELECT COUNT(*) FROM v2.SponsoredCheckoutSnapshots;') -eq '0') 'Changed quote made a snapshot'
"CHECK first hold with nominal $($item.priceRial) and minimum $($slot.minimumRial)."
$a=Send $one POST $leaf 200 $req
Check ($a.order.isSynthetic -and $a.order.customerDueRial -eq $quote.total -and !$a.canPay -and !$a.replayed) 'Unexpected lock totals or live flags'
if($WithService){
 Check ((Sql "SELECT COUNT(*) FROM v2.OptionalServiceSelections WHERE PurchaseId='$($a.purchase)' AND ServiceId='$service' AND UnitPriceRial=50000 AND ConsentVersion=1;") -eq '1') 'No service bound to coupon purchase'
 Check ((Sql "SELECT COUNT(*) FROM v2.SponsoredCheckoutSnapshots WHERE PurchaseId='$($a.purchase)' AND GrossRial=$($quote.total + $quote.couponDiscount);") -eq '1') 'Frozen gross excludes service'
}
$b=Send $one POST $leaf 200 $req
if($WithService){Check ((Sql "SELECT COUNT(*) FROM v2.OptionalServiceSelections WHERE PurchaseId='$($a.purchase)';") -eq '1') 'Retry added a second service'}
Check ($b.replayed -and $b.purchase -eq $a.purchase) 'Retry did not keep the same hold'
$visible=Send $one GET "$leaf/$($a.purchase)" 200 $null
Check ($visible.order.sponsorRial -eq 10000 -and !$visible.canPay) 'Owner cannot see original locked amounts'
Send $other GET "$leaf/$($a.purchase)" 404 $null|Out-Null
Check ((Sql 'SELECT COUNT(*) FROM v2.SponsoredCheckoutSnapshots;') -eq '1') 'A duplicate snapshot was written'
"CHECK held order established; starting simulation."
$sim="$leaf/$($a.purchase)/simulate"
Send $anon POST "$sim/confirm" 401 @{}|Out-Null
Send $other POST "$sim/confirm" 404 @{}|Out-Null
Send $other POST "$sim/cancel" 404 @{}|Out-Null
Send $one POST "$sim/confirm" 403 @{} 'http://invalid.local'|Out-Null
Send $one POST "$sim/unknown" 404 @{}|Out-Null
Send $one POST "$sim/cancel" 409 @{}|Out-Null
$posted=Send $one POST "$sim/confirm" 200 @{amount=1;customer=[guid]::NewGuid();receipt=[guid]::NewGuid()}
Check ($posted.outcome -eq 'Posted' -and !$posted.canPay -and !$posted.walletCredited -and $posted.order.customerDueRial -eq $quote.total) 'Posted money came from client instead of the frozen price'
$again=Send $one POST "$sim/confirm" 200 @{}
Check ($again.outcome -eq 'Replayed') 'A repeated payment was not replayed'
Send $one POST "$sim/decline" 409 @{}|Out-Null
$cancel=Send $one POST "$sim/cancel" 200 @{amount=998877}
Check ($cancel.outcome -eq 'Cancelled' -and !$cancel.walletCredited -and $cancel.order.calculatedRefundRial -ge 0 -and
       $cancel.order.calculatedRefundRial -le $quote.total -and $cancel.order.couponReusableAtCancellation) 'Cancellation result could not be reconciled'
$repeatCancel=Send $one POST "$sim/cancel" 200 @{}
Check ($repeatCancel.outcome -eq 'Replayed' -and $repeatCancel.order.calculatedRefundRial -eq $cancel.order.calculatedRefundRial) 'Cancellation was not replayed'
Check ((Sql "SELECT COUNT(*) FROM v2.SponsoredSettlementSandbox WHERE CustomerRial=$($quote.total);") -eq '1') 'Missing or duplicate test proof'
Check ((Sql 'SELECT COUNT(*) FROM v2.SponsoredCancellationSandbox WHERE RestoredSiteRial=5000 AND RestoredBranchRial=5000 AND CouponReusable=1;') -eq '1') 'Sponsor budgets were not restored once'
Check ((Sql "SELECT COUNT(*) FROM v2.CouponCampaigns WHERE Code='$code' AND SpentRial=0 AND HeldBudgetRial=0 AND UsedCount=0;") -eq '1') 'Coupon pool did not return to unused'
$reuse=Send $one POST '/growth-v2/quote' 200 $quoteBody
if($WithService){'PASS selected service and coupon share the same checkout; missing consent/stale terms rejected; retry added no service; frozen amount includes service.'}
Check ($reuse.couponDiscount -eq 10000) 'Active coupon invalid after cancellation'
$nextSlot=(Invoke-RestMethod "$base/api/v1/branches/$branch/availability?offerId=$($offer.id)&date=$($venue.calendar.localDate)&party=2").slots|
 Where-Object {([datetimeoffset]$_.startsUtc) -ge $date.AddHours(2)}|Select-Object -First 1
if($nextSlot){
 $nextReq=$req.Clone();$nextReq.requestId=[guid]::NewGuid();$nextReq.startsUtc=([datetimeoffset]$nextSlot.startsUtc).ToUniversalTime().ToString('o')
 $new=Send $other POST $leaf 200 $nextReq
 $reject=Send $other POST "$leaf/$($new.purchase)/simulate/decline" 200 @{}
 Check ($reject.outcome -eq 'Released' -and !$reject.walletCredited) 'Decline did not release a new coupon'
 Check ((Sql 'SELECT COUNT(*) FROM v2.SponsoredSettlementSandbox;') -eq '1') 'Decline unexpectedly recorded capture'
 'PASS additional slot: definitive synthetic decline released coupon without adding a capture.'
}
"PASS synthetic captured net $($quote.total), calculated cancellation refund $($cancel.order.calculatedRefundRial); active coupon can be reused. No gateway or wallet operation."
Check ((Sql 'SELECT COUNT(*) FROM dbo.GatewayAttempts;') -eq '0') 'Any gateway attempt is disallowed'
Check ((Sql "SELECT COUNT(*) FROM dbo.LedgerDocuments WHERE PurchaseId='$($a.purchase)';") -eq '0') 'A ledger row was created'
'PASS quote and slot produced one owner-only held coupon; tampered amount, foreign origin and other account denied with no attempt or ledger row.'