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
Need ($new.Count -eq 1 -and $new[0] -match '^[a-fA-F0-9-]{36}$') 'Fresh city role not identifiable'
$role=[guid]::Parse($new[0]).ToString('D')
$board=Invoke-RestMethod "$path/dashboard" -WebSession $owner
$branch=[guid]::Parse($board.branches[0].id).ToString('D')
$p='/growth-v2/ad-tariff'
Api $anon $p 401 @{action='list'}|Out-Null
Api $owner $p 403 @{action='list'}|Out-Null
Api $manager $p 403 @{action='list'}|Out-Null
try{
 Sql "IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Advertising.Configure') INSERT dbo.Permissions([Key]) VALUES('Advertising.Configure'); INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES('$role','Advertising.Configure');"|Out-Null
 $key='place-'+[guid]::NewGuid().ToString('N').Substring(0,8)
 $req=@{action='preview';code=$key;billing=2;unitRial=2000;attributions=60;from=[DateTimeOffset]::UtcNow.AddDays(1);confirmed=$false}
 $bad=$req.Clone();$bad.billing=7
 Api $manager $p 400 $bad|Out-Null
 $a=Api $manager $p 200 $req
 Need ($a.proposed -eq 2000 -and $null -eq $a.old) 'First tariff should have no prior value'
 $req.action='save'
 Api $manager $p 400 $req|Out-Null
 $req.confirmed=$true
 $saved=Api $manager $p 200 $req
 Need ($saved.revision -eq 1) 'First revision expected'
 $t=[guid]::Parse($saved.id).ToString('D')
 $flight=[guid]::NewGuid().ToString('D')
 Sql "INSERT v2.AdvertisingFlights(Id,BranchId,TariffId,StartsUtc,EndsUtc,BudgetRial,SpentRial,Enabled) VALUES('$flight','$branch','$t',DATEADD(day,2,SYSUTCDATETIME()),DATEADD(day,5,SYSUTCDATETIME()),100000,0,1);"|Out-Null
 $req.from=[DateTimeOffset]::UtcNow.AddDays(3);$req.unitRial=2500
 Api $manager $p 409 $req|Out-Null
 $req.from=[DateTimeOffset]::UtcNow.AddDays(6);$req.action='preview'
 $quote=Api $manager $p 200 $req
 Need ($quote.old -eq 2000 -and $quote.proposed -eq 2500 -and $quote.change -eq 500) 'Version price comparison wrong'
 $req.action='save'
 $next=Api $manager $p 200 $req
 Need ($next.revision -eq 2) 'No revision change'
 $visible=Api $manager $p 200 @{action='list'}
 $v1=$visible.rates|Where-Object {$_.code -eq $key -and $_.revision -eq 1}
 $v2=$visible.rates|Where-Object {$_.code -eq $key -and $_.revision -eq 2}
 Need ($v1.unitPriceRial -eq 2000 -and $v2.unitPriceRial -eq 2500 -and $v1.effectiveUntilUtc -eq $v2.effectiveFromUtc) 'Old tariff was overwritten or intervals overlap'
}finally{
 Sql "DELETE FROM dbo.RolePermissions WHERE RoleId='$role' AND PermissionKey='Advertising.Configure';"|Out-Null
}
'PASS authorized manager versioned city tariff, rejects overlap with booked ad, retains old price, valid preview delta checked.'
