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
$lookup="SELECT CONVERT(varchar(36),Id) FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%';"
$old=@(Sql $lookup)
$manager=Login 'manager';$a=Owner 1;$b=Owner 2
$new=@(Sql $lookup|Where-Object {$_ -notin $old})
Need ($new.Count -eq 1 -and $new[0] -match '^[a-fA-F0-9-]{36}$') 'Fresh manager not identifiable'
$user=[guid]::Parse($new[0]).ToString('D')
$ad=Invoke-RestMethod "$path/dashboard" -WebSession $a
$bd=Invoke-RestMethod "$path/dashboard" -WebSession $b
$branch=[guid]::Parse($ad.branches[0].id).ToString('D');$other=[guid]::Parse($bd.branches[0].id).ToString('D')
Need ($branch -ne $other) 'Different fixture branches required'
$city=[guid]::Parse(@(Sql "SELECT CONVERT(varchar(36),CityId) FROM dbo.Branches WHERE Id='$branch';")[0]).ToString('D')
$grant=[guid]::NewGuid().ToString('D');$role=[guid]::NewGuid().ToString('D');$id1=[guid]::NewGuid().ToString('D');$id2=[guid]::NewGuid().ToString('D')
$p='/growth-v2/risk'
Api $a $p 403 @{action='list';branchId=$branch}|Out-Null
Api $manager $p 404 @{action='list';branchId=$branch}|Out-Null
try{
 Sql "IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Risk.Review') INSERT dbo.Permissions([Key]) VALUES('Risk.Review'); INSERT dbo.AspNetRoles(Id) VALUES('$role'); INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES('$role','Risk.Review'); INSERT dbo.ScopedRoleAssignments(Id,UserId,RoleId,CityId,BranchId) VALUES('$grant','$user','$role',NULL,'$branch');"|Out-Null
 Api $manager $p 409 @{action='list';branchId=$branch}|Out-Null
 Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId='$user' WHERE Feature=14; INSERT v2.GrowthRiskObservations(Id,BranchId,SignalKey,RuleKey,Severity,RecordedUtc) VALUES('$id1','$branch','fixture-$id1','ad-invalid-ratio',2,SYSUTCDATETIME()),('$id2','$other','fixture-$id2','ad-invalid-ratio',2,SYSUTCDATETIME());"|Out-Null
 $mine=Api $manager $p 200 @{action='list';branchId=$branch}
 Need ($id1 -in @($mine.values.id) -and $id2 -notin @($mine.values.id) -and !$mine.autoBlock) 'Out-of-scope or automatic restriction present'
 Api $manager $p 404 @{action='list';branchId=$other}|Out-Null
 Api $manager $p 404 @{action='review';branchId=$branch;observation=$id2}|Out-Null
 $r=Api $manager $p 200 @{action='review';branchId=$branch;observation=$id1}
 Need ($r.reviewed -and !$r.autoBlock) 'Expected manual review only'
 $after=Api $manager $p 200 @{action='list';branchId=$branch}
 Need (($after.values|Where-Object id -eq $id1).reviewedUtc) 'Reviewed record missing'
}finally{
 Sql "DELETE FROM dbo.ScopedRoleAssignments WHERE Id='$grant'; DELETE FROM dbo.RolePermissions WHERE RoleId='$role' AND PermissionKey='Risk.Review'; DELETE FROM dbo.AspNetRoles WHERE Id='$role'; UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=14;"|Out-Null
}
'PASS manual risk review limited to the exactly permitted branch, unrelated observations excluded, no automatic block.'
