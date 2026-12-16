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
Api $anon POST '/growth-v2/invite' 401 @{action='issue'}|Out-Null
$one=Login 1
$two=Login 2
Api $one POST '/growth-v2/invite' 409 @{action='issue'}|Out-Null
if((Sql 'SELECT CONVERT(int,Enabled) FROM v2.FeatureActivations WHERE Feature=4;') -ne '0'){throw 'Referral feature is not initially off'}
if((Sql "SELECT COUNT(*) FROM v2.RewardPrograms WHERE Code='referral-attribution-v2';") -ne '0'){throw 'Only a fresh invite fixture is supported'}
try{
 Sql "INSERT v2.RewardPrograms(Id,Code,Kind,BranchId,Enabled) VALUES(NEWID(),'referral-attribution-v2',4,NULL,1); UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=4;" | Out-Null
 Api $one POST '/growth-v2/invite' 403 @{action='issue'} 'http://invalid.local'|Out-Null
 $new=Api $one POST '/growth-v2/invite' 200 @{action='issue'}
 Check ($new.code -match '^K2-[A-F0-9]{12}$' -and $new.qrPng -like 'iVBOR*' -and $new.preview) 'No usable code/QR returned'
 $qr=$new.qrPath.Split('=')[1];$link=$new.link.Split('=')[1]
 Check ($qr.Length -eq 40 -and $link.Length -eq 40 -and $link -ne $qr) 'Invite channels are not separate'
 Api $one POST '/growth-v2/invite' 400 @{action='code';value=$new.code}|Out-Null
 Api $two POST '/growth-v2/invite' 400 @{action='qr';value='bad'}|Out-Null
 Api $two POST '/growth-v2/invite' 200 @{action='qr';value="K2Q-$qr"}|Out-Null
 Api $two POST '/growth-v2/invite' 200 @{action='link';value=$link}|Out-Null
 $mine=Api $one GET '/growth-v2' 200 $null
 $theirs=Api $two GET '/growth-v2' 200 $null
 Check (@($mine.referralCodes).Count -eq 1 -and @($theirs.referralCodes).Count -eq 0) 'Invitation code escaped its owner'
 Check ($null -eq $mine.referralCodes[0].PSObject.Properties['qrTokenDigest']) 'Hashed private QR token was exposed'
 Check ((Sql 'SELECT CONCAT(COUNT(*),''|'',MAX(CONVERT(int,Channel))) FROM v2.ReferralAttributions;') -eq '1|3') 'QR channel was not recorded once'
 Check ((Sql 'SELECT COUNT(*) FROM v2.GiftCredits;') -eq '0') 'Unexpected credit from invitation only'
}finally{
 Sql 'UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=4;'|Out-Null
}
'PASS invite is sandbox-only and authenticated; QR and link tokens separate; self-referral blocked; persistence tracks one QR attribution, replay adds no row or reward.'
