param([string]$Database,[guid]$Branch,[guid]$City,[guid]$Offer,$Sessions)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Exact isolated schema required'}
$base='http://127.0.0.1:5202'
$preview=$base+'/api/discovery/preview/growth-v2'
function Need($ok,$msg){if(!$ok){throw $msg}}
function Sql($q){
 $lines=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -W -h-1 -b -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE -ne 0){throw ("Fixture SQL failed: "+($lines -join " "))}
 ($lines -join '').Trim()
}
function Post($leaf,$session,$data,$expected){
 $r=Invoke-WebRequest -Method Post -Uri ($preview+$leaf) -Headers @{Origin=$base} -WebSession $session -ContentType 'application/json' -Body ($data|ConvertTo-Json -Compress) -SkipHttpErrorCheck -TimeoutSec 15
 Need ($r.StatusCode -eq $expected) "Unexpected $($r.StatusCode) for $leaf, expected $expected"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
$menu=(Invoke-RestMethod "$base/api/v1/branches/$Branch/menu").items | Select-Object -First 1
$variant=[guid]$menu.variantId
$service=[guid]::NewGuid();$campaign=[guid]::NewGuid()
$seed=@"
SET XACT_ABORT ON; BEGIN TRAN;
UPDATE dbo.MenuVariantPrices SET PriceRial=10000000 WHERE VariantId='$variant';
IF @@ROWCOUNT<>1 THROW 51000,'Fixture price missing',1;
UPDATE dbo.BranchOffers SET DiscountBasisPoints=2000 WHERE Id='$Offer' AND BranchId='$Branch';
IF @@ROWCOUNT<>1 THROW 51000,'Fixture offer missing',1;
UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature IN(8,10);
IF @@ROWCOUNT<>2 THROW 51000,'Fixture flags missing',1;
INSERT v2.OptionalVenueServices(Id,BranchId,Code,Name,Enabled) VALUES('$service','$Branch','PH08-EXTRA','Synthetic Phase 8 service',1);
INSERT v2.OptionalServiceTerms(Id,ServiceId,Revision,PriceRial,MinimumLeadMinutes,CapacityPerWindow,EffectiveFromUtc) VALUES(NEWID(),'$service',1,5000000,0,10,'2026-12-13T00:00:00+00:00');
INSERT v2.CouponCampaigns(Id,CityId,BranchId,Code,StartsUtc,EndsUtc,FixedDiscountRial,PlatformFundingBasisPoints,BranchFundingBasisPoints,MinimumOrderRial,TotalLimit,PerCustomerLimit,ReservedCount,UsedCount,BudgetRial,HeldBudgetRial,SpentRial,Stackable,FirstPurchaseOnly,Enabled) VALUES('$campaign','$City','$Branch','PH08-LAST','2026-12-13T00:00:00+00:00','2026-12-20T00:00:00+00:00',10000,5000,5000,0,1,1,0,0,10000,0,0,1,0,1);
COMMIT;
"@
Sql $seed | Out-Null
$basic=@{branchId=$Branch;offerId=$Offer;variantId=$variant;quantity=1}
$extra=@{serviceId=$service;serviceConsent=$true}
$plain=Post '/quote' $Sessions[1] $basic 200
$selected=Post '/quote' $Sessions[1] ($basic+$extra) 200
Need ($plain.total -eq 8000000 -and $selected.total -eq 12000000 -and $selected.serviceAfter -eq 4000000 -and $selected.rate -eq 2000) 'Exact amounts do not match'
$no=$basic+$extra;$no.serviceConsent=$false
Post '/quote' $Sessions[1] $no 400|Out-Null
'PASS before coupon: 8000000 rial without service, 12000000 rial with consented service; no consent rejected.'
$slots=@((Invoke-RestMethod ($base+('/api/v1/branches/{0}/availability?offerId={1}&date=2026-12-14&party=2' -f $Branch,$Offer))).slots)
Need ($slots.Count -ge 5) 'Not enough non-overlapping slots'
$slotOne=[datetimeoffset]$slots[0].startsUtc
$slotTwo=@($slots|Where-Object {([datetimeoffset]$_.startsUtc) -ge $slotOne.AddMinutes(75)})[0]
Need ($null -ne $slotTwo -and ([datetimeoffset]$slotTwo.startsUtc) -ge $slotOne.AddMinutes(75)) 'Non-overlapping slots missing'
$requests=@();$clients=@();$tasks=@()
try{
 foreach($i in 1,2){
  $withCode=$basic+$extra+@{coupon='PH08-LAST'}
  $quote=Post '/quote' $Sessions[$i] $withCode 200
  Need ($quote.total -eq 11990000 -and !$quote.reserved) 'Both users must observe the same unreserved offer'
  $start=if($i -eq 1){$slotOne}else{[datetimeoffset]$slotTwo.startsUtc}
  $data=$withCode+@{requestId=[guid]::NewGuid();startsUtc=$start.ToUniversalTime().ToString('o');party=2;expectedRial=$quote.total;serviceRevision=$quote.serviceRevision;serviceUnitRial=$quote.serviceUnitRial}
  $handler=[Net.Http.HttpClientHandler]::new();$handler.CookieContainer=$Sessions[$i].Cookies
  $client=[Net.Http.HttpClient]::new($handler);$client.Timeout=[timespan]::FromSeconds(15)
  $client.DefaultRequestHeaders.Add('Origin',$base)
  $clients+=$client
  $requests+=,[Net.Http.StringContent]::new(($data|ConvertTo-Json -Compress),[Text.Encoding]::UTF8,'application/json')
 }
 foreach($i in 0,1){$tasks+=,$clients[$i].PostAsync("$preview/coupon-hold",$requests[$i])}
 [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]$tasks)
 $scores=@($tasks|ForEach-Object {[int]$_.Result.StatusCode})
 Need (($scores|Sort-Object)-join ',' -eq '200,409') "Exactly one reservation must win: $($scores -join ',')"
 $winner=if($scores[0] -eq 200){1}else{2}
 $hold=$tasks[$winner-1].Result.Content.ReadAsStringAsync().GetAwaiter().GetResult()|ConvertFrom-Json
 $lost=$tasks[2-$winner].Result.Content.ReadAsStringAsync().GetAwaiter().GetResult()|ConvertFrom-Json
 Need ($hold.order.customerDueRial -eq 11990000 -and !$hold.canPay) 'Frozen price or safety mismatch'
 Need ((Sql "SELECT CONCAT(ReservedCount,'|',UsedCount,'|',HeldBudgetRial) FROM v2.CouponCampaigns WHERE Id='$campaign';") -eq '1|0|10000') 'Coupon pool should have one hold'
 $id=[guid]$hold.purchase
 $leaf="/coupon-hold/$id/simulate"
 $posted=Post "$leaf/confirm" $Sessions[$winner] @{amount=1} 200
 $again=Post "$leaf/confirm" $Sessions[$winner] @{} 200
 Need ($posted.outcome -eq 'Posted' -and $again.outcome -eq 'Replayed') 'Settlement replay must not duplicate'
 Need ((Sql "SELECT COUNT(*) FROM v2.SponsoredSettlementSandbox WHERE PurchaseId='$id' AND GrossRial=12000000 AND CustomerRial=11990000 AND SiteSponsorRial=5000 AND BranchSponsorRial=5000;") -eq '1') 'Only one matching synthetic accounting proof expected'
 Need ((Sql "SELECT CONCAT(ReservedCount,'|',UsedCount,'|',SpentRial) FROM v2.CouponCampaigns WHERE Id='$campaign';") -eq '0|1|10000') 'One and only one coupon may be consumed'
 Need (!$lost.capacityMayBeHeld) 'Losing request reported an abandoned core booking hold'
 $withoutCoupon=Sql "SELECT COUNT(*) FROM dbo.Bookings b JOIN dbo.Purchases p ON p.BookingId=b.Id LEFT JOIN v2.SponsoredCheckoutSnapshots s ON s.PurchaseId=p.Id WHERE b.BranchId='$Branch' AND b.State=1 AND s.PurchaseId IS NULL;"
 Need ($withoutCoupon -eq '0') 'Losing coupon left a held table without a sponsored order'
 "PASS two concurrent requests for the only coupon: one settlement proof, one denial; denial reason $($lost.reason); extra capacity may remain held: $($lost.capacityMayBeHeld)."
 $cancel=Post "$leaf/cancel" $Sessions[$winner] @{amount=99999999} 200
 $again=Post "$leaf/cancel" $Sessions[$winner] @{} 200
 Need ($cancel.outcome -eq 'Cancelled' -and $again.outcome -eq 'Replayed' -and $cancel.order.calculatedRefundRial -le 11990000 -and $cancel.order.couponReusableAtCancellation -and !$cancel.walletCredited) 'Cancellation and preview separation failed'
 Need ((Sql "SELECT COUNT(*) FROM v2.SponsoredCancellationSandbox WHERE PurchaseId='$id' AND RestoredSiteRial=5000 AND RestoredBranchRial=5000 AND RefundedNetRial=$($cancel.order.calculatedRefundRial) AND CouponReusable=1;") -eq '1') 'Sponsor budgets or refund inconsistent'
 Need ((Sql "SELECT CONCAT(ReservedCount,'|',UsedCount,'|',SpentRial) FROM v2.CouponCampaigns WHERE Id='$campaign';") -eq '0|0|0') 'Cancelled coupon not returned'
 $reuse=Post '/quote' $Sessions[$winner] ($basic+$extra+@{coupon='PH08-LAST'}) 200
 Need ($reuse.total -eq 11990000) 'Active code should be reusable'
 Need ((Sql "SELECT COUNT(*) FROM dbo.LedgerDocuments WHERE PurchaseId='$id';") -eq '0') 'Synthetic coupon posted to live ledger'
 'PASS synthetic cancellation: only customer net portion eligible, both sponsor shares restored, coupon reusable, no live ledger or wallet credit.'
}finally{
 foreach($client in $clients){$client.Dispose()}
 foreach($req in $requests){$req.Dispose()}
}



