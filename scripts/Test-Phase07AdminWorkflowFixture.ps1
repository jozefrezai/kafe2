
param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '\AKafe2_Demo_[a-f0-9]{12}\z' -or $Database -cne $env:KAFE2_WEB_SANDBOX){throw 'Only current isolated preview DB is allowed'}
$base='http://127.0.0.1:5202';$ops="$base/api/discovery/ops";$customer="$base/api/discovery/preview"
function Api($session,$url,$code,$body){
 $r=Invoke-WebRequest $url -Method Post -WebSession $session -Headers @{Origin=$base} -ContentType 'application/json' -Body ($body|ConvertTo-Json -Compress -Depth 10) -SkipHttpErrorCheck -TimeoutSec 14
 if($r.StatusCode -ne $code){throw "$url got $($r.StatusCode), expected $code"}
 if($r.Headers.'Content-Type' -match 'json'){return ($r.Content|ConvertFrom-Json)}
}
function Login($role,$alias=1){
 $s=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 $null=Api $s "$ops/signin" 200 @{role=$role;alias=$alias}
 return $s
}
$manager=Login 'manager';$owner=Login 'owner';$other=Login 'owner' 2;$marketer=Login 'marketer'
$allowed=[Guid]::Parse((Invoke-RestMethod "$ops/dashboard" -WebSession $other).branches[0].id).ToString('D')
$restricted=[Guid]::Parse((Invoke-RestMethod "$ops/dashboard" -WebSession $owner).branches[0].id).ToString('D')
if($allowed -eq $restricted){throw 'Fixture requires disjoint owners'}
$null=Api $manager "$ops/growth-v2/region" 403 @{action='list'}
$q=@"
SET NOCOUNT ON;
DECLARE @m uniqueidentifier=(SELECT TOP(1) Id FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%' ORDER BY Id);
DECLARE @city uniqueidentifier=(SELECT CityId FROM dbo.Branches WHERE Id='$allowed');
DECLARE @r uniqueidentifier=(SELECT TOP(1) RoleId FROM dbo.ScopedRoleAssignments WHERE UserId=@m AND CityId=@city AND BranchId IS NULL ORDER BY RoleId);
IF @r IS NULL THROW 51531,'Preview city role missing',1;
IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Regions.Configure') INSERT dbo.Permissions([Key]) VALUES('Regions.Configure');
IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Content.Publish') INSERT dbo.Permissions([Key]) VALUES('Content.Publish');
IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Support.Reply') INSERT dbo.Permissions([Key]) VALUES('Support.Reply');
INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES(@r,'Regions.Configure'),(@r,'Content.Publish');
DELETE FROM dbo.RolePermissions WHERE RoleId=@r AND PermissionKey IN('Commission.Configure','Roles.AssignMarketer');
DECLARE @strict uniqueidentifier=NEWID(),@help uniqueidentifier=NEWID();
INSERT dbo.AspNetRoles(Id) VALUES(@strict),(@help);
INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES(@strict,'Commission.Configure'),(@strict,'Roles.AssignMarketer'),(@help,'Support.Reply');
INSERT dbo.ScopedRoleAssignments(Id,UserId,RoleId,CityId,BranchId) VALUES(NEWID(),@m,@strict,NULL,'$allowed'),(NEWID(),@m,@help,NULL,NULL);
UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=@m WHERE Feature IN (9,12);
DECLARE @f1 uniqueidentifier=NEWID(),@f2 uniqueidentifier=NEWID(),@f3 uniqueidentifier=NEWID();
INSERT v2.VenueFacilities(Id,[Key],Name,Enabled) VALUES(@f1,'fixture-wheelchair',N'ورودی مناسب ویلچر',1),(@f2,'fixture-open-air',N'فضای باز',1),(@f3,'fixture-hidden-facility',N'امکان خاموش آزمایشی',0);
INSERT v2.BranchFacilities(BranchId,FacilityId,PublicDetails) VALUES('$restricted',@f1,N'ورودی بدون پله'),('$restricted',@f2,N'حیاط نمونه'),('$restricted',@f3,N'دیده نشود');
"@
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q $q
if($LASTEXITCODE){throw 'Synthetic manager setup failed'}
$r=Api $manager "$ops/growth-v2/region" 200 @{action='list'}
if($r.global -or @($r.cities).Count -ne 1){throw 'Regional manager scope not singular'}
$restrictedRead=Invoke-WebRequest "$ops/commission/$restricted" -WebSession $manager -SkipHttpErrorCheck
$allowedRead=Invoke-WebRequest "$ops/commission/$allowed" -WebSession $manager -SkipHttpErrorCheck
if($restrictedRead.StatusCode -ne 403 -or $allowedRead.StatusCode -ne 200){throw "Scoped commission invalid: $($restrictedRead.StatusCode), $($allowedRead.StatusCode)"}
$null=Api $manager "$ops/commission" 403 @{requestId=[guid]::NewGuid();branchId=$restricted;bands=@(@{fromRial=0;throughRial=$null;basisPoints=500})}
$null=Api $manager "$ops/commission" 400 @{requestId=[guid]::NewGuid();branchId=$allowed;bands=@(@{fromRial=0;throughRial=$null;basisPoints=2600})}
foreach($theme in @(@{primary='#006552';background='#FFFFFF';text='#142C26';radius=16;font='Vazirmatn'},@{primary='#272E4F';background='#FAFAFA';text='#202020';radius=20;font='Vazirmatn'})){
 $d=Api $manager "$ops/growth-v2/content" 200 @{action='draft';kind='theme';payload=$theme}
 $null=Api $manager "$ops/growth-v2/content" 200 @{action='publish';kind='theme';revision=$d.id}
}
$cash=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$otp=Api $cash "$customer/challenge" 200 @{account=2}
$null=Api $cash "$customer/signin" 200 @{account=2;challenge=$otp.challenge;code=$otp.sampleCode}
$t=Api $cash "$customer/growth-v2/chat" 200 @{action='open';subject='ارجاع نمونه فاز هفت'}
$null=Api $cash "$customer/growth-v2/chat" 200 @{action='reply';thread=$t.id;message='متن ساختگی برای آزمون پیگیری رزرو'}
$venue=Invoke-RestMethod "$customer/growth-v2/venue/$restricted"
if($venue.facilities.Count -ne 2 -or $venue.stars.count -ne 1 -or $venue.stars.average -ne 4){throw 'Published venue test data missing'}
'PASS: before/after region grant, one permitted city, branch-scoped commission read and writes, invalid rate rejected; public two facilities and aggregate rating, two CMS revisions, isolated private ticket ready.'
