param([Parameter(Mandatory)][ValidatePattern('^Kafe2_Demo_[a-f0-9]{12}$')][string]$Database)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$baseline=Get-Content artifacts/V3-web-baseline.json -Raw|ConvertFrom-Json
$demo=Get-Content artifacts/V2/phase08-demo-running.json -Raw|ConvertFrom-Json
if($Database -in @($baseline.Fixture,$baseline.Source,$demo.database)){throw 'Not isolated'}
$port=@(5200,5190,5191,5192,5197 | Where-Object {-not (Get-NetTCPConnection -LocalPort $_ -State Listen -ErrorAction SilentlyContinue)}) | Select-Object -First 1
if(!$port){throw 'No free test port'}
$root=(Resolve-Path 'artifacts/phase10-main-private/build/bin/Kafe2.Web/release').Path
$out=(Resolve-Path 'artifacts/phase10-main-private').Path
$env:ASPNETCORE_ENVIRONMENT='V3LocalProbe';$env:KAFE2_WEB_SANDBOX=$Database;$env:KAFE2_PHASE10_WEB_ACCEPTANCE='1';$env:KAFE2_PHASE10_WEB_DATABASE=$Database;$env:KAFE2_V3_WEB_LOCALDB=$Database;$env:KAFE2_WEB_PREVIEW_PORT=[string]$port
function StartApi { Start-Process dotnet -ArgumentList 'Kafe2.Web.dll' -WorkingDirectory $root -WindowStyle Hidden -RedirectStandardOutput (Join-Path $out 'stdout.log') -RedirectStandardError (Join-Path $out 'stderr.log') -PassThru }
$base="http://127.0.0.1:$port"
function Req($path,$method='GET',$session=$null,$data=$null,$origin=$base,$authorization=$null) {
  $opt=@{Uri=$base+$path;Method=$method;Headers=@{Origin=$origin};SkipHttpErrorCheck=$true;TimeoutSec=5}
  if($authorization){$opt.Headers['Authorization']=$authorization}; if($session){$opt.WebSession=$session}; if($null -ne $data){$opt.Body=($data|ConvertTo-Json -Compress);$opt.ContentType='application/json'}
  try { Invoke-WebRequest @opt } finally { if($authorization -and $session){[void]$session.Headers.Remove("Authorization")} }
}
function Check($valid,$message){if(!$valid){throw $message};"PASS: $message"}
function Ready {for($j=0;$j -lt 35;$j++){try{if((Req '/api/v1/cities').StatusCode -eq 200){return}}catch{};if($p.HasExited){break};Start-Sleep -Milliseconds 250};throw 'Unable to start main host'}
function Login($n){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 $challenge=Req '/api/discovery/preview/challenge' 'POST' $session @{account=$n}
 if($challenge.StatusCode -ne 200){throw "Challenge failed: $($challenge.StatusCode)"}
 $c=$challenge.Content|ConvertFrom-Json
 $sign=Req '/api/discovery/preview/signin' 'POST' $session @{account=$n;challenge=$c.challenge;code=$c.sampleCode}
 if($sign.StatusCode -ne 200){throw "Sign-in failed: $($sign.StatusCode)"}
 $session
}
$p=StartApi
try {
 Ready
 Check ((Req '/api/v1/me').StatusCode -eq 401) 'Main API with no central session returns 401'
 $a=Login 1
 $b=Login 2
 $one=Req '/api/v1/me' 'GET' $a
 $two=Req '/api/v1/me' 'GET' $b
 Check ($one.StatusCode -eq 200 -and $two.StatusCode -eq 200 -and $one.Content -ne $two.Content) 'Two browser cookie sessions from existing sign-in reach distinct private profiles'
 Check (($one.Headers['Cache-Control'] -contains 'no-store')) 'Private profile is not cached'
 Check ((Req '/api/v1/me' GET $a $null $base 'Bearer invalid').StatusCode -eq 401) 'Malformed explicit authorization cannot fall back to valid browser cookie'
 Check ((Req '/api/v1/orders' GET $a).StatusCode -eq 200) 'Order history uses the central browser session'
 Check ((Req '/api/v1/me/wallet' GET $a).StatusCode -eq 200) 'Wallet read uses the same customer session'
 $nil=[guid]::NewGuid()
 Check ((Req "/api/v1/orders/$nil" GET $a).StatusCode -eq 404 -and (Req "/api/v1/payments/$nil" GET $a).StatusCode -eq 404 -and (Req "/api/v1/reservations/$nil" GET $a).StatusCode -eq 404) 'Unknown customer resources return private 404'
 Check ((Req '/api/v1/me/support/tickets' GET $a).StatusCode -in @(200,400)) 'Authenticated support endpoint reaches feature policy without host or schema error'
 Check ((Req '/api/v1/me/restaurant-invitations' GET $a).StatusCode -eq 200) 'Authenticated restaurant invitation path loads from V3 schema'
 Check ((Req "/api/v1/owner/restaurant-branches/$nil/model-settings/discovery/providers" GET $a).StatusCode -eq 401) 'Customer session cannot access owner model settings'
 Check ((Req '/api/v1/staff/check-ins' POST $a @{}).StatusCode -eq 401) 'Customer session cannot access staff check-in'
 Check ((Req '/api/v1/auth/session' DELETE $a $null 'http://example.invalid').StatusCode -eq 403) 'Wrong-origin browser mutation is rejected'
 Check ((Req '/api/v1/auth/session' DELETE $a).StatusCode -eq 204) 'Same-origin browser can revoke central session'
 Check ((Req '/api/v1/me' GET $a).StatusCode -eq 401 -and (Req '/api/v1/me' GET $b).StatusCode -eq 200) 'Revoked session stops working without affecting another customer'
}finally{if(!$p.HasExited){Stop-Process -Id $p.Id}}
$env:KAFE2_V3_WEB_LOCALDB='mismatch'
$p=StartApi
try { Check ($p.WaitForExit(6000) -and $p.ExitCode -ne 0) 'Mismatched isolated configuration refuses startup' }finally{if(!$p.HasExited){Stop-Process -Id $p.Id}}
Remove-Item Env:KAFE2_PHASE10_WEB_ACCEPTANCE,Env:KAFE2_PHASE10_WEB_DATABASE,Env:KAFE2_V3_WEB_LOCALDB
$p=StartApi
try {Ready; Check ((Req '/api/v1/me').StatusCode -eq 404) 'Private API is absent without explicit opt-in'}finally{if(!$p.HasExited){Stop-Process -Id $p.Id}}

