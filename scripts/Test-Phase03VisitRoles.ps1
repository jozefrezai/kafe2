param([ValidateSet('http://127.0.0.1:5200','http://127.0.0.1:5201')][string]$Base='http://127.0.0.1:5200')
$ErrorActionPreference='Stop'
$root=$Base; $customer='/api/discovery/preview';$staff='/api/discovery/ops';$headers=@{Origin=$root}
function Need($condition,$text){if(!$condition){throw $text}}
function Api($method,$path,$session,$status,$body){
    $p=@{Uri=$root+$path;Method=$method;Headers=$headers;WebSession=$session;SkipHttpErrorCheck=$true;TimeoutSec=8}
    if($null -ne $body){$p.ContentType='application/json';$p.Body=$body|ConvertTo-Json -Compress -Depth 6}
    $r=Invoke-WebRequest @p
    Need ($r.StatusCode -eq $status) "$method $path expected $status, received $($r.StatusCode)"
    if($r.Content -and $r.Headers.'Content-Type' -match 'json'){
        $json=if($r.Content -is [byte[]]){[Text.Encoding]::UTF8.GetString($r.Content)}else{[string]$r.Content}
        return ($json|ConvertFrom-Json)
    }
}
$s=@{}
foreach($role in 'Owner','Marketer','Manager'){
    $s[$role]=New-Object Microsoft.PowerShell.Commands.WebRequestSession
    [void](Api POST "$staff/signin" $s[$role] 200 @{role=$role})
}
$client=New-Object Microsoft.PowerShell.Commands.WebRequestSession
$otp=Api POST "$customer/challenge" $client 200 @{account=1}
[void](Api POST "$customer/signin" $client 200 @{account=1;challenge=$otp.challenge;code=$otp.sampleCode;deviceLabel='Phase 3 browser fixture'})
$owner=Api GET "$staff/dashboard" $s.Owner 200 $null
$d=Api GET '/api/discovery' $client 200 $null
$offer=$d.offers|Where-Object {$_.branchId -in $owner.branches.id}|Select-Object -First 1
Need ($null -ne $offer) 'No available owner branch fixture'
$branch=$offer.branchId
$slots=Api GET "/api/discovery/branch/${branch}?offerId=$($offer.offerId)&party=2" $client 200 $null
Need (@($slots.slots).Count -gt 0) 'No reservation slot fixture'
$start=Api POST "$customer/purchase" $client 200 @{requestId=[guid]::NewGuid();branchId=$branch;offerId=$offer.offerId;startsUtc=$slots.slots[0].startsUtc;party=2}
Need ($start.sample -and $start.attemptId) 'Not a sandbox payment'
$receipt=Api POST "$customer/receipt" $client 200 @{attemptId=$start.attemptId;simulation='ok'}
Need ($receipt.sample -and $receipt.confirmed) 'Sandbox checkout not confirmed'
$pin=Api POST "$customer/pin" $client 200 @{bookingId=$receipt.bookingId}
Need ($pin.sample -and $pin.qrPng) 'Sample QR missing'
$admit=@{bookingId=$receipt.bookingId;pin=$pin.pin;format='pin'}
[void](Api POST "$staff/owner-arrival" $s.Marketer 403 $admit)
$a=Api POST "$staff/owner-arrival" $s.Owner 200 $admit
Need ($a.status -eq 'Recorded') 'Expected first owner check-in'
$again=Api POST "$staff/owner-arrival" $s.Owner 200 $admit
Need ($again.status -eq 'AlreadyRecorded') 'Second check-in should not repeat'
$w=Api GET "$staff/owner-workspace?branchId=$branch" $s.Owner 200 $null
$b=$w.bookings | Where-Object bookingId -eq $receipt.bookingId | Select-Object -First 1
Need ($b.state -eq 'Arrived' -and $b.purchaseId) 'No owner arrival purchase'
$f=Api POST "$staff/owner-invoice" $s.Owner 200 @{requestId=[guid]::NewGuid();purchaseId=$b.purchaseId;consumedRial=1800000}
Need ($f.revision -eq 1) 'Expected first invoice'
$payload=@{purchaseId=$b.purchaseId;invoiceId=$f.invoiceId;accept=$true}
$accept=Api POST "$customer/invoice" $client 200 $payload
$replay=Api POST "$customer/invoice" $client 200 $payload
Need ($accept.status -eq 'Recorded' -and $replay.status -eq 'Replayed') 'Invoice acceptance not idempotent'
if($Base.EndsWith(':5201')){
    $latest=Api GET "$staff/owner-workspace?branchId=$branch" $s.Owner 200 $null
    $i=$latest.bookings|Where-Object bookingId -eq $receipt.bookingId|Select-Object -First 1
    Need ($i.invoiceState -eq 'Accepted') 'Latest owner view must show accepted invoice'
    'PASS: owner data shows accepted invoice, so the stale send action can be suppressed.'
}
'PASS: SMS-free synthetic login, sandbox payment, owner check-in once, marketer rejected, and owner invoice accepted once. No external traffic or real funds.'
