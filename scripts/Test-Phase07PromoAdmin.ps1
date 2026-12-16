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

$lookup="SELECT CONVERT(varchar(36),s.RoleId) FROM dbo.ScopedRoleAssignments s JOIN dbo.AspNetUsers u ON u.Id=s.UserId WHERE u.UserName LIKE 'PREVIEW-MANAGER-%' AND s.CityId IS NOT NULL AND s.BranchId IS NULL;"
$old=@(Sql $lookup);$manager=Login 'manager';$owner=Login 'owner'
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$new=@(Sql $lookup|Where-Object {$_ -notin $old})
Need ($new.Count -eq 1 -and $new[0] -match '^[a-fA-F0-9-]{36}$') 'Fresh city permission scope not identifiable'
$granted=[guid]::Parse($new[0]).ToString('D')
$p='/growth-v2/promo'
Api $anon $p 401 @{action='list'}|Out-Null
Api $owner $p 403 @{action='list'}|Out-Null
Api $manager $p 403 @{action='list'}|Out-Null
try{
 Sql "IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Campaigns.Configure') INSERT dbo.Permissions([Key]) VALUES('Campaigns.Configure'); INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES('$granted','Campaigns.Configure');"|Out-Null
 Api $manager $p 403 @{action='list'} 'http://invalid.local'|Out-Null
 $req=@{action='preview';code=('SYN-'+[Guid]::NewGuid().ToString('N').Substring(0,8));from=[DateTimeOffset]::UtcNow.AddMinutes(60);until=[DateTimeOffset]::UtcNow.AddDays(14);fixedRial=10000;minimumRial=0;budgetRial=400000;siteBasis=6000;useLimit=25;customerLimit=2;sampleRial=100000}
 $invalid=$req.Clone();$invalid.siteBasis=10001
 Api $manager $p 400 $invalid|Out-Null
 $cross=$req.Clone();$cross.branch='11111111-1111-1111-1111-111111111111'
 Api $manager $p 404 $cross|Out-Null
 $quote=Api $manager $p 200 $req
 Need ($quote.quote -eq 'Accepted' -and $quote.customer -eq 90000 -and $quote.site -eq 6000 -and $quote.branch -eq 4000) 'Wrong financial quote'
 $req.action='create'
 $made=Api $manager $p 200 $req
 Need (!$made.enabled -and $made.id) 'New campaign not safely disabled'
 Api $manager $p 409 $req|Out-Null
 $on=Api $manager $p 200 @{action='toggle';id=$made.id;active=$true}
 $off=Api $manager $p 200 @{action='toggle';id=$made.id;active=$false}
 Need ($on.active -and !$off.active -and !$off.cancelledPriorReservations) 'Toggle handling wrong'
 Api $manager $p 404 @{action='toggle';id=[Guid]::NewGuid();active=$true}|Out-Null
 $list=Api $manager $p 200 @{action='list'}
 $row=$list.campaigns|Where-Object id -eq $made.id
 Need ($row -and !$row.enabled -and !$row.spentRial -and !$row.heldBudgetRial) 'Preview/config should not reserve or spend'
}finally{
 Sql "DELETE FROM dbo.RolePermissions WHERE RoleId='$granted' AND PermissionKey='Campaigns.Configure';"|Out-Null
}
'PASS scoped manager coupon preview 90000 customer/6000 site/4000 branch; invalid rate and out-of-scope branch rejected; draft OFF, toggle preserves commitments, no budget spent.'
