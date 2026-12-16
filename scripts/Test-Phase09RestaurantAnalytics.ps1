$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$base=Get-Content artifacts/V3-web-baseline.json -Raw|ConvertFrom-Json
$demo=Get-Content artifacts/V2/phase08-demo-running.json -Raw|ConvertFrom-Json
$seed=$base.Fixture
if($seed -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $seed -eq $demo.database -or $seed -eq $base.Source){throw 'Only isolated phase 9 fixture allowed'}
$dirs=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Select-Object -ExpandProperty Name)
& scripts/Test-Phase04BackupRestore.ps1 -Source $seed
$new=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Where-Object {$_.Name -notin $dirs -and $_.Name -match '^phase04-backup-[a-f0-9]{12}$'})
if($new.Count -ne 1){throw 'Expected one new independent analytics clone'}
$n='Kafe2_Demo_'+$new[0].Name.Substring(15)
if($n -in @($seed,$demo.database,$base.Source) -or $n -notmatch '^Kafe2_Demo_[a-f0-9]{12}$'){throw 'Invalid target for analytics'}
$env:KAFE2_V3_WEB_LOCALDB=$n
dotnet tool run dotnet-ef database update 20261215073700_RestaurantAnalyticsBudget --no-build --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeRestaurantWebDbContext
if($LASTEXITCODE){throw 'Analytics upgrade failed'}
function Sql($q){
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $n -b -W -h-1 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw ('Fixture SQL failed: '+($r -join ' '))}
 $r|Where-Object {$_.Trim()}
}
$before=(Sql "SELECT CONCAT((SELECT COUNT(*) FROM dbo.BranchOffers),'|',(SELECT COUNT(*) FROM dbo.LedgerDocuments),'|',(SELECT COUNT(*) FROM dbo.Purchases));") -join ''
$batch=@"
SET XACT_ABORT OFF;
DECLARE @br uniqueidentifier,@owner uniqueidentifier,@other uniqueidentifier,@ref uniqueidentifier=NEWID(),@prompt uniqueidentifier=NEWID(),@provider uniqueidentifier=NEWID(),@proposal uniqueidentifier=NEWID(),@event uniqueidentifier=NEWID(),@key uniqueidentifier=NEWID();
SELECT @br=b.Id,@owner=z.OwnerId FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=2;
SELECT TOP(1) @other=Id FROM dbo.AspNetUsers WHERE Id<>@owner ORDER BY Id;
IF @br IS NULL OR @owner IS NULL OR @other IS NULL THROW 51290,'Missing isolated fixtures',1;
DECLARE @day date=CONVERT(date,SYSUTCDATETIME()),@old date=DATEADD(day,-100,CONVERT(date,SYSUTCDATETIME()));
DECLARE @t datetimeoffset=TODATETIMEOFFSET(CONVERT(datetime2,@day),'+00:00');
INSERT v3.ModelSecretSlots(Id,VaultKind,LocatorId) VALUES(@ref,1,NEWID());
INSERT v3.ModelPromptVersions(Id,Purpose,Revision,TemplateArtifactId,TemplateDigest,CreatedUtc) VALUES(@prompt,1,1,NEWID(),HASHBYTES('SHA2_256','synthetic-analytic-contract'),@t);
INSERT v3.ModelProviderRevisions(Id,BranchId,Purpose,ProviderCode,ModelCode,Revision,Priority,PromptVersionId,SecretSlotId,DailyRialCap,DailyUnitCap,MaxRialPerCall,RetentionDays,SandboxOnly)
 VALUES(@provider,@br,1,'fixture-provider','fixture-role',1,5,@prompt,@ref,10000,5000,3500,30,1);
BEGIN TRY
 UPDATE v3.ModelProviderRevisions SET SandboxOnly=0 WHERE Id=@provider;
 THROW 51291,'Live model was enabled',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
BEGIN TRY
 INSERT v3.ModelUsageDays(ProviderRevisionId,UtcDay,DailyRialCap,DailyUnitCap,ReservedRial,SpentRial,ReservedUnits,UsedUnits)
 VALUES(@provider,@day,99999,5000,0,500,0,10);
 THROW 51292,'Daily cap substitution was accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
INSERT v3.ModelUsageDays(ProviderRevisionId,UtcDay,DailyRialCap,DailyUnitCap,ReservedRial,SpentRial,ReservedUnits,UsedUnits)
 VALUES(@provider,@day,10000,5000,6000,3000,3500,1000);
BEGIN TRY
 UPDATE v3.ModelUsageDays SET SpentRial=5000 WHERE ProviderRevisionId=@provider AND UtcDay=@day;
 THROW 51293,'Overspend plus reserves was accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
BEGIN TRY
 UPDATE v3.ModelUsageDays SET UsedUnits=2000 WHERE ProviderRevisionId=@provider AND UtcDay=@day;
 THROW 51294,'Units plus reservations exceeded cap',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
INSERT v3.ModelAttemptEvents(Id,ProviderRevisionId,RequestKey,UtcDay,RecordedUtc,DeleteAfterUtc,RetentionDays,MaxRialPerCall,Units,CostRial,Outcome,ErrorCode)
 VALUES(@event,@provider,@key,@day,@t,DATEADD(day,30,@t),30,3500,0,0,2,1);
BEGIN TRY
 UPDATE v3.ModelAttemptEvents SET CostRial=3501 WHERE Id=@event;
 THROW 51295,'Per-call cap was ignored',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
BEGIN TRY
 UPDATE v3.ModelAttemptEvents SET DeleteAfterUtc=DATEADD(day,31,@t) WHERE Id=@event;
 THROW 51296,'Unexpected retention extension accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
BEGIN TRY
 INSERT v3.ModelAttemptEvents(Id,ProviderRevisionId,RequestKey,UtcDay,RecordedUtc,DeleteAfterUtc,RetentionDays,MaxRialPerCall,Units,CostRial,Outcome,ErrorCode)
 VALUES(NEWID(),@provider,@key,@day,@t,DATEADD(day,30,@t),30,3500,0,0,2,1);
 THROW 51297,'Repeated cost event was accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER() NOT IN(2601,2627) THROW; END CATCH;
INSERT v3.RestaurantAnalyticsDays VALUES
 (@br,@day,14,9,230000,TODATETIMEOFFSET(CONVERT(datetime2,DATEADD(day,90,@day)),'+00:00')),
 (@br,@old,12,8,210000,TODATETIMEOFFSET(CONVERT(datetime2,DATEADD(day,90,@old)),'+00:00'));
INSERT v3.ModelDiscountProposals VALUES(@proposal,@br,@provider,1900,1,@t,DATEADD(day,2,@t));
BEGIN TRY
 INSERT v3.ModelDiscountVotes VALUES(@proposal,@br,@other,1,DATEADD(minute,1,@t));
 THROW 51298,'Nonowner voted on suggestion',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51285 THROW; END CATCH;
BEGIN TRY
 INSERT v3.ModelDiscountVotes VALUES(@proposal,@br,@owner,1,DATEADD(day,2,@t));
 THROW 51299,'Expired suggestion vote was accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51285 THROW; END CATCH;
INSERT v3.ModelDiscountVotes VALUES(@proposal,@br,@owner,1,DATEADD(minute,1,@t));
CREATE USER Phase09FixtureAnalyticsReader WITHOUT LOGIN;
GRANT SELECT ON v3.RestaurantAnalyticsReadSummary TO Phase09FixtureAnalyticsReader;
EXECUTE AS USER='Phase09FixtureAnalyticsReader';
BEGIN TRY
 IF (SELECT COUNT(*) FROM v3.RestaurantAnalyticsReadSummary)<>1 THROW 51300,'Expired analytics leaked to projection',1;
 BEGIN TRY SELECT TOP(1) LocatorId FROM v3.ModelSecretSlots; THROW 51301,'Reference escaped projection user scope',1; END TRY
 BEGIN CATCH IF ERROR_NUMBER()<>229 THROW; END CATCH;
 BEGIN TRY SELECT TOP(1) ModelCode FROM v3.ModelProviderRevisions; THROW 51302,'Provider config escaped projection user scope',1; END TRY
 BEGIN CATCH IF ERROR_NUMBER()<>229 THROW; END CATCH;
END TRY BEGIN CATCH REVERT; THROW; END CATCH;
REVERT;
DROP USER Phase09FixtureAnalyticsReader;
IF (SELECT COUNT(*) FROM v3.ModelDiscountVotes WHERE ProposalId=@proposal AND OwnerId=@owner)<>1 THROW 51303,'Owner vote not persisted',1;
PRINT 'PASS: accepted isolated provider configuration without raw keys; blocked live mode, fake cap, overspend, excess units, cost per call and duplicate or extended retention event. Only owner could vote before expiration. Analytics read scope excluded expired row and could not read private model settings or references.';
"@
Sql $batch
$after=(Sql "SELECT CONCAT((SELECT COUNT(*) FROM dbo.BranchOffers),'|',(SELECT COUNT(*) FROM dbo.LedgerDocuments),'|',(SELECT COUNT(*) FROM dbo.Purchases));") -join ''
if($after -ne $before){throw 'Proposal or analytics changed base offers or money'}
'PASS: suggestions and simulated errors created no public discount, customer row or financial document.'
dotnet tool run dotnet-ef database update 20261215073300_RestaurantWaitlist --no-build --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeRestaurantWebDbContext
if($LASTEXITCODE -or ((Sql "SELECT CASE WHEN OBJECT_ID('v3.ModelProviderRevisions') IS NULL AND OBJECT_ID('v3.RestaurantWaitEntries') IS NOT NULL THEN 1 ELSE 0 END;")-join '') -ne '1'){throw 'Analytics rollback failed or removed prior queues'}
'PASS: independent analytics rollback retained queues, base offers and ledger. No model requests, API secrets, real payments or public endpoint.'
