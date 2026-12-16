[CmdletBinding()]
param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Only current isolated preview DB is allowed'}
$base='http://127.0.0.1:5202'
$customer='/api/discovery/preview'
$staff='/api/discovery/ops'
function Need($condition,$text){if(!$condition){throw $text}}
function Api($session,$leaf,$status,$body,$origin=$base){
 $p=@{Uri=$base+$leaf;Method='Post';WebSession=$session;Headers=@{Origin=$origin};ContentType='application/json';Body=($body|ConvertTo-Json -Compress -Depth 12);SkipHttpErrorCheck=$true;TimeoutSec=10}
 $r=Invoke-WebRequest @p
 Need ($r.StatusCode -eq $status) "POST $leaf ($($body.action)) -> $($r.StatusCode), expected $status"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
function Login($n){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 if($n -is [string]){Api $session "$staff/signin" 200 @{role=$n}|Out-Null}
 else{
  $c=Api $session "$customer/challenge" 200 @{account=$n}
  Api $session "$customer/signin" 200 @{account=$n;challenge=$c.challenge;code=$c.sampleCode}|Out-Null
 }
 $session
}
function Sql([string]$q){
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw ("Synthetic support fixture SQL failed: "+($r -join " "))}
 @($r|Where-Object {$_.Trim()})
}
$lookup="SELECT CONVERT(varchar(36),Id) FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%';"
$old=@(Sql $lookup)
$manager=Login 'manager'
$owner=Login 'owner'
$one=Login 1
$two=Login 2
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$new=@(Sql $lookup|Where-Object {$_ -notin $old})
Need ($new.Count -eq 1 -and $new[0] -match '^[a-fA-F0-9-]{36}$') 'Fresh manager not identifiable'
$user=[guid]::Parse($new[0]).ToString('D')
$role=[Guid]::NewGuid().ToString('D')
$assignment=[Guid]::NewGuid().ToString('D')
$ce="$customer/growth-v2/chat";$se="$staff/growth-v2/chat"
Api $anon $ce 401 @{action='open';subject='Fixture'}|Out-Null
Api $one $ce 409 @{action='open';subject='Fixture'}|Out-Null
Need ((Sql 'SELECT CONVERT(int,Enabled) FROM v2.FeatureActivations WHERE Feature=12;') -eq '0') 'Chat is not initially off'
try{
 Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId='$user' WHERE Feature=12;" | Out-Null
 Api $manager $se 403 @{action='queue'}|Out-Null
 Api $owner $se 403 @{action='queue'}|Out-Null
 Api $one $ce 403 @{action='queue'}|Out-Null
 Api $one $ce 403 @{action='open';subject='Fixture'} 'http://invalid.local'|Out-Null
 $th=Api $one $ce 200 @{action='open';subject='Synthetic support fixture'}
 Need ($th.id -match '^[a-fA-F0-9-]{36}$') 'Invalid support ID'
 $thread=[guid]::Parse($th.id).ToString('D')
 $secretText='fixture-text-not-persisted-as-cleartext'
 Api $one $ce 200 @{action='reply';thread=$thread;message=$secretText}|Out-Null
 Api $two $ce 404 @{action='read';thread=$thread}|Out-Null
 Api $two $ce 404 @{action='reply';thread=$thread;message='Do not record'}|Out-Null
 Need ((Sql "SELECT COUNT(*) FROM v2.GrowthSupportMessages WHERE ThreadId='$thread' AND CHARINDEX('$secretText',CONVERT(varchar(max),ProtectedBody))>0;") -eq '0') 'Cleartext stored'
 Sql "IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Support.Reply') INSERT dbo.Permissions([Key]) VALUES('Support.Reply'); INSERT dbo.AspNetRoles(Id) VALUES('$role'); INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES('$role','Support.Reply'); INSERT dbo.ScopedRoleAssignments(Id,UserId,RoleId,CityId,BranchId) VALUES('$assignment','$user','$role',NULL,NULL);" | Out-Null
 $queue=Api $manager $se 200 @{action='queue'}
 Need ($thread -in @($queue.pending.id)) 'Authorized queue did not include thread'
 $read=Api $manager $se 200 @{action='read';thread=$thread}
 Need (@($read.messages).Count -eq 1 -and $read.messages[0].text -eq $secretText) 'Authorized decryption failed'
 Api $one $ce 403 @{action='route';thread=$thread;team='billing'}|Out-Null
 Api $owner $se 403 @{action='route';thread=$thread;team='billing'}|Out-Null
 Api $manager $se 400 @{action='route';thread=$thread;team='unknown'}|Out-Null
 $first=Api $manager $se 200 @{action='route';thread=$thread;team='billing'}
 $again=Api $manager $se 200 @{action='route';thread=$thread;team='billing'}
 Need ($first.status -eq 'Routed' -and $again.status -eq 'Replayed') 'Duplicate routing was not suppressed'
 $billing=Api $manager $se 200 @{action='queue';team='billing'}
 $booking=Api $manager $se 200 @{action='queue';team='booking'}
 Need (($thread -in @($billing.pending.id)) -and ($thread -notin @($booking.pending.id))) 'Team scope filter wrong'
 Need ((Sql "SELECT COUNT(*) FROM v2.SupportRoutingPreview WHERE ThreadId='$thread';") -eq '1') 'Duplicate routing record'
 Api $two $ce 404 @{action='read';thread=$thread}|Out-Null
 'PASS support routing accepted authorized staff only, rejects invalid team, preserves private chat and appends exactly one routing record.'
 Api $manager $se 200 @{action='reply';thread=$thread;message='Synthetic manager reply'}|Out-Null
 Api $manager $se 200 @{action='close';thread=$thread}|Out-Null
 Api $manager $se 409 @{action='route';thread=$thread;team='booking'}|Out-Null
 Api $one $ce 409 @{action='reply';thread=$thread;message='Should be rejected'}|Out-Null
 $read=Api $one $ce 200 @{action='read';thread=$thread}
 Need (@($read.messages).Count -eq 2) 'Expected two private messages and no unauthorized/closed replies'
}finally{
 Sql "UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=12; DELETE FROM dbo.ScopedRoleAssignments WHERE Id='$assignment'; DELETE FROM dbo.RolePermissions WHERE RoleId='$role' AND PermissionKey='Support.Reply'; DELETE FROM dbo.AspNetRoles WHERE Id='$role'; UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=12;"|Out-Null
}
'PASS private chat opened, written, encrypted, read and closed; another customer, unauthorized staff, anonymous and foreign origin denied; no reply after closure.'

