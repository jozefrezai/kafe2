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
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw 'Synthetic CMS fixture SQL failed'}
 @($r|Where-Object {$_.Trim()})
}

function Owner([int]$alias){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 Api $session '/signin' 200 @{role='owner';alias=$alias}|Out-Null
 $session
}
$lookup="SELECT CONVERT(varchar(36),s.RoleId) FROM dbo.ScopedRoleAssignments s JOIN dbo.AspNetUsers u ON u.Id=s.UserId WHERE u.UserName LIKE 'PREVIEW-MANAGER-%' AND s.CityId IS NOT NULL AND s.BranchId IS NULL;"
$old=@(Sql $lookup)
$manager=Login 'manager';$a=Owner 1;$b=Owner 2
$new=@(Sql $lookup|Where-Object {$_ -notin $old})
Need ($new.Count -eq 1 -and $new[0] -match '^[a-fA-F0-9-]{36}$') 'Fresh city manager not identifiable'
$role=[guid]::Parse($new[0]).ToString('D')
$ad=Invoke-RestMethod "$path/dashboard" -WebSession $a
$bd=Invoke-RestMethod "$path/dashboard" -WebSession $b
$branch=$ad.branches[0].id;$foreign=$bd.branches[0].id
Need ($branch -and $foreign -and $branch -ne $foreign) 'Two separate test branches required'
$p='/growth-v2/media'
Api $a $p 409 @{action='list';branchId=$branch}|Out-Null
try{
 Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=9;"|Out-Null
 Api $a $p 400 @{action='draft';branchId=$branch;kind=2;alt='Invalid video without duration'}|Out-Null
 Api $b $p 404 @{action='draft';branchId=$branch;kind=1;alt='Unauthorized photo'}|Out-Null
 $sample='Synthetic-photo-'+[Guid]::NewGuid().ToString('N').Substring(0,8)
 $draft=Api $a $p 200 @{action='draft';branchId=$branch;kind=1;alt=$sample}
 Need ($draft.status -eq 'Pending' -and $draft.id) 'Expected pending metadata'
 $public=Invoke-RestMethod "$base/api/discovery/preview/growth-v2/venue/$branch"
 Need (@($public.media|Where-Object alternativeText -eq $sample).Count -eq 0) 'Unreviewed media reached public response'
 Api $a $p 403 @{action='review';branchId=$branch;asset=$draft.id;approve=$true}|Out-Null
 Api $manager $p 404 @{action='review';branchId=$branch;asset=$draft.id;approve=$true}|Out-Null
 Sql "IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Media.Review') INSERT dbo.Permissions([Key]) VALUES('Media.Review'); INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES('$role','Media.Review');"|Out-Null
 Api $manager $p 404 @{action='review';branchId=$foreign;asset=$draft.id;approve=$true}|Out-Null
 $accepted=Api $manager $p 200 @{action='review';branchId=$branch;asset=$draft.id;approve=$true}
 $again=Api $manager $p 200 @{action='review';branchId=$branch;asset=$draft.id;approve=$true}
 Need ($accepted.status -eq 'Approved' -and $again.status -eq 'Replayed') 'Scoped review did not persist exactly once'
 $public=Invoke-RestMethod "$base/api/discovery/preview/growth-v2/venue/$branch"
 $m=@($public.media|Where-Object alternativeText -eq $sample)
 Need ($m.Count -eq 1 -and $null -eq $m[0].PSObject.Properties['storageKey']) 'Public media metadata missing or private path exposed'
}finally{
 Sql "DELETE FROM dbo.RolePermissions WHERE RoleId='$role' AND PermissionKey='Media.Review'; UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=9;"|Out-Null
}
'PASS scoped owner media draft, independent city manager review and replay, no unreviewed metadata or storage path exposed.'
