
param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '\AKafe2_Demo_[a-f0-9]{12}\z' -or $Database -cne $env:KAFE2_WEB_SANDBOX){throw 'Only current isolated preview DB is allowed'}
$base='http://127.0.0.1:5202';$ops="$base/api/discovery/ops";$venue="$base/api/discovery/preview/growth-v2/venue"
function Api($session,$path,$status,$body){
 $r=Invoke-WebRequest "$ops$path" -Method Post -WebSession $session -Headers @{Origin=$base} -ContentType 'application/json' -Body ($body|ConvertTo-Json -Compress -Depth 8) -SkipHttpErrorCheck -TimeoutSec 12
 if($r.StatusCode -ne $status){throw "$path got $($r.StatusCode), expected $status"}
 if($r.Headers.'Content-Type' -match 'json'){return ($r.Content|ConvertFrom-Json)}
}
function Login($role,$alias=1){
 $s=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 $null=Api $s '/signin' 200 @{role=$role;alias=$alias}
 return $s
}
function Need($ok,$msg){if(!$ok){throw $msg}}
$one=Login 'owner';$two=Login 'owner' 2;$manager=Login 'manager'
$a=(Invoke-RestMethod "$ops/dashboard" -WebSession $one).branches[0].id
$b=(Invoke-RestMethod "$ops/dashboard" -WebSession $two).branches[0].id
Need ($a -and $b -and $a -ne $b) 'Two owner branches required'
$a=[Guid]::Parse($a).ToString('D');$b=[Guid]::Parse($b).ToString('D')
$here='/growth-v2/owner'
$null=Api $one $here 409 @{action='service-list';branchId=$a}
$null=Api $two $here 404 @{action='service-list';branchId=$a}
$null=Api $manager $here 403 @{action='service-list';branchId=$a}
$prepare=@"
SET NOCOUNT ON;
DECLARE @m uniqueidentifier=(SELECT TOP(1) Id FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%' ORDER BY Id);
IF @m IS NULL THROW 51512,'Preview manager missing',1;
DECLARE @city uniqueidentifier=(SELECT CityId FROM dbo.Branches WHERE Id='$a');
DECLARE @role uniqueidentifier=(SELECT TOP(1) RoleId FROM dbo.ScopedRoleAssignments WHERE UserId=@m AND CityId=@city AND BranchId IS NULL ORDER BY RoleId);
IF @role IS NULL THROW 51513,'Preview city role missing',1;
IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Media.Review') INSERT dbo.Permissions([Key]) VALUES('Media.Review');
IF NOT EXISTS(SELECT 1 FROM dbo.RolePermissions WHERE RoleId=@role AND PermissionKey='Media.Review')
 INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES(@role,'Media.Review');
UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=@m WHERE Feature IN (9,10);
DECLARE @tariff uniqueidentifier=(SELECT TOP(1) t.Id FROM v2.AdvertisingTariffs t JOIN v2.AdvertisingPlacements p ON p.Id=t.PlacementId
 WHERE p.CityId=@city AND t.Billing=2 AND p.Enabled=1 ORDER BY t.Id);
IF @tariff IS NULL THROW 51514,'Fixture advertising tariff missing',1;
INSERT v2.AdvertisingFlights(Id,BranchId,TariffId,StartsUtc,EndsUtc,BudgetRial,SpentRial,Enabled)
 VALUES(NEWID(),'$a',@tariff,DATEADD(hour,-1,SYSUTCDATETIME()),DATEADD(hour,2,SYSUTCDATETIME()),16000,0,1),
 (NEWID(),'$b',@tariff,DATEADD(hour,-1,SYSUTCDATETIME()),DATEADD(hour,2,SYSUTCDATETIME()),17000,17000,1),
 (NEWID(),'$b',@tariff,DATEADD(hour,1,SYSUTCDATETIME()),DATEADD(hour,2,SYSUTCDATETIME()),16000,0,1);
"@
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q $prepare
if($LASTEXITCODE){throw 'Synthetic feature fixture failed'}
$v=Invoke-RestMethod "$venue/$a";$w=Invoke-RestMethod "$venue/$b"
Need ($v.sponsored -eq $true -and $w.sponsored -eq $false -and $null -eq $v.PSObject.Properties['budgets']) 'Sponsored eligibility or privacy is wrong'
$id=[guid]::NewGuid()
$draft=@{id=$id;name='Synthetic API service';priceRial=50000;leadMinutes=15;capacity=2}
$bad=$draft.Clone();$bad.capacity=0
$null=Api $one $here 400 @{action='service-create';branchId=$a;service=$bad}
$r=Api $one $here 200 @{action='service-create';branchId=$a;service=$draft}
$replay=Api $one $here 200 @{action='service-create';branchId=$a;service=$draft}
Need (!$r.enabled -and $r.revision -eq 1 -and $replay.replayed) 'New service must be disabled and replay safe'
$null=Api $two $here 404 @{action='service-toggle';branchId=$b;service=@{id=$id;enabled=$true}}
Need ($id -notin @((Invoke-RestMethod "$venue/$a").services.id)) 'Inactive service reached customer'
$null=Api $one $here 200 @{action='service-toggle';branchId=$a;service=@{id=$id;enabled=$true}}
$old=(Invoke-RestMethod "$venue/$a").services|Where-Object id -eq $id
Need ($old.priceRial -eq 50000 -and $old.selected -eq $false) 'Customer must see correct service without preselection'
$draft.priceRial=62000;$draft.expectedRevision=1
$r=Api $one $here 200 @{action='service-revise';branchId=$a;service=$draft}
$null=Api $one $here 409 @{action='service-revise';branchId=$a;service=$draft}
$new=(Invoke-RestMethod "$venue/$a").services|Where-Object id -eq $id
Need ($r.revision -eq 2 -and $new.priceRial -eq 62000) 'Revision not effective for new quotes'
$sql="SET NOCOUNT ON;SELECT COUNT(*) FROM v2.OptionalServiceTerms WHERE ServiceId='$id' AND ((Revision=1 AND PriceRial=50000 AND EffectiveUntilUtc IS NOT NULL) OR (Revision=2 AND PriceRial=62000 AND EffectiveUntilUtc IS NULL));"
$history=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q $sql
Need (!$LASTEXITCODE -and $history.Trim() -eq '2') 'Prior terms were not kept unchanged'
$null=Api $one $here 200 @{action='service-toggle';branchId=$a;service=@{id=$id;enabled=$false}}
Need ($id -notin @((Invoke-RestMethod "$venue/$a").services.id)) 'Disabled service visible'
'PASS: owner-only service list, create-off, replay, invalid capacity, activation, mandatory no preselection, revision history, stale-write rejection, disable. Active ad marked; future or exhausted ad not shown to customer.'
