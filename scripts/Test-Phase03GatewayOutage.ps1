param([ValidateSet('http://127.0.0.1:5201')][string]$Base='http://127.0.0.1:5201')
$ErrorActionPreference='Stop'
$preview='/api/discovery/preview'
function Require($condition,$message){if(!$condition){throw $message}}
function Invoke-Sandbox($method,$path,$session,$status,$body){
 $args=@{Uri=$Base+$path;Method=$method;Headers=@{Origin=$Base};WebSession=$session;SkipHttpErrorCheck=$true;TimeoutSec=12}
 if($null -ne $body){$args.ContentType='application/json';$args.Body=$body|ConvertTo-Json -Compress}
 $r=Invoke-WebRequest @args
 Require ($r.StatusCode -eq $status) "$method $path expected $status; got $($r.StatusCode)."
 if($path.StartsWith($preview)){Require ($r.Headers.'Cache-Control' -match 'no-store') 'Private API response must not be cached.'}
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){
  $s=if($r.Content -is [byte[]]){[Text.Encoding]::UTF8.GetString($r.Content)}else{[string]$r.Content}
  return $s|ConvertFrom-Json
 }
}
$sessions=@{}
foreach($n in 1,2){
 $s=New-Object Microsoft.PowerShell.Commands.WebRequestSession
 $otp=Invoke-Sandbox POST "$preview/challenge" $s 200 @{account=$n}
 Require ($otp.sampleCode -match '^[0-9]{6}$') 'Expected a sandbox-only challenge.'
 [void](Invoke-Sandbox POST "$preview/signin" $s 200 @{account=$n;challenge=$otp.challenge;code=$otp.sampleCode})
 $sessions[$n]=$s
}
$customer=$sessions[1];$other=$sessions[2]
$offers=Invoke-Sandbox GET '/api/discovery' $customer 200 $null
Require ($offers.preview -eq $true) 'Refusing to run outside sandbox.'
$offer=$offers.offers|Select-Object -First 1
$grid=Invoke-Sandbox GET "/api/discovery/branch/$($offer.branchId)?offerId=$($offer.offerId)&party=2" $customer 200 $null
Require ($grid.preview -and @($grid.slots).Count -gt 3) 'Need a fresh sample slot.'
$start=Invoke-Sandbox POST "$preview/purchase" $customer 200 @{requestId=[guid]::NewGuid();branchId=$offer.branchId;offerId=$offer.offerId;startsUtc=$grid.slots[3].startsUtc;party=2}
Require ($start.sample -and $start.attemptId -and $start.remainingSeconds -gt 0) 'No synthetic hold created.'
$payload=@{attemptId=$start.attemptId;simulation='unavailable'}
[void](Invoke-Sandbox POST "$preview/receipt" $other 404 $payload)
for($i=0;$i -lt 2;$i++){
 $down=Invoke-Sandbox POST "$preview/receipt" $customer 503 $payload
 Require ($down.sample -and $down.pending -and $down.confirmed -eq $false -and !$down.bookingId) 'Outage must not produce a receipt.'
}
[void](Invoke-Sandbox GET '/' $customer 200 $null)
$read=Invoke-Sandbox GET "$preview/customer" $customer 200 $null
$held=@($read.orders|Where-Object bookingId -eq $start.bookingId)
Require ($held.Count -eq 1 -and $held[0].state -eq 'Held') 'Booking must remain provisional during outage.'
$payload.simulation='ok'
$a=Invoke-Sandbox POST "$preview/receipt" $customer 200 $payload
$b=Invoke-Sandbox POST "$preview/receipt" $customer 200 $payload
Require ($a.confirmed -and $b.confirmed -and $a.bookingId -eq $start.bookingId -and $b.bookingId -eq $a.bookingId -and $a.amountRial -eq $start.amountRial) 'Recovery must reuse the untouched simulated booking and amount.'
$read=Invoke-Sandbox GET "$preview/customer" $customer 200 $null
$confirmed=@($read.orders|Where-Object bookingId -eq $start.bookingId)
Require ($confirmed.Count -eq 1 -and $confirmed[0].state -eq 'Confirmed') 'Recovery or replay duplicated the booking.'
foreach($n in 1,2){[void](Invoke-Sandbox POST "$preview/logout" $sessions[$n] 200 @{})}
'PASS: payment-only outage while home stayed online; foreign attempt hidden, two errors left a provisional hold and no receipt; recovery confirmed the same booking exactly once. Synthetic only.'
