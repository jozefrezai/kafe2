$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$base=Get-Content artifacts/V3-web-baseline.json -Raw|ConvertFrom-Json
$demo=Get-Content artifacts/V2/phase08-demo-running.json -Raw|ConvertFrom-Json
$n=$base.Fixture
if($n -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $n -eq $demo.database -or $n -eq $base.Source){throw 'Only the independent V3 fixture may be migrated'}
& scripts/Confirm-PhaseGate.ps1 -Phase 8
function Query($q){
 $out=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $n -b -W -h-1 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw ('Isolated restaurant SQL failed: '+($out -join ' '))}
 $out|Where-Object {$_.Trim()}
}
$check=@"
SELECT CONCAT(
 (SELECT COUNT(*) FROM dbo.Purchases),'|',(SELECT COUNT(*) FROM dbo.Bookings WHERE State=2),'|',
 (SELECT COUNT(*) FROM dbo.PurchaseInvoices WHERE State=2),'|',
 (SELECT COUNT(*) FROM dbo.LedgerDocuments),'|',(SELECT COUNT(*) FROM dbo.LedgerEntries),'|',
 (SELECT COALESCE(SUM(CASE WHEN e.Side=2 THEN e.AmountRial ELSE -e.AmountRial END),0) FROM dbo.LedgerEntries e JOIN dbo.LedgerAccounts a ON a.Id=e.AccountId WHERE a.Kind=5),'|',
 (SELECT COALESCE(SUM(CASE WHEN e.Side=2 THEN e.AmountRial ELSE -e.AmountRial END),0) FROM dbo.LedgerEntries e JOIN dbo.LedgerAccounts a ON a.Id=e.AccountId WHERE a.Kind=3),'|',
 (SELECT COUNT(*) FROM v2.GiftCredits),'|',(SELECT COALESCE(SUM(IssuedRial),0) FROM v2.GiftCredits),'|',
 (SELECT COUNT(*) FROM v2.CouponCampaigns),'|',(SELECT COUNT(*) FROM v2.MarketerRewardEvents));
"@
$before=((Query $check)-join '').Trim()
if($before -cne $base.Fingerprint){throw 'Existing V1/V2 baseline changed before migration'}
$old=$env:KAFE2_V3_WEB_LOCALDB
function Migrate($to){
 dotnet tool run dotnet-ef database update $to --no-build --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeRestaurantWebDbContext
 if($LASTEXITCODE){throw "Isolated V3 migration to $to failed"}
}
try{
 $env:KAFE2_V3_WEB_LOCALDB=$n
 Migrate '20261215073000_RestaurantHallLayout'
 $batch=@"
SET XACT_ABORT OFF;
DECLARE @restaurant uniqueidentifier=(SELECT b.Id FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=2);
DECLARE @cafe uniqueidentifier=(SELECT b.Id FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=1);
DECLARE @seat uniqueidentifier=(SELECT TOP(1) r.Id FROM dbo.SeatResources r WHERE r.BranchId=@restaurant);
DECLARE @foreign uniqueidentifier=(SELECT TOP(1) r.Id FROM dbo.SeatResources r WHERE r.BranchId=@cafe);
IF @seat IS NULL OR @foreign IS NULL THROW 51290,'Baseline has no branch seats',1;
IF NOT EXISTS(SELECT 1 FROM dbo.Bookings WHERE BranchId=@restaurant AND SeatResourceId=@seat) THROW 51291,'Room test needs an existing reservation for that seat',1;
DECLARE @hall uniqueidentifier=NEWID(),@floor uniqueidentifier=NEWID(),@v1 uniqueidentifier=NEWID(),@v2 uniqueidentifier=NEWID();
DECLARE @seatStart int=(SELECT COUNT(*) FROM dbo.SeatResources WHERE BranchId=@restaurant);
DECLARE @bookings varchar(64)=(SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',
 STRING_AGG(CONVERT(nvarchar(max),CONCAT(CONVERT(varchar(36),Id),':',CONVERT(varchar(36),SeatResourceId),':',State)),N',') WITHIN GROUP (ORDER BY Id)),2)
 FROM dbo.Bookings WHERE BranchId=@restaurant);
DECLARE @now datetimeoffset='2026-12-15T07:00:00+00:00';
BEGIN TRANSACTION;
INSERT v3.RestaurantHalls VALUES(@hall,@restaurant,N'Fixture dining room');
INSERT v3.RestaurantFloors VALUES(@floor,@hall,0,N'Ground');
INSERT v3.RestaurantPlanVersions(Id,BranchId,HallId,Revision,State,CreatedUtc,PublishedUtc,ReplacesVersionId)
 VALUES(@v1,@restaurant,@hall,1,1,@now,NULL,NULL),(@v2,@restaurant,@hall,2,1,@now,NULL,@v1);
INSERT v3.RestaurantPlanFloors VALUES(@restaurant,@hall,@v1,@floor,8000,6000),(@restaurant,@hall,@v2,@floor,8000,6000);
INSERT v3.RestaurantSeatPlacements VALUES(@restaurant,@v1,@floor,@seat,1100,1000,0),(@restaurant,@v2,@floor,@seat,2100,1800,90);
BEGIN TRY
 INSERT v3.RestaurantSeatPlacements VALUES(@restaurant,@v2,@floor,@seat,2300,2100,90);
 THROW 51292,'Duplicate placement incorrectly accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER() NOT IN(2601,2627) THROW; END CATCH;
BEGIN TRY
 INSERT v3.RestaurantSeatPlacements VALUES(@restaurant,@v2,@floor,@foreign,2400,2200,90);
 THROW 51293,'Foreign seat incorrectly accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
-- Run trigger rejection outside this transaction below, since SQL Server trigger THROW can poison a transaction.
UPDATE v3.RestaurantPlanVersions SET State=2,PublishedUtc=@now WHERE Id=@v1;
BEGIN TRY
 UPDATE v3.RestaurantPlanVersions SET State=2,PublishedUtc=DATEADD(minute,1,@now) WHERE Id=@v2;
 THROW 51294,'Two simultaneously published layouts',1;
END TRY BEGIN CATCH IF ERROR_NUMBER() NOT IN(2601,2627) THROW; END CATCH;
UPDATE v3.RestaurantPlanVersions SET State=3 WHERE Id=@v1;
UPDATE v3.RestaurantPlanVersions SET State=2,PublishedUtc=DATEADD(minute,1,@now) WHERE Id=@v2;
IF NOT EXISTS(SELECT 1 FROM v3.RestaurantPlanVersions p JOIN v3.RestaurantSeatPlacements s ON s.PlanVersionId=p.Id WHERE p.State=2 AND p.Id=@v2 AND s.SeatId=@seat)
 THROW 51295,'Published replacement lost the existing seat',1;
UPDATE v3.RestaurantPlanVersions SET State=3 WHERE Id=@v2;
UPDATE v3.RestaurantPlanVersions SET State=2 WHERE Id=@v1;
IF @seatStart<>(SELECT COUNT(*) FROM dbo.SeatResources WHERE BranchId=@restaurant) OR @bookings<>(SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',
 STRING_AGG(CONVERT(nvarchar(max),CONCAT(CONVERT(varchar(36),Id),':',CONVERT(varchar(36),SeatResourceId),':',State)),N',') WITHIN GROUP (ORDER BY Id)),2)
 FROM dbo.Bookings WHERE BranchId=@restaurant)
 THROW 51296,'V1 capacity or existing reservations changed',1;
ROLLBACK;
BEGIN TRY
 INSERT v3.RestaurantHalls VALUES(NEWID(),@cafe,N'Not allowed');
 THROW 51297,'Cafe layout erroneously accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51280 THROW; END CATCH;
PRINT 'PASS: existing V1 seat reused by both layout revisions without new capacity; duplicate, foreign seat and cafe rejected; one live revision, publish replacement and restore preserve V1 seats and reservations.';
"@
 Query $batch
 if(((Query $check)-join '').Trim() -cne $before){throw 'V1/V2 totals changed after Upgrade'}
 Migrate '0'
 if(((Query "SELECT CASE WHEN OBJECT_ID('v3.RestaurantHalls') IS NULL THEN 0 ELSE 1 END;")-join '').Trim() -ne '0'){throw 'V3 layout not removed by rollback'}
 if(((Query $check)-join '').Trim() -cne $before){throw 'V1/V2 totals changed after rollback'}
 Migrate '20261215073000_RestaurantHallLayout'
 if(((Query $check)-join '').Trim() -cne $before){throw 'V1/V2 totals changed after reapply'}
 'PASS: isolated V2 upgrade, rollback and reapply retained exact purchases, seats, accepted invoices, wallet, obligations, gifts and coupon counts. V2 demonstration not touched.'
}finally{$env:KAFE2_V3_WEB_LOCALDB=$old}
