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
$e='/growth-v2/preferences'
Api $anon POST $e 401 @{action='list'}|Out-Null
Api $one POST $e 409 @{action='list'}|Out-Null
$area=[Guid]::NewGuid().ToString('D')
$slug='scope-'+[Guid]::NewGuid().ToString('N').Substring(0,8)
try{
 Sql "DECLARE @city uniqueidentifier=(SELECT TOP(1) CityId FROM dbo.Branches ORDER BY Id); INSERT v2.LocalAreas(Id,CityId,Kind,Name,Slug,Enabled) VALUES('$area',@city,2,'Sample growth area','$slug',1); UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=11;"|Out-Null
 Api $one POST $e 403 @{action='list'} 'http://invalid.local'|Out-Null
 $value=@{action='save';area=$area;radius=250;quietFrom='22:00:00';quietUntil='06:00:00';dailyLimit=2;consent=$true}
 $unsafe=$value.Clone();$unsafe.consent=$false
 Api $one POST $e 400 $unsafe|Out-Null
 $unsafe=$value.Clone();$unsafe.quietUntil=$unsafe.quietFrom
 Api $one POST $e 400 $unsafe|Out-Null
 $unsafe=$value.Clone();$unsafe.radius=1
 Api $one POST $e 400 $unsafe|Out-Null
 Api $one POST $e 200 $value|Out-Null
 $a=Api $one POST $e 200 @{action='list'}
 $b=Api $two POST $e 200 @{action='list'}
 Check ($a.own.savedAreaId -eq $area -and $a.own.radiusMeters -eq 250 -and $a.own.quietFrom -like '22:00*' -and !$b.own) 'Area or privacy not respected'
 Api $one POST $e 200 @{action='clear'}|Out-Null
 $a=Api $one POST $e 200 @{action='list'}
 Check (!$a.own) 'Preference was not cleared'
 Check ((Sql 'SELECT COUNT(*) FROM v2.GrowthDeliveries;') -eq '0') 'Saving area caused a delivery'
}finally{
 Sql 'UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=11;'|Out-Null
}
'PASS consent required to save preferences; radius/quiet-hour validation, distinct accounts, clear, and no outbound delivery.'
