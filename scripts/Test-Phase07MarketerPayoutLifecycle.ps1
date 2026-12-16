
param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '\AKafe2_Demo_[a-f0-9]{12}\z' -or $Database -cne $env:KAFE2_WEB_SANDBOX){throw 'Only current isolated preview DB is allowed'}
$base='http://127.0.0.1:5202';$ops="$base/api/discovery/ops";$path="$ops/growth-v2/marketer-payout"
function Api($session,$url,$code,$body,$origin=$base){
 $r=Invoke-WebRequest $url -Method Post -WebSession $session -Headers @{Origin=$origin} -ContentType 'application/json' -Body ($body|ConvertTo-Json -Compress -Depth 10) -SkipHttpErrorCheck -TimeoutSec 14
 if($r.StatusCode -ne $code){throw "$url got $($r.StatusCode), expected $code"}
 if($r.Headers.'Content-Type' -match 'json'){return ($r.Content|ConvertFrom-Json)}
}
function Login($role,$alias=1){
 $s=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 $null=Api $s "$ops/signin" 200 @{role=$role;alias=$alias}
 return $s
}
function Need($condition,$text){if(!$condition){throw $text}}
function Sql([string]$sql){
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$sql)
 if($LASTEXITCODE){throw 'Isolated payout fixture SQL failed'}
 return @($r|Where-Object {$_.Trim()})
}
$m=Login 'manager';$k=Login 'marketer';$o=Login 'owner';$other=Login 'owner' 2
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$null=Api $anon $path 401 @{action='list'}
$null=Api $m $path 403 @{action='list'} 'http://invalid.local'
$null=Api $o $path 403 @{action='list'}
$my=Api $k $path 200 @{action='list'}
Need ($my.rows.Count -eq 2 -and !$my.bankConnected -and ($my.rows|Where-Object state -ne 0).Count -eq 0) 'Marketer status exposed other awards or bank'
$beforeManager=Api $m $path 200 @{action='list'}
Need (!$beforeManager.rows) 'Manager without payout QA permission saw rewards'
$awardId=[guid]::Parse(($my.rows|Where-Object awardKind -eq 2).id)
$branch=[guid]::Parse((Invoke-RestMethod "$ops/dashboard" -WebSession $o).branches[0].id).ToString('D')
$foreignBranch=[guid]::Parse((Invoke-RestMethod "$ops/dashboard" -WebSession $other).branches[0].id).ToString('D')
$foreignId=[guid]::NewGuid().ToString('D')
Sql @"
DECLARE @m uniqueidentifier=(SELECT TOP(1) Id FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%' ORDER BY Id),@r uniqueidentifier=NEWID(),@p uniqueidentifier=NEWID();
DECLARE @mkt uniqueidentifier=(SELECT BeneficiaryId FROM v2.MarketerRewardEvents WHERE Id='$awardId'),@program uniqueidentifier=(SELECT ProgramId FROM v2.MarketerRewardEvents WHERE Id='$awardId'),@purchase uniqueidentifier=(SELECT PurchaseId FROM v2.MarketerRewardEvents WHERE Id='$awardId'),@now datetimeoffset=SYSUTCDATETIME();
IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Finance.MarketerPayout.Preview') INSERT dbo.Permissions([Key]) VALUES('Finance.MarketerPayout.Preview');
INSERT dbo.AspNetRoles(Id) VALUES(@r);
INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES(@r,'Finance.MarketerPayout.Preview');
INSERT dbo.ScopedRoleAssignments(Id,UserId,RoleId,CityId,BranchId) VALUES(NEWID(),@m,@r,NULL,'$branch');
INSERT v2.MarketerRewardPeriods(Id,ProgramId,BranchId,MarketerId,Revision,FirstSaleAwardRial,CommissionShareBasisPoints,EffectiveFromUtc,EffectiveUntilUtc)
 VALUES(@p,@program,'$foreignBranch',@mkt,1,12345,200,DATEADD(day,-1,@now),DATEADD(day,30,@now));
INSERT v2.MarketerRewardEvents(Id,ProgramId,PeriodId,BeneficiaryId,PurchaseId,EventKey,AwardKind,GrantedRial,RecordedUtc)
 VALUES('$foreignId',@program,@p,@mkt,@purchase,'fixture-other-branch-only',1,12345,@now);
"@|Out-Null
$r=Api $m $path 200 @{action='list'}
Need ($foreignId -notin @($r.rows.id)) 'Reviewer saw reward outside permitted branch'
$before=@(Sql "SELECT CONCAT((SELECT COUNT_BIG(*) FROM dbo.LedgerDocuments),'|',(SELECT COUNT_BIG(*) FROM dbo.LedgerEntries),'|',(SELECT SUM(GrantedRial) FROM v2.MarketerRewardEvents));")[0]
$attempt=@{action='transition';award=$awardId;revision=0;request=[guid]::NewGuid();decision='review'}
$null=Api $k $path 403 $attempt
$outside=$attempt.Clone();$outside.award=$foreignId
$null=Api $m $path 404 $outside
$invalid=$attempt.Clone();$invalid.decision='simulate-paid'
$null=Api $m $path 409 $invalid
$one=Api $m $path 200 $attempt
$again=Api $m $path 200 $attempt
Need ($one.state -eq 1 -and $again.replay -and $again.revision -eq 1 -and !$again.movedMoney) 'Replay was not safe'
$badReplay=$attempt.Clone();$badReplay.revision=1;$badReplay.decision='simulate-failed'
$null=Api $m $path 409 $badReplay
$failed=Api $m $path 200 @{action='transition';award=$awardId;revision=1;request=[guid]::NewGuid();decision='simulate-failed'}
$null=Api $m $path 409 @{action='transition';award=$awardId;revision=2;request=[guid]::NewGuid();decision='simulate-paid'}
$retried=Api $m $path 200 @{action='transition';award=$awardId;revision=2;request=[guid]::NewGuid();decision='review'}
$done=Api $m $path 200 @{action='transition';award=$awardId;revision=3;request=[guid]::NewGuid();decision='simulate-paid'}
$null=Api $m $path 409 @{action='transition';award=$awardId;revision=4;request=[guid]::NewGuid();decision='review'}
$states=@(Sql "SELECT STRING_AGG(CONVERT(varchar(3),State),',') WITHIN GROUP(ORDER BY Revision) FROM v2.MarketerPayoutPreviewEvents WHERE AwardId='$awardId';")[0]
$after=@(Sql "SELECT CONCAT((SELECT COUNT_BIG(*) FROM dbo.LedgerDocuments),'|',(SELECT COUNT_BIG(*) FROM dbo.LedgerEntries),'|',(SELECT SUM(GrantedRial) FROM v2.MarketerRewardEvents));")[0]
$final=(Api $k $path 200 @{action='list'}).rows|Where-Object id -eq $awardId
Need ($failed.state -eq 3 -and $retried.state -eq 1 -and $done.state -eq 2 -and !$done.movedMoney -and $states -ceq '1,3,1,2' -and $before -ceq $after -and $final.state -eq 2 -and $final.revision -eq 4) 'Wrong lifecycle or money ledger changed'
'PASS: no bank/ledger changes; branch and owner scope enforced; review, simulated failure, retry, simulated success; replay, stale and illegal transitions rejected; marketer read only his own awards.'
