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

$owner=Login 'owner'
$manager=Login 'manager'
$local=Invoke-RestMethod -Uri "$path/dashboard" -WebSession $owner
Need (@($local.branches).Count -gt 0) 'No synthetic owner branches'
$own=[guid]::Parse($local.branches[0].id).ToString('D')
$foreign=@(Sql "SELECT TOP 1 CONVERT(varchar(36),b.Id) FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.OwnerId<>(SELECT q.OwnerId FROM dbo.Branches p JOIN dbo.Businesses q ON q.Id=p.BusinessId WHERE p.Id='$own') ORDER BY b.Id;")
Need ($foreign.Count -eq 1) 'Expected a separate owner in disposable fixture'
$foreign=[guid]::Parse($foreign[0]).ToString('D')
$sc=@(Sql "SELECT CONCAT(CONVERT(varchar(36),b.CityId),'|',CONVERT(varchar(36),z.OwnerId)) FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE b.Id='$own';")
Need ($sc.Count -eq 1) 'Fixture owner and city unavailable'
$pair=$sc[0].Split('|')
$city=[guid]::Parse($pair[0]).ToString('D');$ownerId=[guid]::Parse($pair[1]).ToString('D')
$festival=[Guid]::NewGuid().ToString('D')
$e='/growth-v2/owner'
Api $manager $e 403 @{action='list';branchId=$own}|Out-Null
Api $owner $e 404 @{action='list';branchId=$foreign}|Out-Null
Api $owner $e 403 @{action='list';branchId=$own} 'http://invalid.local'|Out-Null
$raw=Api $owner $e 200 @{action='list';branchId=$own}
Need (!$raw.clubOn -and !$raw.festivalsOn) 'Expected owner features to start disabled'
try{
 Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId='$ownerId' WHERE Feature IN(2,7); INSERT v2.FestivalCampaigns(Id,CityId,Slug,StartsUtc,EndsUtc,MinimumOrderRial,CommissionReductionBasisPoints,BudgetRial,UsedRial,Enabled) VALUES('$festival','$city','fixture-$festival',DATEADD(day,-1,SYSUTCDATETIME()),DATEADD(day,7,SYSUTCDATETIME()),500000,100,1500000,0,1);"|Out-Null
 $payload=@{action='club';branchId=$own;requestId=[Guid]::NewGuid();kind=1;visits=5;giftRial=100000;giftDays=30;from=[DateTimeOffset]::UtcNow.AddMinutes(5);until=[DateTimeOffset]::UtcNow.AddDays(28)}
 $invalid=$payload.Clone();$invalid.giftRial=0
 Api $owner $e 400 $invalid|Out-Null
 $cross=$payload.Clone();$cross.branchId=$foreign
 Api $owner $e 404 $cross|Out-Null
 $created=Api $owner $e 200 $payload
 $replay=Api $owner $e 200 $payload
 Need ($created.status -eq 'Created' -and $replay.status -eq 'Replayed' -and $created.program -eq $replay.program) 'Club save was not idempotent'
 $request=Api $owner $e 200 @{action='festival-request';branchId=$own;festival=$festival}
 Need ($request.status -eq 'Requested') 'Festival request missing'
 $agree=Api $owner $e 200 @{action='festival-decision';branchId=$own;festival=$festival;accepted=$true}
 Need ($agree.status -eq 'Approved') 'Owner did not confirm the festival'
 $ownList=Api $owner $e 200 @{action='list';branchId=$own}
 Need ($created.program -in @($ownList.plans.id) -and $festival -in @($ownList.festivals.id)) 'Saved plans missing from own branch'
 Need ((Sql 'SELECT COUNT(*) FROM v2.GiftCredits;') -eq '0') 'Configuration unexpectedly issued financial credit'
}finally{
 Sql 'UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature IN(2,7);'|Out-Null
}
'PASS branch scopes separated; club replay and invalid gift verified; owner requested and approved an isolated festival; no gift issued.'
