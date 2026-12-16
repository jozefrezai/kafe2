[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$base='http://127.0.0.1:5202'
$port=5202
if(Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue){throw 'Test port occupied; no existing process stopped'}
$release=(Resolve-Path 'artifacts/V1/web').Path
$seed=(Resolve-Path 'artifacts/local-seed-ceiling').Path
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
$proc=StartFixtureProcess $release 'Kafe2.Web.dll' @{KAFE2_WEB_SANDBOX=$name;KAFE2_WEB_PREVIEW_PORT="$port";Logging__LogLevel__Microsoft="Warning"}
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
  [void](Api GET '/api/v1/cities' $anon 200 $null)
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
  $foreign=@($discovery.offers|Where-Object {$_.branchId -notin @($scope.branches.id)}|Select-Object -First 1)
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
  "PASS: published V1 package, synthetic login, reservation, 2 gateway outages, foreign receipt denied, recovery and replay, exactly one financial document."
  "PASS: guest cannot read protected surfaces; owner and marketer cannot read manager reviews/settings or access unrelated branches; no external provider enabled."
  "Only the new disposable loopback process ran. No external traffic or demo restart."
} finally {
  if(!$proc.HasExited){$proc.Kill();$proc.WaitForExit()}
  $proc.Dispose()
}

