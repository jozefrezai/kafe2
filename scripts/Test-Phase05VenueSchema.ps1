[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^Kafe2_Demo_[a-f0-9]{12}$')][string]$Database)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 4
$initial=(& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $Database)-join ';'
$prior=$env:KAFE2_V2_LOCALDB
$env:KAFE2_V2_LOCALDB=$Database
try {
 & dotnet tool run dotnet-ef database update --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeGrowthDbContext
 if($LASTEXITCODE -ne 0){throw 'Isolated V2 schema update failed'}
 $queries=@(
'SET NOCOUNT ON;'
'SET XACT_ABORT OFF;'
'BEGIN TRY'
' BEGIN TRAN;'
' DECLARE @branch uniqueidentifier,@city uniqueidentifier,@otherCity uniqueidentifier,'
'         @buyer uniqueidentifier,@purchase uniqueidentifier,@region uniqueidentifier=NEWID(),@service uniqueidentifier=NEWID(),'
'         @terms uniqueidentifier=NEWID(),@start datetimeoffset=''2026-12-14T08:30:00+00:00'';'
' SELECT TOP(1) @branch=p.BranchId,@city=b.CityId,@buyer=p.PayerId,@purchase=p.Id'
' FROM dbo.Purchases p JOIN dbo.Branches b ON b.Id=p.BranchId ORDER BY p.Id;'
' SELECT TOP(1) @otherCity=Id FROM dbo.Cities WHERE Id<>@city ORDER BY Id;'
' IF @otherCity IS NULL THROW 51500,''Need a second synthetic city'',1;'
' INSERT v2.LocalAreas(Id,CityId,ParentId,Kind,Name,Slug,BoundaryGeoJson,Enabled)'
' VALUES(@region,@city,NULL,1,N''Synthetic area'',''fixture-area'',NULL,0);'
' BEGIN TRY'
'  INSERT v2.LocalAreas(Id,CityId,ParentId,Kind,Name,Slug,BoundaryGeoJson,Enabled)'
'  VALUES(NEWID(),@otherCity,@region,2,N''Synthetic wrong city'',''fixture-foreign'',NULL,0);'
'  THROW 51501,''Parent district from another city was accepted'',1;'
' END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;'
' BEGIN TRY'
'  INSERT v2.BranchMediaAssets(Id,BranchId,Kind,Review,StorageKey,Position,DurationSeconds)'
'  VALUES(NEWID(),@branch,2,1,''fixture:media:video'',0,NULL);'
'  THROW 51502,''Video without duration accepted'',1;'
' END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;'
' INSERT v2.OptionalVenueServices(Id,BranchId,Code,Name,Enabled) VALUES(@service,@branch,''fixture-service'',N''Synthetic setup'',0);'
' INSERT v2.OptionalServiceTerms(Id,ServiceId,Revision,PriceRial,MinimumLeadMinutes,CapacityPerWindow,EffectiveFromUtc)'
' VALUES(@terms,@service,1,100000,120,2,@start);'
' BEGIN TRY'
'  INSERT v2.OptionalServiceSelections(Id,PurchaseId,ServiceId,TermsId,CustomerId,ConsentRequestId,ConsentVersion,AcceptedUtc,StartsUtc,UnitPriceRial,Quantity)'
'  VALUES(NEWID(),@purchase,@service,@terms,@buyer,''00000000-0000-0000-0000-000000000000'',0,@start,DATEADD(hour,2,@start),100000,1);'
'  THROW 51503,''Optional service without consent accepted'',1;'
' END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;'
' INSERT v2.OptionalServiceSelections(Id,PurchaseId,ServiceId,TermsId,CustomerId,ConsentRequestId,ConsentVersion,AcceptedUtc,StartsUtc,UnitPriceRial,Quantity)'
' VALUES(NEWID(),@purchase,@service,@terms,@buyer,NEWID(),1,@start,DATEADD(hour,2,@start),100000,1);'
' ROLLBACK TRAN;'
' SELECT ''PASS: cross-city parent and video without duration rejected; service cannot be added without an explicit consent reference.'';'
'END TRY'
'BEGIN CATCH'
' IF @@TRANCOUNT>0 ROLLBACK TRAN;'
' THROW;'
'END CATCH;'
 )
 & sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -l 8 -Q ($queries -join [Environment]::NewLine)
 if($LASTEXITCODE -ne 0){throw 'Venue DB assertions failed'}
 if(((& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $Database)-join ';') -ne $initial){throw 'V1 changed during venue schema rollout'}
 'PASS: V1 snapshot unchanged after the venue schema upgrade and rolled-back synthetic assertions.'
} finally {$env:KAFE2_V2_LOCALDB=$prior}
