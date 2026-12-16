[CmdletBinding()]
param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Only current isolated preview DB is allowed'}
$base='http://127.0.0.1:5202'
$path=$base+'/api/discovery/ops'
function Need($condition,$text){if(!$condition){throw $text}}
function Api($session,$leaf,$status,$body,$origin=$base){
 $p=@{Uri="$path$leaf";Method='Post';WebSession=$session;Headers=@{Origin=$origin};ContentType='application/json';Body=($body|ConvertTo-Json -Compress -Depth 12);SkipHttpErrorCheck=$true;TimeoutSec=10}
 $r=Invoke-WebRequest @p
 Need ($r.StatusCode -eq $status) "POST $leaf -> $($r.StatusCode), expected $status"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
function Login($n){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 Api $session '/signin' 200 @{role=$n}|Out-Null
 $session
}
function Sql([string]$q){
 $r=sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw 'Synthetic CMS fixture SQL failed'}
 @($r|Where-Object {$_.Trim()})
}
$lookup="SELECT CONVERT(varchar(36),s.RoleId) FROM dbo.ScopedRoleAssignments s JOIN dbo.AspNetUsers u ON u.Id=s.UserId WHERE u.UserName LIKE 'PREVIEW-MANAGER-%' AND s.CityId IS NOT NULL AND s.BranchId IS NULL;"
$old=@(Sql $lookup)
$manager=Login 'manager'
$owner=Login 'owner'
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$new=@(Sql $lookup|Where-Object {$_ -notin $old})
Need ($new.Count -eq 1 -and $new[0] -match '^[a-fA-F0-9-]{36}$') 'Fresh city permission scope not identifiable'
$granted=[guid]::Parse($new[0]).ToString('D')
$endpoint='/growth-v2/content'
Api $anon $endpoint 401 @{action='list';kind='theme'}|Out-Null
Api $manager $endpoint 403 @{action='list';kind='theme'}|Out-Null
Api $owner $endpoint 403 @{action='list';kind='theme'}|Out-Null
try{
 Sql "IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Content.Publish') INSERT dbo.Permissions([Key]) VALUES('Content.Publish'); INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES('$granted','Content.Publish');"|Out-Null
 Api $manager $endpoint 403 @{action='list';kind='theme'} 'http://invalid.local'|Out-Null
 Api $manager $endpoint 400 @{action='draft';kind='theme';payload=@{primary='#EEEEEE';background='#FFFFFF';text='#EEEEEE'}}|Out-Null
 Api $manager $endpoint 400 @{action='draft';kind='page';payload=@{title='<b>invalid</b>'}}|Out-Null
 $a=Api $manager $endpoint 200 @{action='draft';kind='theme';payload=@{primary='#006552';background='#FFFFFF';text='#142C26';radius=16;font='Vazirmatn'}}
 $b=Api $manager $endpoint 200 @{action='draft';kind='theme';payload=@{primary='#272E4F';background='#FAFAFA';text='#202020';radius=20}}
 Need ($a.id -ne $b.id -and $b.revision -gt $a.revision) 'Separate draft versions missing'
 Api $manager $endpoint 404 @{action='publish';kind='page';revision=$a.id}|Out-Null
 Api $manager $endpoint 200 @{action='publish';kind='theme';revision=$a.id}|Out-Null
 Api $manager $endpoint 200 @{action='publish';kind='theme';revision=$b.id}|Out-Null
 Api $manager $endpoint 200 @{action='publish';kind='theme';revision=$a.id}|Out-Null
 $x=Api $manager $endpoint 200 @{action='list';kind='theme'}
 $active=@($x.versions|Where-Object published)
 Need ($active.Count -eq 1 -and $active[0].id -eq $a.id) 'Rollback did not restore the prior published version'
}finally{
 Sql "DELETE FROM dbo.RolePermissions WHERE RoleId='$granted' AND PermissionKey='Content.Publish';"|Out-Null
}
'PASS CMS allowed only the explicitly granted city manager, rejected low contrast and markup, saved two drafts and restored exactly one prior version.'

