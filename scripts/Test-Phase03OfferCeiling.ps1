$ErrorActionPreference='Stop'
$root='http://127.0.0.1:5201';$staff='/api/discovery/ops';$customer='/api/discovery/preview';$headers=@{Origin=$root}
function Need($condition,$text){if(!$condition){throw $text}}
function Api($method,$path,$session,$status,$body){
    $p=@{Uri=$root+$path;Method=$method;Headers=$headers;WebSession=$session;SkipHttpErrorCheck=$true;TimeoutSec=12}
    if($null -ne $body){$p.ContentType='application/json';$p.Body=$body|ConvertTo-Json -Compress -Depth 6}
    $r=Invoke-WebRequest @p
    Need ($r.StatusCode -eq $status) "$method $path expected $status received $($r.StatusCode)"
    if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$json=if($r.Content -is [byte[]]){[Text.Encoding]::UTF8.GetString($r.Content)}else{[string]$r.Content};return ($json|ConvertFrom-Json)}
}
$m=New-Object Microsoft.PowerShell.Commands.WebRequestSession
$o=New-Object Microsoft.PowerShell.Commands.WebRequestSession
$k=New-Object Microsoft.PowerShell.Commands.WebRequestSession
$c=New-Object Microsoft.PowerShell.Commands.WebRequestSession
[void](Api POST "$staff/signin" $m 200 @{role='Manager'})
[void](Api POST "$staff/signin" $o 200 @{role='Owner'})
[void](Api POST "$staff/signin" $k 200 @{role='Marketer'})
[void](Api GET "$staff/manager-offer-rules" $o 403 $null)
[void](Api POST "$staff/manager-offer-rules" $k 403 @{maximumPercent=12;expectedRevision=0})
$initial=Api GET "$staff/manager-offer-rules" $m 200 $null
Need ($initial.minimumPercent -eq 10 -and $initial.maximumPercent -eq 80 -and !$initial.live) 'Expected fresh fixture rule.'
$dash=Api GET "$staff/dashboard" $o 200 $null
$offer=(Api GET '/api/discovery' $c 200 $null).offers|Where-Object {$_.branchId -in $dash.branches.id}|Select-Object -First 1
Need ($offer.discountBasisPoints -eq 2000) 'Expected existing 20 percent offer.'
$b=$offer.branchId
$info=Api GET "/api/discovery/branch/${b}?offerId=$($offer.offerId)&party=2" $c 200 $null
$otp=Api POST "$customer/challenge" $c 200 @{account=1}
[void](Api POST "$customer/signin" $c 200 @{account=1;challenge=$otp.challenge;code=$otp.sampleCode;deviceLabel='Ceiling check'})
$start=Api POST "$customer/purchase" $c 200 @{branchId=$b;offerId=$offer.offerId;startsUtc=$info.slots[0].startsUtc;party=2;requestId=[guid]::NewGuid()}
Need ($start.sample -and $start.attemptId) 'Not a valid sandbox checkout.'
$receipt=Api POST "$customer/receipt" $c 200 @{attemptId=$start.attemptId;simulation='ok'}
Need ($receipt.sample -and $receipt.confirmed) 'Sandbox checkout failed.'
$oldDraft=Api POST "$staff/draft" $o 200 @{branchId=$b;discount=35;starts='14:00';ends='21:00'}
[void](Api POST "$staff/owner" $o 200 @{offerId=$oldDraft.offerId;approve=$true})
[void](Api POST "$staff/manager-offer-rules" $m 400 @{maximumPercent=100;expectedRevision=$initial.revision})
$change=Api POST "$staff/manager-offer-rules" $m 200 @{maximumPercent=18;expectedRevision=$initial.revision}
Need ($change.maximumPercent -eq 18 -and $change.revision -eq 1 -and !$change.live) 'No audited new revision.'
$stale=Api POST "$staff/manager-offer-rules" $m 409 @{maximumPercent=25;expectedRevision=$initial.revision}
Need ($stale.code -eq 'stale_rule') 'Stale write not rejected.'
$review=Api POST "$staff/manager" $m 409 @{offerId=$oldDraft.offerId;decision='Approve'}
Need ($review.code -eq 'discount_above_limit') 'Old, unpublished above-ceiling draft slipped through.'
$d=Api POST "$staff/draft" $k 409 @{branchId=$b;discount=19;starts='14:00';ends='21:00'}
Need ($d.code -eq 'discount_above_limit') 'Server accepted above-ceiling marketer draft.'
[void](Api POST "$staff/draft" $o 400 @{branchId=$b;discount=9;starts='14:00';ends='21:00'})
$valid=Api POST "$staff/draft" $o 200 @{branchId=$b;discount=18;starts='14:00';ends='21:00'}
[void](Api POST "$staff/owner" $o 200 @{offerId=$valid.offerId;approve=$true})
[void](Api POST "$staff/manager" $m 200 @{offerId=$valid.offerId;decision='Approve'})
$after=(Api GET "$customer/customer" $c 200 $null).orders | Where-Object bookingId -eq $receipt.bookingId | Select-Object -First 1
Need ($after.paidRial -eq $receipt.amountRial -and $after.state -eq 'Confirmed') 'Previously purchased order was modified.'
$published=(Api GET '/api/discovery' $c 200 $null).offers|Where-Object {$_.offerId -eq $offer.offerId}
Need ($published.discountBasisPoints -eq 2000) 'Existing published offer changed unexpectedly.'
'PASS: manager-only revision, stale-write rejection, 10 percent floor, new/draft approval ceiling, and unchanged confirmed purchase and previous published offer.'
