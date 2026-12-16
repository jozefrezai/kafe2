param([string]$Database,$Owner,$Marketer,$Customer,[guid]$Branch,[guid]$Offer,[guid]$Cancelled)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Exact isolated database required'}
$base='http://127.0.0.1:5202'
$buyer='/api/discovery/preview'
$staff='/api/discovery/ops'
function Need($ok,$msg){if(!$ok){throw $msg}}
function Sql($q){
 $lines=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -W -h-1 -b -Q ("SET NOCOUNT ON; " + $q)
 if($LASTEXITCODE -ne 0){throw ('Fixture SQL failed: '+($lines -join ' '))}
 ($lines -join '').Trim()
}
function Api($method,$path,$session,$status,$body){
 $p=@{Uri=$base+$path;Method=$method;Headers=@{Origin=$base};WebSession=$session;SkipHttpErrorCheck=$true;TimeoutSec=15}
 if($null -ne $body){$p.ContentType='application/json';$p.Body=$body|ConvertTo-Json -Compress -Depth 6}
 $r=Invoke-WebRequest @p
 Need ($r.StatusCode -eq $status) "$method $path expected $status received $($r.StatusCode) $($r.Content)"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
# Dedicated phase 8 fixture only. Prices are changed before each new checkout; accepted snapshots cannot be edited.
$variant=[guid]((Api GET "/api/v1/branches/$Branch/menu" $Customer 200 $null).items|Select-Object -First 1).variantId
$actor=[guid]::Parse((Sql "IF (SELECT COUNT(*) FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MARKETER-%')<>1 THROW 51000,'Fixture marketer not unique',1; SELECT CONVERT(varchar(36),Id) FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MARKETER-%';"))
Sql "UPDATE dbo.BranchOffers SET DiscountBasisPoints=2000,QuotaPerWindow=20 WHERE Id='$Offer' AND BranchId='$Branch'; UPDATE dbo.CommissionTiers SET RateBasisPoints=800 WHERE ScheduleId IN (SELECT Id FROM dbo.CommissionSchedules WHERE BranchId='$Branch');" | Out-Null
$invoiceIds=@()
$slot=[datetimeoffset]::MinValue
foreach($nominal in 10000000,10000000,12500000){
 Sql "UPDATE dbo.MenuVariantPrices SET PriceRial=$nominal WHERE VariantId='$variant'; IF @@ROWCOUNT<>1 THROW 51000,'Variant fixture not unique',1;" | Out-Null
 $path='/api/discovery/branch/{0}?offerId={1}&party=2' -f $Branch,$Offer
 $data=Api GET $path $Customer 200 $null
 $next=$data.slots|Where-Object {([datetimeoffset]$_.startsUtc) -ge $slot.AddMinutes(70)}|Select-Object -Skip $(if($invoiceIds.Count -eq 0){2}else{0}) -First 1
 Need ($null -ne $next) 'A separate appointment time is required'
 $slot=[datetimeoffset]$next.startsUtc
 $start=Api POST "$buyer/purchase" $Customer 200 @{requestId=[guid]::NewGuid();branchId=$Branch;offerId=$Offer;variantId=$variant;startsUtc=$slot.ToUniversalTime().ToString('o');party=2}
 $paid=Api POST "$buyer/receipt" $Customer 200 @{attemptId=$start.attemptId;simulation='ok'}
 Need ($paid.sample -and $paid.confirmed -and $paid.amountRial -eq ($nominal * 0.8)) 'Synthetic payment did not match frozen amount'
 $pin=Api POST "$buyer/pin" $Customer 200 @{bookingId=$paid.bookingId}
 $arrival=Api POST "$staff/owner-arrival" $Owner 200 @{bookingId=$paid.bookingId;pin=$pin.pin;format='pin'}
 Need ($arrival.status -eq 'Recorded') 'Attendance not recorded'
 $purchase=[guid]::Parse((Sql "SELECT CONVERT(varchar(36),Id) FROM dbo.Purchases WHERE BookingId='$($paid.bookingId)';"))
 $inv=Api POST "$staff/owner-invoice" $Owner 200 @{requestId=[guid]::NewGuid();purchaseId=$purchase;consumedRial=$nominal}
 $accept=Api POST "$buyer/invoice" $Customer 200 @{purchaseId=$purchase;invoiceId=$inv.invoiceId;accept=$true}
 Need ($accept.status -eq 'Recorded') 'Invoice was not accepted'
 $invoiceIds+=([guid]$inv.invoiceId).ToString('D')
}
$prior=$env:KAFE2_V2_LOCALDB
try{
 $env:KAFE2_V2_LOCALDB=$Database
 dotnet run --no-restore --no-build --project tools/Kafe2.Phase08Probe -- $actor $Cancelled $invoiceIds[0] $invoiceIds[1] $invoiceIds[2]
 Need ($LASTEXITCODE -eq 0) 'Exact rewards probe failed'
}finally{$env:KAFE2_V2_LOCALDB=$prior}
$report=Api POST "$staff/growth-v2/marketer-payout" $Marketer 200 @{action='list'}
Need ($report.preview -and !$report.bankConnected -and @($report.rows).Count -eq 3) 'Payout report did not match three synthetic obligations'
Need (@($report.rows|Where-Object {$_.grantedRial -eq 64000}).Count -eq 2) 'Exact recurring amounts missing from marketer report'
[void](Api POST "$staff/growth-v2/marketer-payout" $Owner 403 @{action='list'})
'PASS: exact recurring amounts carry through the authenticated marketer payout report, restricted from a cafe owner; no bank connected.'
