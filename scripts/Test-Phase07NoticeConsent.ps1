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
  $r=sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$Query)
  if($LASTEXITCODE){throw 'Synthetic notice fixture SQL failed'}
  ($r|Where-Object {$_.Trim()}) -join ''
}
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
Api $anon POST '/growth-v2/notice' 401 @{channel=2;allow=$true;confirmed=$true}|Out-Null
$one=Login 1
$two=Login 2
Api $one POST '/growth-v2/notice' 409 @{channel=2;allow=$true;confirmed=$true}|Out-Null
if((Sql 'SELECT CONVERT(int,Enabled) FROM v2.FeatureActivations WHERE Feature=11;') -ne '0'){throw 'Notice feature is not initially off'}
try{
 Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=11;"|Out-Null
 Api $one POST '/growth-v2/notice' 403 @{channel=2;allow=$true;confirmed=$true} 'http://invalid.local'|Out-Null
 Api $one POST '/growth-v2/notice' 400 @{channel=2;allow=$true;confirmed=$false}|Out-Null
 Api $one POST '/growth-v2/notice' 400 @{channel=99;allow=$true;confirmed=$true}|Out-Null
 Api $one POST '/growth-v2/notice' 200 @{channel=2;allow=$true;confirmed=$true;customerId='a0000000-0000-0000-0000-000000000001'}|Out-Null
 $my=Api $one GET '/growth-v2' 200 $null
 $other=Api $two GET '/growth-v2' 200 $null
 Check (@($my.consent).Count -eq 1 -and $my.consent[0].channel -eq 2 -and $my.consent[0].active) 'Own email consent is not separately active'
 Check (@($other.consent).Count -eq 0) 'Other customer sees or received the consent'
 Api $one POST '/growth-v2/notice' 200 @{channel=2;allow=$false;confirmed=$false}|Out-Null
 Api $one POST '/growth-v2/notice' 200 @{channel=2;allow=$false;confirmed=$false}|Out-Null
 $my=Api $one GET '/growth-v2' 200 $null
 Check (!$my.consent[0].active) 'Revocation was not reflected'
 Check ((Sql 'SELECT COUNT(*) FROM v2.GrowthDeliveries;') -eq '0') 'Consent changed message delivery rows'
}finally{
 Sql 'UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=11;'|Out-Null
}
'PASS consent denied when disabled, unauthenticated, foreign-origin, invalid or not explicitly opted in; distinct second account unaffected; opt-out idempotent; no delivery created.'

