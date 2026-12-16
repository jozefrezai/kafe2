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

$one=Login 1
$two=Login 2
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$e='/growth-v2/birthday'
Api $anon POST $e 401 @{action='show'}|Out-Null
$before=Api $one POST $e 200 @{action='show'}
Check (!$before.feature -and !$before.active) 'Birthday preference unexpectedly on by default'
$input=@{action='save';month=12;day=30;consent=$true}
Api $one POST $e 409 $input|Out-Null
try{
 Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1)Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=3;"|Out-Null
 Api $one POST $e 403 $input 'http://invalid.local'|Out-Null
 Api $one POST $e 400 @{action='save';month=12;day=31;consent=$true}|Out-Null
 Api $one POST $e 400 @{action='save';month=12;day=30;consent=$false}|Out-Null
 $saved=Api $one POST $e 200 $input
 Check ($saved.active -and !$saved.rewardIssued) 'No reward should be issued from birthday setting'
 Check ((Sql 'SELECT COUNT(*) FROM v2.CustomerBirthdayConsent WHERE DATALENGTH(ProtectedMonthDay)>20;') -eq '1') 'Minimal birthday setting not encrypted'
 $me=Api $one POST $e 200 @{action='show'}
 $other=Api $two POST $e 200 @{action='show'}
 Check ($me.month -eq 12 -and $me.day -eq 30 -and !$other.active) 'Other account exposed or birthday invalid'
 Check ($null -eq $me.PSObject.Properties['year']) 'Year should not exist'
 Sql 'UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=3;'|Out-Null
 Api $one POST $e 200 @{action='clear'}|Out-Null
 $me=Api $one POST $e 200 @{action='show'}
 Check (!$me.active -and (Sql 'SELECT COUNT(*) FROM v2.CustomerBirthdayConsent;') -eq '0') 'Withdrawal should be allowed even with feature off'
}finally{
 Sql 'UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=3;'|Out-Null
}
'PASS birthday is default off, private Persian month/day only, verified consent and deletion even while off, invalid date rejected, no gift issued.'
