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

$lookup="SELECT CONVERT(varchar(36),Id) FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%';"
$old=@(Sql $lookup)
$manager=Login 'manager'
$marketer=Login 'marketer'
$owner=Login 'owner'
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$new=@(Sql $lookup|Where-Object {$_ -notin $old})
Need ($new.Count -eq 1 -and $new[0] -match '^[a-fA-F0-9-]{36}$') 'Fresh manager not identifiable'
$user=[guid]::Parse($new[0]).ToString('D')
$d=Invoke-RestMethod "$path/dashboard" -WebSession $owner
Need (@($d.branches).Count -gt 0) 'No synthetic owner branch'
$branch=[guid]::Parse($d.branches[0].id).ToString('D')
$city=[guid]::Parse(@(Sql "SELECT CONVERT(varchar(36),CityId) FROM dbo.Branches WHERE Id='$branch';")[0]).ToString('D')
$area=[Guid]::NewGuid().ToString('D');$slug='report-'+[Guid]::NewGuid().ToString('N').Substring(0,8)
function ResultsFor($session,$status,$query=''){
 $r=Invoke-WebRequest -Uri "$path/growth-v2/reports$query" -WebSession $session -SkipHttpErrorCheck -TimeoutSec 9
 Need ($r.StatusCode -eq $status) "Compare expected $status received $($r.StatusCode)"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
ResultsFor $anon 401|Out-Null
ResultsFor $marketer 403|Out-Null
$initial=ResultsFor $manager 200
Need (@($initial.cities).Count -eq 0 -and @($initial.rows).Count -eq 0) 'Ungraded regional manager obtained data'
$has=@(Sql "SELECT COUNT(*) FROM v2.BranchGeoProfiles WHERE BranchId='$branch';")[0]
Need ($has -eq '0') 'Comparison test requires an unassigned disposable branch'
try{
 Sql "INSERT v2.LocalAreas(Id,CityId,Kind,Name,Slug,Enabled) VALUES('$area','$city',2,'Synthetic region report area','$slug',1); INSERT v2.BranchGeoProfiles(BranchId,CityId,AreaId) VALUES('$branch','$city','$area'); INSERT v2.RegionalManagerScopes(ManagerId,AreaId,GrantedUtc) VALUES('$user','$area',DATEADD(minute,-1,SYSUTCDATETIME()));"|Out-Null
 ResultsFor $manager 404 '?city=22222222-2222-2222-2222-222222222222'|Out-Null
 ResultsFor $manager 400 "?city=$city&from=2025-01-01&until=2026-01-01"|Out-Null
 $region=ResultsFor $manager 200 "?city=$city&compare=true"
 Need (@($region.cities).Count -eq 1 -and @($region.rows).Count -eq 1 -and $region.rows[0].branchId -eq $branch) 'Regional aggregate not scoped'
 Need (@($region.past).Count -eq 1 -and !$region.heat.Count -and $region.minimumHeatCell -eq 5) 'Comparison or empty heatmap behavior wrong'
 $o=ResultsFor $owner 200 "?city=$city&compare=true"
 Need ($branch -in @($o.rows.branchId)) 'Owner lost access to own branch report'
}finally{
 Sql "DELETE FROM v2.RegionalManagerScopes WHERE ManagerId='$user' AND AreaId='$area'; DELETE FROM v2.BranchGeoProfiles WHERE BranchId='$branch' AND AreaId='$area'; DELETE FROM v2.LocalAreas WHERE Id='$area';"|Out-Null
}
'PASS regional manager sees one permitted city and branch in both periods, unauthorized routes are denied, and the empty heatmap preserves minimum-cell privacy.'
