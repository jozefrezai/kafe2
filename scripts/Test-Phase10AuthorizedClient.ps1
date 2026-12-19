param([Parameter(Mandatory)][ValidatePattern('^Kafe2_Demo_[a-f0-9]{12}$')][string]$Database,[string]$Artifacts='artifacts/phase10-authorized-payment')
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$base=Get-Content artifacts/V3-web-baseline.json -Raw|ConvertFrom-Json
$demo=Get-Content artifacts/V2/phase08-demo-running.json -Raw|ConvertFrom-Json
if($Database -in @($base.Source,$base.Fixture,$demo.database)){throw 'Only a disposable independent synthetic database is allowed'}
$marker=[guid]::NewGuid().ToString()
$port=5220..5239 | Where-Object {-not (Get-NetTCPConnection -LocalPort $_ -State Listen -ErrorAction SilentlyContinue)} | Select-Object -First 1
if(!$port){throw 'No free acceptance port'}
$root=(Resolve-Path (Join-Path $Artifacts 'build/bin/Kafe2.Web/release')).Path
$out=(Resolve-Path $Artifacts).Path
function Sql($q){
 $r=& sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw 'Isolated SQL failed'}
 return @($r | Where-Object {$_})
}
[void](Sql "IF OBJECT_ID('dbo.AuthorizedClientAcceptanceMarker') IS NULL CREATE TABLE dbo.AuthorizedClientAcceptanceMarker(DeploymentId uniqueidentifier NOT NULL PRIMARY KEY); DELETE dbo.AuthorizedClientAcceptanceMarker; INSERT dbo.AuthorizedClientAcceptanceMarker VALUES('$marker');")
$ids=@(Sql 'SELECT TOP(1) p.Id,p.PayerId,p.BookingId,pp.Id FROM dbo.Purchases p JOIN dbo.PurchasePayments pp ON pp.PurchaseId=p.Id JOIN dbo.Bookings b ON b.Id=p.BookingId AND b.CustomerId=p.PayerId JOIN dbo.AspNetUsers u ON u.Id=p.PayerId WHERE u.PhoneNumberConfirmed=1 ORDER BY p.Id;')[0] -split ' '
if($ids.Count -ne 4 -or @($ids|Where-Object {!($_ -as [guid])}).Count){throw 'Invalid fixture purchase'}
$order,$owner,$res,$payment=$ids
$catalog=@(Sql 'SELECT TOP(1) br.Id,o.Id FROM dbo.Branches br JOIN dbo.BranchOffers o ON o.BranchId=br.Id WHERE br.BusinessReview=1 AND br.OwnerAcceptance=1 AND br.MapReview=1 AND br.Latitude IS NOT NULL AND br.Longitude IS NOT NULL AND o.OwnerApproval=1 AND o.ManagerApproval=1 AND o.StoppedUtc IS NULL AND o.DiscountBasisPoints>=1000 ORDER BY o.Id;')[0] -split ' '
if($catalog.Count -ne 2 -or @($catalog|Where-Object {!($_ -as [guid])}).Count){throw 'Missing approved offer'}
$branch,$offer=$catalog
$localDay=[TimeZoneInfo]::ConvertTime([DateTimeOffset]::UtcNow,[TimeZoneInfo]::FindSystemTimeZoneById('Asia/Tehran')).ToString('yyyy-MM-dd',[Globalization.CultureInfo]::InvariantCulture)
$foreign=@(Sql "SELECT TOP(1) p.PayerId FROM dbo.Purchases p JOIN dbo.AspNetUsers u ON u.Id=p.PayerId WHERE p.PayerId<>'$owner' AND u.PhoneNumberConfirmed=1 ORDER BY p.PayerId;")[0]
$staff=@(Sql 'SELECT TOP(1) b.OwnerId FROM dbo.Businesses b JOIN dbo.AspNetUsers u ON u.Id=b.OwnerId WHERE u.PhoneNumberConfirmed=1 ORDER BY b.OwnerId;')[0]
if(!($foreign -as [guid]) -or !($staff -as [guid])){throw 'Missing second customer or staff fixture'}
function Token($usr,$life=20){
 $token=[Security.Cryptography.RandomNumberGenerator]::GetHexString(64)
 $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Convert]::FromHexString($token)))
 [void](Sql "INSERT dbo.CustomerSessions(Id,UserId,TokenHash,IssuedUtc,ExpiresUtc)
 VALUES(NEWID(),'$usr','$hash',DATEADD(day,-1,SYSUTCDATETIME()),DATEADD(minute,$life,SYSUTCDATETIME()));")
 return $token
}
$a=Token $owner
$b=Token $foreign
$c=Token $staff
$d=Token $owner -1

$restaurant=@(Sql 'SELECT TOP(1) br.Id,o.Id,o.DiscountBasisPoints FROM dbo.Branches br JOIN dbo.Businesses z ON z.Id=br.BusinessId JOIN dbo.BranchOffers o ON o.BranchId=br.Id WHERE z.Type=2 AND br.BusinessReview=1 AND br.OwnerAcceptance=1 AND br.MapReview=1 AND br.Latitude IS NOT NULL AND br.Longitude IS NOT NULL AND o.OwnerApproval=1 AND o.ManagerApproval=1 AND o.StoppedUtc IS NULL AND o.DiscountBasisPoints>=1000 ORDER BY o.Id;')[0] -split ' '
if($restaurant.Count -ne 3 -or !($restaurant[0] -as [guid]) -or !($restaurant[1] -as [guid]) -or $restaurant[2] -notmatch '^[0-9]{4,5}$'){throw 'Missing synthetic restaurant and pricing fixture'}
$foodBranch,$foodOffer,$bps=$restaurant
$weekday=@(Sql "SELECT TOP(1) Weekday FROM dbo.OperatingHours WHERE BranchId='$foodBranch' ORDER BY Weekday;")[0]
if($weekday -notmatch '^[0-6]$'){throw 'Missing operating day for restaurant fixture'}
$tomorrow=[DateTime]::ParseExact($localDay,'yyyy-MM-dd',[Globalization.CultureInfo]::InvariantCulture).AddDays(1)
$until=([int]$weekday-[int]$tomorrow.DayOfWeek+7)%7
$visitDate=$tomorrow.AddDays($until).ToString('yyyy-MM-dd',[Globalization.CultureInfo]::InvariantCulture)
[void](Sql "UPDATE dbo.BranchOffers SET FirstLocalDate='$visitDate', LastLocalDate='$visitDate', StartsAtLocal='12:00', EndsAtLocal='18:00' WHERE Id='$foodOffer';
UPDATE dbo.OperatingHours SET OpensAt='12:00',ClosesAt='20:00' WHERE BranchId='$foodBranch' AND Weekday=$weekday;
UPDATE v2.FeatureActivations SET Enabled=1,Revision=Revision+1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=CONVERT(uniqueidentifier,'$staff') WHERE Feature=12;")
$visitZone=[TimeZoneInfo]::FindSystemTimeZoneById('Asia/Tehran')
$noon=[DateTime]::ParseExact($visitDate+' 12:00','yyyy-MM-dd HH:mm',[Globalization.CultureInfo]::InvariantCulture)
$slotUtc=[DateTimeOffset]::new([TimeZoneInfo]::ConvertTimeToUtc($noon,$visitZone))
$fixtureArrival=$slotUtc.AddMinutes(2)
$atBranch=@(Sql "SELECT z.OwnerId FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE b.Id='$foodBranch';")[0]
$offBranch=@(Sql "SELECT TOP(1) OwnerId FROM dbo.Businesses WHERE OwnerId<>'$atBranch' ORDER BY OwnerId;")[0]
if(!($atBranch -as [guid]) -or !($offBranch -as [guid])){throw 'Missing the two independent organization actors'}
function StaffToken($usr) {
 $raw=[Security.Cryptography.RandomNumberGenerator]::GetHexString(64)
 $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Convert]::FromHexString($raw)))
 $stamp=[guid]::NewGuid().ToString('N')
 # The HTTPS proof verifies an already issued staff session; no TOTP login is mounted or simulated by this row.
 [void](Sql "UPDATE dbo.AspNetUsers SET TwoFactorEnabled=1,SecurityStamp='$stamp' WHERE Id='$usr';
   IF NOT EXISTS(SELECT 1 FROM dbo.OrganizationMfa WHERE UserId='$usr')
     INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount) VALUES('$usr',CRYPT_GEN_RANDOM(64),-1,0);
   INSERT dbo.OrganizationSessions(Id,UserId,TokenHash,SecurityStamp,IssuedUtc,ExpiresUtc)
     VALUES(NEWID(),'$usr','$hash','$stamp',SYSUTCDATETIME(),DATEADD(minute,20,SYSUTCDATETIME()));")
 return $raw
}
$branchStaff=StaffToken $atBranch
$wrongStaff=StaffToken $offBranch
$invoiceSample=@(Sql 'SELECT TOP(1) p.Id,p.PayerId,v.NominalRial FROM dbo.PurchaseInvoices v JOIN dbo.Purchases p ON p.Id=v.PurchaseId JOIN dbo.AspNetUsers u ON u.Id=p.PayerId WHERE u.PhoneNumberConfirmed=1 ORDER BY v.Revision DESC, v.Id;')[0] -split ' '
if($invoiceSample.Count -ne 3 -or !($invoiceSample[0] -as [guid]) -or !($invoiceSample[1] -as [guid]) -or $invoiceSample[2] -notmatch '^[0-9]+$'){throw 'Missing immutable synthetic invoice'}
$invoiceOrder,$invoicePayer,$invoiceRial=$invoiceSample
$invoiceForeign=if($invoicePayer -eq $owner){$b}else{$a}
$invoiceToken=Token $invoicePayer
$checkoutActor=[guid]::NewGuid().ToString()
$checkoutName='fixture-'+$checkoutActor
[void](Sql "INSERT dbo.AspNetUsers(Id,UserName,NormalizedUserName,EmailConfirmed,PhoneNumberConfirmed,TwoFactorEnabled,LockoutEnabled,AccessFailedCount) VALUES('$checkoutActor','$checkoutName',UPPER('$checkoutName'),0,1,0,1,0);")

[void](Sql "INSERT dbo.LedgerAccounts(Id,CustomerId,Kind) VALUES(NEWID(),'$checkoutActor',3);")
$buyer=Token $checkoutActor
$rsa=[Security.Cryptography.RSA]::Create(2048)
$csr=[Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=127.0.0.1',$rsa,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
$san=[Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
$san.AddIpAddress([Net.IPAddress]::Loopback)
$csr.CertificateExtensions.Add($san.Build())
$cert=$csr.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5),[DateTimeOffset]::UtcNow.AddHours(1))
$pin=$cert.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256)
$password=[Security.Cryptography.RandomNumberGenerator]::GetHexString(40)
$pfx=Join-Path $out ('ephemeral-proof-'+[guid]::NewGuid().ToString('N')+'.pfx')
[IO.File]::WriteAllBytes($pfx,$cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx,$password))
Add-Type @'
using System;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
public static class Phase10PinnedAcceptance {
 public static HttpClient CreateClient(string pin) {
  var h = new HttpClientHandler{UseProxy=false,UseCookies=false,AllowAutoRedirect=false};
  h.ServerCertificateCustomValidationCallback=(req,cert,chain,errors)=>
    cert!=null && req.RequestUri.Host=="127.0.0.1" &&
    (errors==SslPolicyErrors.None || errors==SslPolicyErrors.RemoteCertificateChainErrors) &&
    cert.GetCertHashString(HashAlgorithmName.SHA256).Equals(pin,StringComparison.Ordinal);
  return new HttpClient(h){Timeout=TimeSpan.FromSeconds(5)};
 }
}
'@
$https=[Phase10PinnedAcceptance]::CreateClient($pin)
$envNames=@('ASPNETCORE_ENVIRONMENT','DOTNET_ENVIRONMENT','KAFE2_WEB_SANDBOX','KAFE2_PHASE10_WEB_ACCEPTANCE','KAFE2_AUTHORIZED_CLIENT_ACCEPTANCE','KAFE2_AUTHORIZED_CLIENT_DATABASE','KAFE2_V3_WEB_LOCALDB','KAFE2_AUTHORIZED_CLIENT_PORT','KAFE2_AUTHORIZED_CLIENT_CERTIFICATE','KAFE2_AUTHORIZED_CLIENT_CERT_PASSWORD','KAFE2_AUTHORIZED_CLIENT_CERT_SHA256','KAFE2_AUTHORIZED_CLIENT_MARKER','KAFE2_AUTHORIZED_CLIENT_VISIT_TIME')
$previous=@{}; foreach($n in $envNames){$previous[$n]=[Environment]::GetEnvironmentVariable($n)}
function SetEnv($n,$v){if($null -eq $v){Remove-Item -LiteralPath ('Env:'+$n) -ErrorAction SilentlyContinue}else{[Environment]::SetEnvironmentVariable($n,$v)}}
function StartApi { Start-Process dotnet -ArgumentList 'Kafe2.Web.dll' -WorkingDirectory $root -WindowStyle Hidden -RedirectStandardOutput (Join-Path $out 'stdout.log') -RedirectStandardError (Join-Path $out 'stderr.log') -PassThru }
function Req($path,$method='GET',$token=$null,$origin=$null,$json=$null,$key=$null) {
 $req=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($method),"https://127.0.0.1:$port"+$path)
 if($token){$req.Headers.Authorization=[Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer',$token)}
 if($origin){[void]$req.Headers.TryAddWithoutValidation('Origin',$origin)}
 if($key){[void]$req.Headers.TryAddWithoutValidation('Idempotency-Key',$key)}
 if($json){$req.Content=[Net.Http.StringContent]::new($json,[Text.Encoding]::UTF8,'application/json')}
 try {
  $reply=$https.SendAsync($req).GetAwaiter().GetResult()
  try{return @{Code=[int]$reply.StatusCode;Body=$reply.Content.ReadAsStringAsync().GetAwaiter().GetResult();NoStore=$reply.Headers.CacheControl.NoStore}}
  finally{$reply.Dispose()}
 }finally{$req.Dispose()}
}
function Check($valid,$message){if(!$valid){throw $message};"PASS: $message"}
try {
 SetEnv ASPNETCORE_ENVIRONMENT AuthorizedClientAcceptance
 SetEnv DOTNET_ENVIRONMENT AuthorizedClientAcceptance
 SetEnv KAFE2_WEB_SANDBOX $null; SetEnv KAFE2_PHASE10_WEB_ACCEPTANCE $null
 SetEnv KAFE2_AUTHORIZED_CLIENT_ACCEPTANCE '1'; SetEnv KAFE2_AUTHORIZED_CLIENT_MARKER $marker
 SetEnv KAFE2_AUTHORIZED_CLIENT_DATABASE $Database
 SetEnv KAFE2_V3_WEB_LOCALDB 'mismatch'
 SetEnv KAFE2_AUTHORIZED_CLIENT_PORT ([string]$port)
 SetEnv KAFE2_AUTHORIZED_CLIENT_VISIT_TIME ($fixtureArrival.ToString('O'))
 SetEnv KAFE2_AUTHORIZED_CLIENT_CERTIFICATE $pfx
 SetEnv KAFE2_AUTHORIZED_CLIENT_CERT_PASSWORD $password
 SetEnv KAFE2_AUTHORIZED_CLIENT_CERT_SHA256 $pin
 $p=StartApi
 try {Check ($p.WaitForExit(7000) -and $p.ExitCode -ne 0) 'Mismatched database fails startup before exposing private API'}finally{if(!$p.HasExited){Stop-Process -Id $p.Id}}
 SetEnv KAFE2_V3_WEB_LOCALDB $Database
 SetEnv KAFE2_AUTHORIZED_CLIENT_CERT_SHA256 (([string]'0')*64)
 $p=StartApi
 try {Check ($p.WaitForExit(7000) -and $p.ExitCode -ne 0) 'Unpinned HTTPS certificate fails startup'}finally{if(!$p.HasExited){Stop-Process -Id $p.Id}}
 SetEnv KAFE2_AUTHORIZED_CLIENT_CERT_SHA256 $pin
 SetEnv KAFE2_AUTHORIZED_CLIENT_MARKER ([guid]::NewGuid().ToString())
 $p=StartApi
 try {Check ($p.WaitForExit(7000) -and $p.ExitCode -ne 0) 'Wrong database marker fails startup'}finally{if(!$p.HasExited){Stop-Process -Id $p.Id}}
 SetEnv KAFE2_AUTHORIZED_CLIENT_MARKER $marker
 $p=StartApi
 try {
  for($j=0;$j -lt 15;$j++){try{$response=Req '/api/v1/me';if($response.Code -eq 401){break};$failure="Unexpected status: $($response.Code)"}catch{$failure=$_.Exception.ToString()};if($p.HasExited -or $j -eq 14){throw "HTTPS private API did not bind: $failure"};Start-Sleep -Milliseconds 250}
  Check ((Req '/api/v1/me').Code -eq 401) 'Native verified HTTPS requires an explicit bearer'
  Check ((Req '/api/v1/me' GET $d).Code -eq 401 -and (Req '/api/v1/me' GET $c).Code -eq 401) 'Expired and organization tokens cannot impersonate customers'
  $one=Req '/api/v1/me' GET $a
  Check ($one.Code -eq 200 -and $one.NoStore -and ($one.Body|ConvertFrom-Json).customerId -eq $owner) 'Profile is scoped to the persisted central bearer and not cached'
  Check ((Req '/api/v1/me' PATCH $a $null '{"displayName":"Acceptance Fixture"}').Code -eq 200 -and
    (Req '/api/v1/me' GET $b).Body -notlike '*Acceptance Fixture*') 'Safe profile edit changes only the authorized account'
  foreach($u in @("/api/v1/orders/$order","/api/v1/reservations/$res","/api/v1/payments/$payment")){
    Check ((Req $u GET $a).Code -eq 200 -and (Req $u GET $b).Code -eq 404) "Own financial or reservation record authorized; foreign record concealed"
  }
  Check ((Req '/api/v1/orders' GET $a).Code -eq 200 -and (Req '/api/v1/me/wallet' GET $a).Code -in @(200,404)) 'Order history and wallet reader use the central account'
  $availability="/api/v1/branches/$branch/availability?offerId=$offer&date=$localDay"
  Check ((Req $availability GET $a).Code -eq 200 -and (Req ($availability+'&party=999') GET $a).Code -eq 400 -and (Req $availability).Code -eq 401) 'Guarded availability reads approved server slots and rejects anonymous or invalid capacity queries'
  $foodPath="/api/v1/branches/$foodBranch/availability?offerId=$foodOffer&date=$visitDate"
  $foodDay=Req $foodPath GET $a
  if($foodDay.Code -ne 200){throw "Missing synthetic restaurant availability: $($foodDay.Code)"}
  $slot=@(($foodDay.Body|ConvertFrom-Json).slots)[0]
  if($null -eq $slot -or [DateTimeOffset]$slot.startsUtc -ne $slotUtc){throw 'Missing or unexpected controlled server slot'}
  $starts=([DateTimeOffset]$slot.startsUtc).ToUniversalTime().ToString('o')
  $holdData=@{branchId=$foodBranch;offerId=$foodOffer;startsUtc=$starts;party=2}|ConvertTo-Json -Compress
  $holdKey=[guid]::NewGuid().ToString()
  $firstHold=Req '/api/v1/reservations' POST $buyer $null $holdData $holdKey
  $nextHold=Req '/api/v1/reservations' POST $buyer $null $holdData $holdKey
  Check ($firstHold.Code -eq 201 -and $firstHold.NoStore -and $nextHold.Code -eq 201 -and $firstHold.Body -eq $nextHold.Body) "HTTPS direct hold uses one persisted reservation for a replay ($($firstHold.Code)/$($nextHold.Code))"
  $held=($firstHold.Body|ConvertFrom-Json).id
  if(!($held -as [guid])){throw 'Invalid returned hold identifier'}
  $saleKey=[guid]::NewGuid().ToString()
  $sale=@{reservationId=$held;mode='credit';requestedCreditRial=8000000;walletUseRial=0}|ConvertTo-Json -Compress
  $firstOrder=Req '/api/v1/orders' POST $buyer $null $sale $saleKey
  $nextOrder=Req '/api/v1/orders' POST $buyer $null $sale $saleKey
  $expected=8000000*(10000-[int]$bps)/10000
  Check ($firstOrder.Code -eq 201 -and $firstOrder.NoStore -and $nextOrder.Code -eq 201 -and $firstOrder.Body -eq $nextOrder.Body -and
    ($firstOrder.Body|ConvertFrom-Json).totalRial -eq $expected) "HTTPS checkout computes the discount on the server and reuses an existing order ($($firstOrder.Code)/$($nextOrder.Code))"
  Check ((Req '/api/v1/orders' POST $b $null $sale ([guid]::NewGuid().ToString())).Code -eq 404 -and
    (Req '/api/v1/orders' POST $buyer $null ($sale.Replace('8000000','9000000')) $saleKey).Code -eq 409 -and
    [int](@(Sql "SELECT COUNT(*) FROM dbo.Purchases WHERE BookingId='$held';")[0]) -eq 1) 'HTTPS rejects foreign checkout and changed replays; exactly one order remains'
  $newOrderId=($firstOrder.Body|ConvertFrom-Json).id
  if(!($newOrderId -as [guid])){throw 'Invalid returned order identifier'}
  $paymentBody=@{orderId=$newOrderId}|ConvertTo-Json -Compress
  $paymentKey=[guid]::NewGuid().ToString()
  $firstPay=Req '/api/v1/payments' POST $buyer $null $paymentBody $paymentKey
  $repeatPay=Req '/api/v1/payments' POST $buyer $null $paymentBody $paymentKey
  $payData=$firstPay.Body|ConvertFrom-Json
  $newPaymentId=$payData.id
  Check ($firstPay.Code -eq 201 -and $firstPay.NoStore -and $repeatPay.Code -eq 201 -and $firstPay.Body -eq $repeatPay.Body -and
    ($newPaymentId -as [guid]) -and $null -eq $payData.redirectUrl -and [long]$payData.amountRial -eq [long]$expected -and
    [int](@(Sql "SELECT COUNT(*) FROM dbo.GatewayAttempts WHERE PaymentId='$newPaymentId' AND ProviderCode='synthetic-checkout';")[0]) -eq 1) 'HTTPS payment start reuses one server-priced sealed synthetic attempt without a redirect'
  $attemptId=@(Sql "SELECT Id FROM dbo.GatewayAttempts WHERE PaymentId='$newPaymentId' AND ProviderCode='synthetic-checkout';")[0]
  if(!($attemptId -as [guid])){throw 'Invalid sealed synthetic attempt identifier'}
  Check ((Req '/api/v1/payments' POST $b $null $paymentBody $paymentKey).Code -eq 404 -and
    (Req '/api/v1/payments' POST $buyer $null "{`"orderId`":`"$newOrderId`",`"status`":`"confirmed`"}" $paymentKey).Code -eq 400 -and
    (Req "/api/v1/payments/$newPaymentId/receipt" POST $buyer).Code -eq 404) 'HTTPS forbids foreign payment, client-confirmed status and HTTP receipt ingestion'
  $probe=(Resolve-Path (Join-Path $Artifacts 'build/bin/Kafe2.Phase10Probe/release/Kafe2.Phase10Probe.dll')).Path
  & dotnet $probe --authorized-client-receipt $checkoutActor $attemptId
  if($LASTEXITCODE){throw 'Sealed out-of-band receipt failed'}
  $receiptKey='checkout:initial:'+($newPaymentId -replace '-','').ToLowerInvariant()
  Check ((Req "/api/v1/payments/$newPaymentId" GET $buyer).Body -match '"status":"confirmed"' -and
    (Req "/api/v1/reservations/$held" GET $buyer).Body -match '"status":"confirmed"' -and
    [int](@(Sql "SELECT COUNT(*) FROM dbo.LedgerDocuments WHERE EventKey='$receiptKey';")[0]) -eq 1) 'HTTPS reads both payment and reservation confirmed after duplicate out-of-band receipts post exactly one journal document'
  function Wallet([string]$token) {
    $w=Req '/api/v1/me/wallet' GET $token
    if($w.Code -ne 200){throw "Wallet read failed: $($w.Code)"}
    return [long](($w.Body|ConvertFrom-Json).availableRial)
  }
  $beforeRefund=Wallet $buyer
  $cancelKey=[guid]::NewGuid().ToString()
  $cancelUrl="/api/v1/reservations/$held/cancel"
  Check ((Req $cancelUrl POST $b $null $null $cancelKey).Code -eq 404) 'HTTPS denies foreign cancellation of a paid reservation'
  $firstCancel=Req $cancelUrl POST $buyer $null $null $cancelKey
  $repeatCancel=Req $cancelUrl POST $buyer $null $null $cancelKey
  $closeKey='reservation-terminal:0:'+($held -replace '-','').ToLowerInvariant()
  Check ($firstCancel.Code -eq 200 -and $firstCancel.NoStore -and $repeatCancel.Code -eq 200 -and $firstCancel.Body -eq $repeatCancel.Body -and
    $firstCancel.Body -match '"status":"cancelled"' -and (Wallet $buyer)-$beforeRefund -eq [long]$expected -and
    [int](@(Sql "SELECT COUNT(*) FROM dbo.LedgerDocuments WHERE EventKey='$closeKey';")[0]) -eq 1) 'HTTPS repeat paid cancellation credits exactly one full eligible wallet refund and one closing journal document'
  $transferHold=Req '/api/v1/reservations' POST $buyer $null $holdData ([guid]::NewGuid().ToString())
  if($transferHold.Code -ne 201){throw "Missing second synthetic reservation: $($transferHold.Code)"}
  $transferBooking=($transferHold.Body|ConvertFrom-Json).id
  if(!($transferBooking -as [guid])){throw 'Invalid synthetic booking'}
  $transferSale=($sale|ConvertFrom-Json -AsHashtable)
  $transferSale.reservationId=$transferBooking
  $transferOrder=Req '/api/v1/orders' POST $buyer $null ($transferSale|ConvertTo-Json -Compress) ([guid]::NewGuid().ToString())
  if($transferOrder.Code -ne 201){throw "Missing second synthetic order: $($transferOrder.Code)"}
  $transferOrderId=($transferOrder.Body|ConvertFrom-Json).id
  if(!($transferOrderId -as [guid])){throw 'Invalid synthetic order'}
  $transferPayJson=@{orderId=$transferOrderId}|ConvertTo-Json -Compress
  $secondPay=Req '/api/v1/payments' POST $buyer $null $transferPayJson ([guid]::NewGuid().ToString())
  if($secondPay.Code -ne 201){throw "Missing second synthetic payment: $($secondPay.Code)"}
  $secondPayId=($secondPay.Body|ConvertFrom-Json).id
  if(!($secondPayId -as [guid])){throw 'Invalid synthetic payment'}
  $secondAttempt=@(Sql "SELECT Id FROM dbo.GatewayAttempts WHERE PaymentId='$secondPayId';")
  if($secondAttempt.Count -ne 1 -or !($secondAttempt[0] -as [guid])){throw 'Invalid sealed synthetic attempt'}
  & dotnet $probe --authorized-client-receipt $checkoutActor $secondAttempt[0]
  if($LASTEXITCODE){throw 'Second sealed synthetic receipt failed'}
  $visitor=[guid]::NewGuid().ToString()
  $visitorName='fixture-'+$visitor
  $visitorPhone=$null
  foreach($i in 0..15){
    $candidatePhone='+989000000'+[Security.Cryptography.RandomNumberGenerator]::GetInt32(1000).ToString('D3')
    if([int](@(Sql "SELECT COUNT(*) FROM dbo.AspNetUsers WHERE PhoneNumber='$candidatePhone';")[0]) -eq 0){$visitorPhone=$candidatePhone;break}
  }
  if(!$visitorPhone){throw 'No free synthetic receiver fixture'}
  [void](Sql "INSERT dbo.AspNetUsers(Id,UserName,NormalizedUserName,PhoneNumber,EmailConfirmed,PhoneNumberConfirmed,TwoFactorEnabled,LockoutEnabled,AccessFailedCount) VALUES('$visitor','$visitorName',UPPER('$visitorName'),'$visitorPhone',0,1,0,1,0);")
  $visitorToken=Token $visitor
  $visitPath="/api/v1/reservations/$transferBooking/visit-credentials"
  $oldVisit=Req $visitPath POST $buyer $null '{}'
  if($oldVisit.Code -ne 201 -or !$oldVisit.NoStore){throw "Expected paid holder's original visit credentials: $($oldVisit.Code)"}
  $movePath="/api/v1/reservations/$transferBooking/transfers"
  $moveJson=@{recipientPhone=$visitorPhone}|ConvertTo-Json -Compress
  $moveKey=[guid]::NewGuid().ToString()
  $move=Req $movePath POST $buyer $null $moveJson $moveKey
  Check ($move.Code -eq 200 -and $move.NoStore -and (Req $movePath POST $buyer $null $moveJson $moveKey).Body -eq $move.Body -and
    (Req $movePath POST $b $null $moveJson $moveKey).Code -eq 404) 'HTTPS transfer request replays one pending transfer and rejects a different customer'
  $moveId=($move.Body|ConvertFrom-Json).transferId
  if(!($moveId -as [guid])){throw 'Invalid synthetic transfer'}
  $acceptPath="/api/v1/reservation-transfers/$moveId/accept"
  $acceptKey=[guid]::NewGuid().ToString()
  Check ((Req $acceptPath POST $buyer $null '{}' $acceptKey).Code -eq 404 -and
    (Req $acceptPath POST $b $null '{}' $acceptKey).Code -eq 404) 'Neither original payer nor foreign customer can accept the transfer'
  $accepted=Req $acceptPath POST $visitorToken $null '{}' $acceptKey
  $acceptedAgain=Req $acceptPath POST $visitorToken $null '{}' $acceptKey
  $newPass=$accepted.Body|ConvertFrom-Json
  $previousPass=$oldVisit.Body|ConvertFrom-Json
  Check ($accepted.Code -eq 200 -and $accepted.NoStore -and $acceptedAgain.Code -eq 200 -and !$($acceptedAgain.Body|ConvertFrom-Json).qr -and
    $newPass.pin -match '^[0-9]{6}$' -and $newPass.pin -ne $previousPass.pin -and $newPass.qr -match '^[0-9A-Fa-f]{64}$' -and
    $newPass.qr -ne $previousPass.qr) 'Only the recipient can accept and rotate PIN/QR; acceptance replay leaks neither code'
  $getPin="/api/v1/reservations/$transferBooking/check-in-code?kind=pin"
  $getQr="/api/v1/reservations/$transferBooking/check-in-code?kind=qr"
  $pinRead=Req $getPin GET $visitorToken
  $qrRead=Req $getQr GET $visitorToken
  Check ($pinRead.Code -eq 200 -and $pinRead.NoStore -and ($pinRead.Body|ConvertFrom-Json).value -eq $newPass.pin -and
    $qrRead.Code -eq 200 -and $qrRead.NoStore -and ($qrRead.Body|ConvertFrom-Json).value -eq $newPass.qr -and
    (Req $getPin GET $buyer).Code -eq 404 -and (Req $getQr GET $b).Code -eq 404 -and (Req $getQr).Code -eq 401 -and
    [int](@(Sql "SELECT COUNT(*) FROM dbo.EntryCredentials WHERE BookingId='$transferBooking' AND InvalidatedUtc IS NOT NULL;")[0]) -eq 2) 'HTTPS check-in codes are readable only by the new holder; both old codes were invalidated'
  Check ((Req "/api/v1/reservations/$transferBooking" GET $visitorToken).Code -eq 200 -and (Req "/api/v1/reservations/$transferBooking" GET $buyer).Code -eq 404 -and
    (Req "/api/v1/orders/$transferOrderId" GET $buyer).Code -eq 200 -and (Req "/api/v1/orders/$transferOrderId" GET $visitorToken).Code -eq 404 -and
    (Req "/api/v1/payments/$secondPayId" GET $visitorToken).Code -eq 404) 'Transfer changes the attendee, not payer rights or payment visibility'
  $arrivalPath='/api/v1/staff/check-ins'
  $visitPin=($pinRead.Body|ConvertFrom-Json).value
  if($visitPin -notmatch '^[0-9]{6}$'){throw 'Missing new PIN for staff scanning'}
  $scan=@{reservationId=$transferBooking;kind='pin';value=$visitPin}|ConvertTo-Json -Compress
  $oldScan=@{reservationId=$transferBooking;kind='pin';value=$previousPass.pin}|ConvertTo-Json -Compress
  $scanKey=[guid]::NewGuid().ToString()
  Check ((Req $arrivalPath POST $visitorToken $null $scan $scanKey).Code -eq 401 -and
    (Req $arrivalPath POST $branchStaff 'https://other.invalid' $scan $scanKey).Code -eq 403 -and
    (Req $arrivalPath POST $wrongStaff $null $scan $scanKey).Code -eq 404 -and
    (Req $arrivalPath POST $branchStaff $null $oldScan $scanKey).Code -eq 409) 'Staff check-in denies customer bearer, foreign branch, browser origin, and the previous holder PIN'
  $nowArrived=Req $arrivalPath POST $branchStaff $null $scan $scanKey
  $replayed=Req $arrivalPath POST $branchStaff $null $scan $scanKey
  Check ($nowArrived.Code -eq 200 -and $nowArrived.NoStore -and $replayed.Body -eq $nowArrived.Body -and
    [DateTimeOffset](($nowArrived.Body|ConvertFrom-Json).checkedInAt) -eq $fixtureArrival -and
    [int](@(Sql "SELECT COUNT(*) FROM dbo.Visits WHERE BookingId='$transferBooking';")[0]) -eq 1) 'Native HTTPS staff scans at controlled appointment time, records once, and replays original outcome'
  $ratingPath='/api/v1/ratings'
  $reviewText='Synthetic confidential rating comment'
  $rating=@{reservationId=$transferBooking;stars=5;privateComment=$reviewText}|ConvertTo-Json -Compress
  $rateKey=[guid]::NewGuid().ToString()
  $rate1=Req $ratingPath POST $visitorToken $null $rating $rateKey
  Check ($rate1.Code -eq 201 -and $rate1.NoStore -and $rate1.Body -notlike "*$reviewText*" -and
    (Req $ratingPath POST $visitorToken $null $rating $rateKey).Body -eq $rate1.Body -and
    (Req $ratingPath POST $buyer $null $rating $rateKey).Code -eq 404 -and
    (Req $ratingPath POST $branchStaff $null $rating $rateKey).Code -eq 401) 'Only the checked-in attendee rates once, and the HTTP result never exposes the comment'
  $ticketPath='/api/v1/me/support/tickets'
  $ticketBody='synthetic confidential first message'
  $ticketRequest=@{subject='Isolated HTTPS support';message=$ticketBody;orderId=$transferOrderId}|ConvertTo-Json -Compress
  $supportKey=[guid]::NewGuid().ToString()
  $ticket1=Req $ticketPath POST $buyer $null $ticketRequest $supportKey
  if($ticket1.Code -ne 201){throw "Missing synthetic support ticket: $($ticket1.Code)"}
  $ticketId=($ticket1.Body|ConvertFrom-Json).id
  if(!($ticketId -as [guid])){throw 'Invalid synthetic support ticket ID'}
  Check ($ticket1.NoStore -and (Req $ticketPath POST $buyer $null $ticketRequest $supportKey).Body -eq $ticket1.Body -and
    (Req $ticketPath POST $visitorToken $null $ticketRequest $supportKey).Code -eq 404 -and
    (Req $ticketPath GET $buyer).Body.Contains($ticketId) -and !(Req $ticketPath GET $visitorToken).Body.Contains($ticketId) -and
    !(Req $ticketPath GET $buyer).Body.Contains($ticketBody)) 'Only the payer opens and lists the order ticket; replay and private response are scoped'
  $ticketReplyPath="$ticketPath/$ticketId/messages"
  $replyText='synthetic confidential reply'
  $replyJson=@{message=$replyText}|ConvertTo-Json -Compress
  $replyKey=[guid]::NewGuid().ToString()
  Check ((Req $ticketReplyPath POST $buyer $null $replyJson $replyKey).Code -eq 204 -and
    (Req $ticketReplyPath POST $buyer $null $replyJson $replyKey).Code -eq 204 -and
    (Req $ticketReplyPath POST $buyer $null '{"message":"changed"}' $replyKey).Code -eq 409 -and
    (Req $ticketReplyPath POST $visitorToken $null $replyJson $replyKey).Code -eq 404 -and
    [int](@(Sql "SELECT COUNT(*) FROM v2.GrowthSupportMessages WHERE ThreadId='$ticketId' AND DATALENGTH(ProtectedBody)>32 AND CHARINDEX('$ticketBody',CONVERT(varchar(max),ProtectedBody))=0 AND CHARINDEX('$replyText',CONVERT(varchar(max),ProtectedBody))=0;")[0]) -eq 2) 'Support replies replay once, reject scope and changed-body conflicts, and persist encrypted bodies'
  $invoicePath="/api/v1/orders/$invoiceOrder/invoice"
  $receivedInvoice=Req $invoicePath GET $invoiceToken
  Check ($receivedInvoice.Code -eq 200 -and $receivedInvoice.NoStore -and
    ($receivedInvoice.Body|ConvertFrom-Json).nominalRial -eq [long]$invoiceRial -and
    (Req $invoicePath GET $invoiceForeign).Code -eq 404 -and (Req $invoicePath).Code -eq 401) 'Native HTTPS exposes only the authoritative persisted invoice to its payer'
  $consent='/api/v1/me/location-consent'
  $status=Req $consent GET $a
  $from=($status.Body|ConvertFrom-Json).revision
  $foreignPrior=(Req $consent GET $b).Body
  $allow=@{expectedRevision=$from;shownPolicyRevision=2;isAllowed=$true}|ConvertTo-Json -Compress
  $revoke=@{expectedRevision=($from+1);shownPolicyRevision=2;isAllowed=$false}|ConvertTo-Json -Compress
  $same=[guid]::NewGuid().ToString()
  $firstConsent=Req $consent PUT $a $null $allow $same
  $repeatConsent=Req $consent PUT $a $null $allow $same
  $stopConsent=Req $consent PUT $a $null $revoke ([guid]::NewGuid().ToString())
  Check ($firstConsent.Code -eq 200 -and ($firstConsent.Body|ConvertFrom-Json).isAllowed -and $repeatConsent.Body -eq $firstConsent.Body -and
    $stopConsent.Code -eq 200 -and !(($stopConsent.Body|ConvertFrom-Json).isAllowed) -and
    (Req $consent PUT $a $null $allow ([guid]::NewGuid().ToString())).Code -eq 409 -and
    (Req $consent GET $b).Body -eq $foreignPrior) 'Consent allow, replay, revocation and stale grant are scoped to one customer'
  Check ((Req '/api/v1/auth/session' DELETE $a 'https://other.invalid').Code -eq 403) 'Origin-bearing revocation cannot reach private authorized-client profile'
  Check ((Req '/api/discovery/preview/signin' POST $a).Code -eq 404 -and
    (Req '/api/v1/auth/otp/start' POST $a).Code -eq 404 -and
    (Req '/api/v1/payments/receipt' POST $a).Code -in @(404,405) -and
    (Req '/api/v1/staff/check-ins' POST $a).Code -eq 401) 'Preview sign-in and gateway receipt are absent; customer bearer cannot use staff check-in'
  Check ((Req '/api/v1/auth/session' DELETE $a).Code -eq 204 -and (Req '/api/v1/me' GET $a).Code -eq 401 -and (Req '/api/v1/me' GET $b).Code -eq 200) 'Durable session revocation does not affect a second account'
 }finally{if(!$p.HasExited){Stop-Process -Id $p.Id}}
}finally{
 foreach($n in $envNames){SetEnv $n $previous[$n]}
 $https.Dispose();$cert.Dispose();$rsa.Dispose()
 if(Test-Path -LiteralPath $pfx){Remove-Item -LiteralPath $pfx}
}
