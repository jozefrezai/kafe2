[CmdletBinding()]
param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Only the current disposable preview DB is allowed'}
$base='http://127.0.0.1:5202'
$path=$base+'/api/discovery/preview'
function Check($condition,$text){if(!$condition){throw $text}}
function Api($session,$method,$leaf,$status,$body,$origin=$base){
 $p=@{Uri="$path$leaf";Method=$method;WebSession=$session;Headers=@{Origin=$origin};SkipHttpErrorCheck=$true;TimeoutSec=10}
 if($null -ne $body){$p.ContentType='application/json';$p.Body=$body|ConvertTo-Json -Compress}
 $r=Invoke-WebRequest @p
 Check ($r.StatusCode -eq $status) "$method $leaf -> $($r.StatusCode), expected $status"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
function Login($n){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 $c=Api $session POST '/challenge' 200 @{account=$n}
 Api $session POST '/signin' 200 @{account=$n;challenge=$c.challenge;code=$c.sampleCode}|Out-Null
 $session
}
function Sql([string]$Query){
  $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$Query)
  if($LASTEXITCODE){throw 'Synthetic notice fixture SQL failed'}
  ($r|Where-Object {$_.Trim()}) -join ''
}

$customer=Login 1
$root='http://127.0.0.1:5202';$staff=$root+'/api/discovery/ops'
function ManagerApi($session,$leaf,$status,$body){
 $r=Invoke-WebRequest -Method Post -Uri "$staff$leaf" -WebSession $session -Headers @{Origin=$root} -ContentType 'application/json' -Body ($body|ConvertTo-Json -Compress) -SkipHttpErrorCheck -TimeoutSec 10
 Check ($r.StatusCode -eq $status) "Notify test $leaf -> $($r.StatusCode), expected $status"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
$manager=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$owner=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
ManagerApi $manager '/signin' 200 @{role='Manager'}|Out-Null
ManagerApi $owner '/signin' 200 @{role='Owner'}|Out-Null
$leaf='/growth-v2/notify-test'
$req=@{action='fail';requestId=[Guid]::NewGuid()}
ManagerApi $anon $leaf 401 $req|Out-Null
ManagerApi $owner $leaf 403 $req|Out-Null
$off=ManagerApi $manager $leaf 409 $req
Check ($off.reason -eq 'Disabled') ("Unexpected disabled-case reason: "+$off.reason)
try{
 Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=11;"|Out-Null
 Api $customer POST '/growth-v2/notice' 200 @{channel=3;allow=$false;confirmed=$false}|Out-Null
 $none=ManagerApi $manager $leaf 409 $req
 Check ($none.reason -eq 'NoConsent') 'Revoked consent was ignored'
 Api $customer POST '/growth-v2/notice' 200 @{channel=3;allow=$true;confirmed=$true}|Out-Null
 $before=ManagerApi $manager $leaf 200 @{action='list'}
 $failure=ManagerApi $manager $leaf 200 $req
 $again=ManagerApi $manager $leaf 200 $req
 $after=ManagerApi $manager $leaf 200 @{action='list'}
 Check ($failure.state -eq 3 -and $again.costRial -eq 0 -and !$failure.live -and $failure.attempts -eq 1) 'Expected one local, no-cost simulated failure'
 Check (@($before.deliveries).Count+1 -eq @($after.deliveries).Count -and $null -eq $after.deliveries[0].PSObject.Properties['customerId']) 'Failure replay or privacy check failed'
 Check ((Sql "SELECT COUNT(*) FROM v2.GrowthDeliveries WHERE EventKey LIKE 'preview:provider-failure:%' AND (SentUtc IS NOT NULL OR CostRial>0 OR ProviderReceiptDigest IS NOT NULL);") -eq '0') 'Simulated failure used a provider or cost money'
}finally{
 Api $customer POST '/growth-v2/notice' 200 @{channel=3;allow=$false;confirmed=$false}|Out-Null
 Sql 'UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=11;'|Out-Null
}
'PASS failure is blocked after opt-out and, with explicit synthetic consent, recorded once without provider, receipt, identity exposure or charge.'
