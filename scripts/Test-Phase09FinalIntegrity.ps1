
$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$base=Get-Content artifacts/V3-web-baseline.json -Raw|ConvertFrom-Json
$demo=Get-Content artifacts/V2/phase08-demo-running.json -Raw|ConvertFrom-Json
$seed=$base.Fixture
if($seed -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $seed -in @($demo.database,$base.Source)){throw 'Only isolated phase 9 fixture allowed'}
$dirs=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Select-Object -ExpandProperty Name)
& scripts/Test-Phase04BackupRestore.ps1 -Source $seed
$new=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Where-Object {$_.Name -notin $dirs -and $_.Name -match '^phase04-backup-[a-f0-9]{12}$'})
if($new.Count -ne 1){throw 'Expected independent final integrity fixture'}
$n='Kafe2_Demo_'+$new[0].Name.Substring(15)
if($n -in @($demo.database,$seed,$base.Source)){throw 'Incorrect final fixture'}
$env:KAFE2_V3_WEB_LOCALDB=$n
dotnet tool run dotnet-ef database update 20261215075000_WebConsentAndPublishedIntegrity --no-build --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeRestaurantWebDbContext
if($LASTEXITCODE){throw 'Final V3 fixture migration failed'}
$sql=@'
SET NOCOUNT ON;
DECLARE @br uniqueidentifier=(SELECT b.Id FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=2);
DECLARE @seat uniqueidentifier=(SELECT TOP(1) SeatResourceId FROM dbo.Bookings WHERE BranchId=@br);
DECLARE @hall uniqueidentifier=NEWID(),@floor uniqueidentifier=NEWID(),@a uniqueidentifier=NEWID(),@b uniqueidentifier=NEWID(),@t datetimeoffset='2026-12-15T07:20:00+00:00';
IF @br IS NULL OR @seat IS NULL THROW 51370,'Missing restaurant and existing booked seat',1;
DECLARE @prior varchar(64)=(SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.Bookings WHERE BranchId=@br ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
INSERT v3.RestaurantHalls VALUES(@hall,@br,N'Acceptance hall');
INSERT v3.RestaurantFloors VALUES(@floor,@hall,0,N'Ground floor');
INSERT v3.RestaurantPlanVersions(Id,BranchId,HallId,Revision,State,CreatedUtc,PublishedUtc,ReplacesVersionId)
 VALUES(@a,@br,@hall,1,1,@t,NULL,NULL),(@b,@br,@hall,2,1,@t,NULL,@a);
INSERT v3.RestaurantPlanFloors VALUES(@br,@hall,@a,@floor,8000,6000),(@br,@hall,@b,@floor,8000,6000);
INSERT v3.RestaurantSeatPlacements VALUES(@br,@a,@floor,@seat,1100,1000,0),(@br,@b,@floor,@seat,2100,1800,90);
UPDATE v3.RestaurantPlanVersions SET State=2,PublishedUtc=@t WHERE Id=@a;
BEGIN TRY
 UPDATE v3.RestaurantSeatPlacements SET Xmm=1600 WHERE PlanVersionId=@a;
 THROW 51371,'Published geometry was edited',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51352 THROW; END CATCH;
BEGIN TRY
 UPDATE v3.RestaurantPlanFloors SET WidthMm=8100 WHERE PlanVersionId=@a;
 THROW 51372,'Published dimensions were edited',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51353 THROW; END CATCH;
UPDATE v3.RestaurantPlanVersions SET State=3 WHERE Id=@a;
UPDATE v3.RestaurantPlanVersions SET State=2,PublishedUtc=DATEADD(minute,1,@t) WHERE Id=@b;
UPDATE v3.RestaurantPlanVersions SET State=3 WHERE Id=@b;
UPDATE v3.RestaurantPlanVersions SET State=2 WHERE Id=@a;
IF (SELECT COUNT(*) FROM v3.RestaurantPlanVersions WHERE HallId=@hall AND State=2)<>1 OR NOT EXISTS(SELECT 1 FROM v3.RestaurantPlanVersions WHERE Id=@a AND State=2 AND PublishedUtc=@t)
 THROW 51373,'Rollback did not restore original revision identity',1;
IF @prior<>(SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.Bookings WHERE BranchId=@br ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2))
 THROW 51374,'Reserved seat continuity broken',1;
PRINT 'PASS final V3 layout guard: published seat and floor cannot change, replacing and restoring a revision preserves the identical V1 reservations and original publication timestamp.';
'@
$r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $n -b -W -h-1 -Q $sql
if($LASTEXITCODE){$r;throw 'Final immutable layout proof failed'}
$r
$site=$demo.url
foreach($tail in '/api/v1/restaurant-settings','/api/v1/analytics/model-providers','/api/v1/growth/model-secret-slots'){
 $r=Invoke-WebRequest -Method Get -Uri ($site+$tail) -SkipHttpErrorCheck -TimeoutSec 7
 if($r.StatusCode -ne 404){throw 'Unexpected public model/settings route'}
}
$r=Invoke-WebRequest -Uri ($site+'/api/v1/cities') -TimeoutSec 7
if($r.StatusCode -ne 200){throw 'Existing v1 API stopped responding'}
'PASS existing public v1 catalogue still responds; no public provider, secret or restaurant settings route was mounted. V2 demo untouched.'

