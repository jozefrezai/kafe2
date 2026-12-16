[CmdletBinding()]
param([ValidateSet('Off','On')][string]$Mode='Off',[ValidateSet('artifacts/V2/web','artifacts/V2/web-coupon-fix','artifacts/V2/web-acceptance')][string]$Bundle='artifacts/V2/web',[switch]$RewardsOnly,[switch]$LoadOnly,[switch]$BackupAcceptance,[switch]$StagedOnly)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$base='http://127.0.0.1:5202'
$port=5202
if(Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue){throw 'Test port occupied; no existing process stopped'}
$release=(Resolve-Path $Bundle).Path
$seed=(Resolve-Path 'artifacts/phase07-cms-http-seeder').Path
$instance='(localdb)\MSSQLLocalDB'
$name='Kafe2_Demo_'+[Guid]::NewGuid().ToString('N').Substring(0,12)
$exists=sqlcmd -S $instance -E -d master -b -h-1 -W -Q "SET NOCOUNT ON; SELECT CASE WHEN DB_ID(N'$name') IS NULL THEN 0 ELSE 1 END"
if($LASTEXITCODE -ne 0 -or ($exists -join '').Trim() -ne '0'){throw 'Fresh name not verified'}
function StartFixtureProcess($dir,$arguments,$variables){
  $s=[Diagnostics.ProcessStartInfo]::new((Get-Command dotnet -CommandType Application).Source,$arguments)
  $s.WorkingDirectory=$dir
  $s.UseShellExecute=$false
  $s.CreateNoWindow=$true
  foreach($k in @($s.EnvironmentVariables.Keys)){if($k -match '^(KAFE2_|ConnectionStrings__|ASPNETCORE_|DOTNET_)'){$s.EnvironmentVariables.Remove([string]$k)}}
  foreach($k in $variables.Keys){$s.EnvironmentVariables[$k]=$variables[$k]}
  [Diagnostics.Process]::Start($s)
}
function Need($condition,$text){if(!$condition){throw $text}}
function Api($method,$path,$session,$status,$body,$hostOverride){
  $headers=@{Origin=$base}
  if($hostOverride){$headers.Host=$hostOverride}
  $p=@{Uri=$base+$path;Method=$method;Headers=$headers;WebSession=$session;SkipHttpErrorCheck=$true;TimeoutSec=10}
  if($null -ne $body){$p.ContentType='application/json';$p.Body=$body|ConvertTo-Json -Compress -Depth 6}
  $r=Invoke-WebRequest @p
  Need ($r.StatusCode -eq $status) "$method $path expected $status, received $($r.StatusCode)"
  if($path.StartsWith('/api/discovery/preview') -and !$hostOverride){Need ($r.Headers.'Cache-Control' -match 'no-store') 'Private API response may be cached'}
  if($r.Content -and $r.Headers.'Content-Type' -match 'json'){return ($r.Content|ConvertFrom-Json)}
}
$seedProcess=StartFixtureProcess $seed 'Kafe2.Demo.dll --seed-only' @{KAFE2_DEMO_DATABASE=$name}
try { if(!$seedProcess.WaitForExit(90000)){throw 'Seed timed out'}; if($seedProcess.ExitCode -ne 0){throw 'Seed failed'} }
finally { if(!$seedProcess.HasExited){$seedProcess.Kill();$seedProcess.WaitForExit()};$seedProcess.Dispose() }
"Fixture database: $name"
function Sql([string]$query) {
  $result=sqlcmd -S $instance -E -d $name -b -h-1 -W -Q ("SET NOCOUNT ON; " + $query)
  Need ($LASTEXITCODE -eq 0) 'Synthetic city fixture query failed'
  return ($result -join '').Trim()
}
$priorDesign=$env:KAFE2_V2_LOCALDB
try {
 $env:KAFE2_V2_LOCALDB=$name
 dotnet tool run dotnet-ef database update --no-build --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeGrowthDbContext
 Need ($LASTEXITCODE -eq 0) 'Packaged scenario growth migration failed'
} finally { $env:KAFE2_V2_LOCALDB=$priorDesign }
$first=[guid]::Parse((Sql "SELECT CONVERT(varchar(36),Id) FROM dbo.Cities;")).ToString('D')
$second=[guid]::NewGuid().ToString('D')
$branch=[guid]::Parse((Sql "SELECT TOP(1) CONVERT(varchar(36),Id) FROM dbo.Branches ORDER BY Name DESC;")).ToString('D')
Sql "SET XACT_ABORT ON; BEGIN TRAN; INSERT dbo.Cities(Id,Name,TimeZoneId) VALUES('$second',N'Synthetic City Two',N'Asia/Tehran'); UPDATE dbo.Branches SET CityId='$second' WHERE Id='$branch' AND CityId='$first'; IF @@ROWCOUNT<>1 THROW 51000,'Fixture branch missing',1; COMMIT;" | Out-Null
$modeSetting=if($Mode -eq 'On'){'isolated'}else{'disabled'}
$sponsoredMode=if($Mode -eq 'On'){'isolated'}else{'disabled'}
$proc=StartFixtureProcess $release 'Kafe2.Web.dll' @{KAFE2_WEB_SANDBOX=$name;KAFE2_WEB_PREVIEW_PORT="$port";KAFE2_WEB_GROWTH_PREVIEW=$modeSetting;KAFE2_TEST_SPONSORED=$sponsoredMode;KAFE2_SPONSORED_WEB_FIXTURE=$name;Logging__LogLevel__Microsoft="Warning"}
try {
  for($i=0;$i -lt 36;$i++){
    if($proc.HasExited){throw 'Published package exited'}
    $listener=Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue | Where-Object {$_.LocalAddress -eq '127.0.0.1' -and $_.OwningProcess -eq $proc.Id}
    if($listener){break}
    Start-Sleep -Milliseconds 250
  }
  Need ($null -ne $listener) 'Published package did not bind the test loopback port'
  $anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
  [void](Api GET '/' $anon 200 $null)
  [void](Api GET '/' ([Microsoft.PowerShell.Commands.WebRequestSession]::new()) 403 $null 'localhost:5202')
  [void](Api GET '/api/discovery/preview/customer' $anon 401 $null)
  [void](Api GET '/api/discovery/ops/manager-workspace' $anon 401 $null)
  $cities=(Api GET '/api/v1/cities' $anon 200 $null).items
  Need (@($cities).Count -eq 2 -and $first -in @($cities.id) -and $second -in @($cities.id)) 'Both synthetic cities must appear'
  $one=@((Api GET "/api/v1/search?cityId=$first" $anon 200 $null).items)
  $two=@((Api GET "/api/v1/search?cityId=$second" $anon 200 $null).items)
  Need ($one.Count -eq 1 -and $two.Count -eq 1 -and $two[0].branchId -eq $branch -and $one[0].branchId -ne $branch) 'Search leaked across city or no offers for city two'
  $cap=Api GET "/api/v1/branches/$branch/availability?offerId=$($two[0].offerId)&date=2026-12-14&party=2" $anon 200 $null
  Need (@($cap.slots).Count -gt 3) 'City two must have available tables'
  $other=Api GET "/api/v1/search?cityId=$second&q=$([uri]::EscapeDataString($one[0].branchName))" $anon 200 $null
  Need (@($other.items).Count -eq 0) 'City two found a foreign branch'
  $growthExpected=if($Mode -eq 'On'){200}else{404}
  [void](Api GET '/growth-v2.html' $anon $growthExpected $null)
  "PASS two populated synthetic cities, independent search and capacity, growth surface mode $Mode."
  [void](Api GET '/api/v1/wallet' $anon 404 $null)
  $map=Api GET '/api/discovery/map-provider' $anon 200 $null
  Need (!$map.enabled -and !($map.PSObject.Properties.Name -contains 'publicKey')) 'External configuration unexpectedly exposed'
  $users=@{}
  foreach($n in 1,2){
    $s=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
    $otp=Api POST '/api/discovery/preview/challenge' $s 200 @{account=$n}
    Need ($otp.sampleCode -match '^[0-9]{6}$') 'Expected synthetic login only'
    [void](Api POST '/api/discovery/preview/signin' $s 200 @{account=$n;challenge=$otp.challenge;code=$otp.sampleCode})
    $users[$n]=$s
  }
  $owner=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
  $marketer=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
  [void](Api POST '/api/discovery/ops/signin' $owner 200 @{role='Owner'})
  [void](Api POST '/api/discovery/ops/signin' $marketer 200 @{role='Marketer'})
  foreach($s in @($owner,$marketer)){
    [void](Api GET '/api/discovery/ops/manager-workspace' $s 403 $null)
    [void](Api POST '/api/discovery/ops/manager-integration' $s 403 @{requestId=[Guid]::NewGuid();kind='Map';enable=$true;timeout=8})
  }
  $customer=$users[1]
  $discovery=Api GET '/api/discovery' $customer 200 $null
  Need ($discovery.preview -and @($discovery.offers).Count -gt 0) 'Synthetic catalog unavailable'

  $scope=Api GET '/api/discovery/ops/dashboard' $owner 200 $null
  $foreign=@(($one+$two)|Where-Object {$_.branchId -notin @($scope.branches.id)}|Select-Object -First 1)
  Need ($foreign.Count -eq 1) 'Expected second synthetic branch outside owner scope'
  $foreignId=$foreign[0].branchId
  [void](Api GET "/api/discovery/ops/owner-workspace?branchId=$foreignId" $owner 403 $null)
  [void](Api GET "/api/discovery/ops/commission/$foreignId" $marketer 403 $null)
  $forbidden=@{requestId=[Guid]::NewGuid();branchId=$foreignId;bands=@(@{fromRial=0;throughRial=$null;basisPoints=1200})}
  [void](Api POST '/api/discovery/ops/commission' $marketer 403 $forbidden)

  $offer=$discovery.offers|Select-Object -First 1
  $grid=Api GET "/api/discovery/branch/$($offer.branchId)?offerId=$($offer.offerId)&party=2" $customer 200 $null
  Need ($grid.preview -and @($grid.slots).Count -gt 3) 'Need unused sample slot'
  $hold=Api POST '/api/discovery/preview/purchase' $customer 200 @{requestId=[Guid]::NewGuid();branchId=$offer.branchId;offerId=$offer.offerId;startsUtc=$grid.slots[3].startsUtc;party=2}
  Need ($hold.sample -and $hold.attemptId -and $hold.remainingSeconds -gt 0) 'Sample hold not created'
  $attempt=@{attemptId=$hold.attemptId;simulation='unavailable'}
  [void](Api POST '/api/discovery/preview/receipt' $users[2] 404 $attempt)
  foreach($i in 1,2){
    $down=Api POST '/api/discovery/preview/receipt' $customer 503 $attempt
    Need ($down.sample -and $down.pending -and !$down.confirmed -and !$down.bookingId) 'Outage incorrectly created a receipt'
  }
  [void](Api GET '/' $anon 200 $null)
  $held=(Api GET '/api/discovery/preview/customer' $customer 200 $null).orders|Where-Object bookingId -eq $hold.bookingId
  Need (@($held).Count -eq 1 -and $held.state -eq 'Held') 'Booking must remain provisional'
  $attempt.simulation='ok'
  $receipt=Api POST '/api/discovery/preview/receipt' $customer 200 $attempt
  $replay=Api POST '/api/discovery/preview/receipt' $customer 200 $attempt
  Need ($receipt.sample -and $receipt.confirmed -and $replay.bookingId -eq $receipt.bookingId -and $receipt.amountRial -eq $hold.amountRial) 'Duplicate or changed payment'
  $ord=(Api GET '/api/discovery/preview/customer' $customer 200 $null).orders|Where-Object bookingId -eq $hold.bookingId
  Need (@($ord).Count -eq 1 -and $ord.state -eq 'Confirmed') 'Booking was not confirmed once'
  $id=[Guid]$hold.bookingId
  $count=sqlcmd -S $instance -E -d $name -b -h-1 -W -Q "SET NOCOUNT ON; SELECT COUNT(*) FROM LedgerDocuments D JOIN Purchases P ON P.Id=D.PurchaseId WHERE P.BookingId='$id' AND D.EventKey LIKE 'checkout:initial:%'"
  Need ($LASTEXITCODE -eq 0 -and ($count -join '').Trim() -eq '1') 'Expected one ledger posting'
  "PASS: V1 flow on actual published V2 package, synthetic login, reservation, 2 gateway outages, foreign receipt denied, recovery and replay, exactly one financial document."
  "PASS: guest cannot read protected surfaces; owner and marketer cannot read manager reviews/settings or access unrelated branches; no external provider enabled."
    $path='/api/discovery/branch/{0}?offerId={1}&party=2' -f $branch,$two[0].offerId
  $secondGrid=Api GET $path $users[2] 200 $null
  Need (@($secondGrid.slots).Count -gt 3) 'City two separate booking slot missing'
  $secondPurchase=Api POST '/api/discovery/preview/purchase' $users[2] 200 @{requestId=[Guid]::NewGuid();branchId=$branch;offerId=$two[0].offerId;startsUtc=$secondGrid.slots[3].startsUtc;party=2}
  Need ($secondPurchase.sample -and $secondPurchase.attemptId) 'Second-city hold not created'
  $secondReceipt=Api POST '/api/discovery/preview/receipt' $users[2] 200 @{attemptId=$secondPurchase.attemptId;simulation='ok'}
  Need ($secondReceipt.confirmed -and $secondReceipt.bookingId -ne $receipt.bookingId) 'Second-city confirmation missing'
  $secondBooking=[Guid]$secondReceipt.bookingId
  Need ((Sql "SELECT COUNT(*) FROM dbo.LedgerDocuments D JOIN dbo.Purchases P ON P.Id=D.PurchaseId WHERE P.BookingId='$secondBooking' AND D.EventKey LIKE 'checkout:initial:%'") -eq '1') 'Second city financial document not unique'
  "PASS City Two: independent reservation, synthetic payment and exactly one financial document."
  if($Mode -eq 'On'){
    $priorSandbox=$env:KAFE2_WEB_SANDBOX
    try {
      $env:KAFE2_WEB_SANDBOX=$name
      if($StagedOnly){
        $cases=@(
          @{branch=$offer.branchId;offer=$offer.offerId;session=$customer;attempt=$hold.attemptId;booking=$receipt.bookingId;rial=$receipt.amountRial},
          @{branch=$branch;offer=$two[0].offerId;session=$users[2];attempt=$secondPurchase.attemptId;booking=$secondReceipt.bookingId;rial=$secondReceipt.amountRial}
        )
        & scripts/Test-Phase08StagedFlags.ps1 -Database $name -CityOne $first -CityTwo $second -Cases $cases
        return
      }
      if($LoadOnly){
        & scripts/Test-Phase08ReadLoad.ps1 -Database $name -Branch $offer.branchId -Offer $offer.offerId -Customer $customer -ReportOwner $owner
        return
      }
      $owned=Api GET '/api/discovery/ops/dashboard' $owner 200 $null
      $rewardVenue=($one+$two)|Where-Object {$_.branchId -in @($owned.branches.id)}|Select-Object -First 1
      Need ($null -ne $rewardVenue) 'Owner has no usable synthetic reward venue'
      $same=[guid]$rewardVenue.branchId -eq [guid]$offer.branchId
      $cancelled=if($same){[guid]$receipt.bookingId}else{$secondBooking}
      $cancelOwner=if($same){$customer}else{$users[2]}
      $firstCancel=Api POST '/api/discovery/preview/cancel' $cancelOwner 200 @{bookingId=$cancelled}
      $secondCancel=Api POST '/api/discovery/preview/cancel' $cancelOwner 200 @{bookingId=$cancelled}
      Need ($firstCancel.status -eq 'Recorded' -and $secondCancel.status -eq 'Replayed') 'Test booking cancellation did not replay safely'
      & scripts/Test-Phase08RewardInvoices.ps1 -Database $name -Owner $owner -Marketer $marketer -Customer $customer -Branch $rewardVenue.branchId -Offer $rewardVenue.offerId -Cancelled $cancelled
      if(!$RewardsOnly){
      & scripts/Test-Phase07RegionalExports.ps1 -Database $name
      & scripts/Test-Phase08LastCoupon.ps1 -Database $name -Branch $branch -City $second -Offer $two[0].offerId -Sessions $users
      $priorProbeDb=$env:KAFE2_V2_LOCALDB
      try {
        $env:KAFE2_V2_LOCALDB=$name
        dotnet run --project tools/Kafe2.Phase08Probe --property:RestoreIgnoreFailedSources=true
        Need ($LASTEXITCODE -eq 0) 'Phase 08 exact synthetic ad accounting failed'
        dotnet run --no-restore --project tools/Kafe2.GrowthProbe -- --verify-birthday
        Need ($LASTEXITCODE -eq 0) 'Persian birthday check failed'
      } finally { $env:KAFE2_V2_LOCALDB=$priorProbeDb }
      if($BackupAcceptance){& scripts/Test-Phase08BackupAcceptance.ps1 -Database $name}
      }
    } finally { $env:KAFE2_WEB_SANDBOX=$priorSandbox }
  }
  "Only the new disposable loopback process ran. No external service or existing demo restart."
} finally {
  if(!$proc.HasExited){$proc.Kill();$proc.WaitForExit()}
  $proc.Dispose()
}






