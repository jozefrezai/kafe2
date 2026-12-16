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
$old=@(Sql $lookup)
$manager=Login 'manager'
$owner=Login 'owner'
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$new=@(Sql $lookup|Where-Object {$_ -notin $old})
Need ($new.Count -eq 1 -and $new[0] -match '^[a-fA-F0-9-]{36}$') 'Fresh city permission scope not identifiable'
$granted=[guid]::Parse($new[0]).ToString('D')
$x=@(Sql "SELECT CONCAT(CONVERT(varchar(36),CityId),'|',CONVERT(varchar(36),UserId)) FROM dbo.ScopedRoleAssignments WHERE RoleId='$granted';")
$pieces=$x[0].Split('|')
$city=[guid]::Parse($pieces[0]).ToString('D');$user=[guid]::Parse($pieces[1]).ToString('D')
$extra=[guid]::NewGuid().ToString('D')
$role=[guid]::NewGuid().ToString('D')
$slug='fixture-'+([guid]::NewGuid().ToString('N').Substring(0,8))
$p='/growth-v2/region'
Api $anon $p 401 @{action='list'}|Out-Null
Api $owner $p 403 @{action='list'}|Out-Null
Api $manager $p 403 @{action='list'}|Out-Null
try{
 Sql "IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Regions.Configure') INSERT dbo.Permissions([Key]) VALUES('Regions.Configure'); INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES('$granted','Regions.Configure');"|Out-Null
 $scope=Api $manager $p 200 @{action='list'}
 Need (!$scope.global -and @($scope.cities).Count -eq 1 -and $scope.cities[0].id -eq $city) 'City manager got ungranted cities'
 Api $manager $p 403 @{action='city';name='New city prohibited';zone='Asia/Tehran'}|Out-Null
 Api $manager $p 403 @{action='list'} 'http://invalid.local'|Out-Null
 Api $manager $p 404 @{action='area';cityId='22222222-2222-2222-2222-222222222222';name='Out of scope';slug=$slug;kind=2;lat=28.92;lon=50.84}|Out-Null
 $a=@{action='area';cityId=$city;name='Synthetic Neighborhood';slug=$slug;kind=2;lat=28.92;lon=50.84}
 $bad=$a.Clone();$bad.lat=91
 Api $manager $p 400 $bad|Out-Null
 $ok=Api $manager $p 200 $a
 $same=Api $manager $p 200 $a
 Need ($ok.status -eq 'Created' -and $same.status -eq 'Replayed' -and $ok.id -eq $same.id) 'Neighborhood replay failed'
 $conflict=$a.Clone();$conflict.lon=51
 Api $manager $p 409 $conflict|Out-Null
 Sql "INSERT dbo.AspNetRoles(Id) VALUES('$role'); INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES('$role','Regions.Configure'); INSERT dbo.ScopedRoleAssignments(Id,UserId,RoleId,CityId,BranchId) VALUES('$extra','$user','$role',NULL,NULL);"|Out-Null
 $n='Synthetic City '+$slug
 $made=Api $manager $p 200 @{action='city';name=$n;zone='Asia/Tehran'}
 Need ($made.status -eq 'Created') 'Global manager failed to register synthetic city'
 $scope=Api $manager $p 200 @{action='list'}
 Need ($scope.global -and $made.id -in @($scope.cities.id)) 'New city not accessible through globally authorized list'
}finally{
 Sql "DELETE FROM dbo.ScopedRoleAssignments WHERE Id='$extra'; DELETE FROM dbo.RolePermissions WHERE RoleId IN('$role','$granted') AND PermissionKey='Regions.Configure'; DELETE FROM dbo.AspNetRoles WHERE Id='$role';"|Out-Null
}
'PASS region role gates, scope, invalid coordinate, idempotent neighborhood and authorized creation of a new synthetic city.'
