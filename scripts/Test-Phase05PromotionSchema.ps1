[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^Kafe2_Demo_[a-f0-9]{12}$')][string]$Database)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 4
$initial=(& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $Database)-join ';'
$prior=$env:KAFE2_V2_LOCALDB
$env:KAFE2_V2_LOCALDB=$Database
$connections=@()
try {
 & dotnet tool run dotnet-ef database update --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeGrowthDbContext
 if($LASTEXITCODE -ne 0){throw 'Isolated V2 schema update failed'}
 $cs="Server=(localdb)\MSSQLLocalDB;Database=$Database;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=8"
 function New-Cmd($connection,[string]$text){
   $stmt=$connection.CreateCommand()
   $stmt.CommandText=$text
   $stmt.CommandTimeout=15
   $stmt
 }
 $db=[System.Data.SqlClient.SqlConnection]::new($cs)
 $connections+=@($db)
 $db.Open()
 $coupon=[guid]::NewGuid()
 $prep=New-Cmd $db @'
SET NOCOUNT ON;
DECLARE @city uniqueidentifier=(SELECT TOP(1) Id FROM dbo.Cities ORDER BY Id),
        @price uniqueidentifier=NEWID(),@placement uniqueidentifier=NEWID(), @flight uniqueidentifier=NEWID(),
        @branch uniqueidentifier=(SELECT TOP(1) Id FROM dbo.Branches ORDER BY Id),
        @start datetimeoffset='2026-12-14T08:30:00+00:00';
INSERT v2.AdvertisingPlacements(Id,CityId,Code,Enabled) VALUES(@placement,@city,CONVERT(varchar(36),@placement),0);
INSERT v2.AdvertisingTariffs(Id,PlacementId,Billing,Revision,UnitPriceRial,AttributionMinutes,EffectiveFromUtc)
VALUES(@price,@placement,2,1,1000,60,@start);
INSERT v2.AdvertisingFlights(Id,BranchId,TariffId,StartsUtc,EndsUtc,BudgetRial,SpentRial,Enabled)
VALUES(@flight,@branch,@price,@start,DATEADD(day,1,@start),100000,0,0);
BEGIN TRY
 INSERT v2.AdvertisingEvents(Id,FlightId,EventKey,Validation,ValidationReason,BillableRial,SeenUtc)
 VALUES(NEWID(),@flight,'fixture:click',3,'invalid click',1,@start);
 THROW 51401,'Invalid event was billed',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
INSERT v2.CouponCampaigns(Id,CityId,Code,StartsUtc,EndsUtc,FixedDiscountRial,
 PlatformFundingBasisPoints,BranchFundingBasisPoints,MinimumOrderRial,TotalLimit,PerCustomerLimit,
 ReservedCount,UsedCount,BudgetRial,HeldBudgetRial,SpentRial,Stackable,FirstPurchaseOnly,Enabled)
VALUES(@coupon,@city,REPLACE(CONVERT(varchar(36),@coupon),'-',''),@start,DATEADD(day,1,@start),100000,
 6000,4000,0,1,1,0,0,100000,0,0,0,0,1);
'@
 [void]$prep.Parameters.AddWithValue('@coupon',$coupon)
 [void]$prep.ExecuteNonQuery()
 $prep.Dispose()
 $actors=New-Cmd $db 'SELECT TOP(2) Id FROM dbo.AspNetUsers ORDER BY Id'
 $reader=$actors.ExecuteReader()
 $ids=@(); while($reader.Read()){$ids+=@($reader.GetGuid(0))}
 $reader.Dispose();$actors.Dispose()
 if($ids.Count -ne 2){throw 'Expected two synthetic customers'}
 $reserve=@'
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @n int, @start datetimeoffset='2026-12-14T08:30:00+00:00';
BEGIN TRAN;
UPDATE v2.CouponCampaigns WITH (UPDLOCK, ROWLOCK)
 SET ReservedCount=ReservedCount+1,HeldBudgetRial=HeldBudgetRial+100000
 WHERE Id=@coupon AND Enabled=1 AND ReservedCount+UsedCount<TotalLimit
  AND HeldBudgetRial+SpentRial<=BudgetRial-100000;
SET @n=@@ROWCOUNT;
IF @n=1
 INSERT v2.CouponReservations(Id,CouponId,CustomerId,RequestId,State,DiscountRial,
 PlatformFundingRial,BranchFundingRial,HeldUtc,ExpiresUtc)
 VALUES(NEWID(),@coupon,@customer,NEWID(),1,100000,60000,40000,@start,DATEADD(minute,10,@start));
COMMIT;
SELECT @n;
'@
 $tasks=@();$commands=@()
 foreach($customer in $ids){
   $conn=[System.Data.SqlClient.SqlConnection]::new($cs)
   $connections+=@($conn)
   $conn.Open()
   $stmt=New-Cmd $conn $reserve
   $commands+=@($stmt)
   [void]$stmt.Parameters.AddWithValue('@coupon',$coupon)
   [void]$stmt.Parameters.AddWithValue('@customer',$customer)
   $tasks+=@($stmt.ExecuteScalarAsync())
 }
 $outcomes=@($tasks|ForEach-Object {$_.GetAwaiter().GetResult()})
 foreach($stmt in $commands){$stmt.Dispose()}
 if($outcomes.Count -ne 2 -or ($outcomes|Measure-Object -Sum).Sum -ne 1){throw 'Expected exactly one successful coupon reservation'}
 $audit=New-Cmd $db @'
SELECT CONCAT(c.ReservedCount,'|',c.UsedCount,'|',c.HeldBudgetRial,'|',COUNT_BIG(r.Id),'|',SUM(r.PlatformFundingRial),'|',SUM(r.BranchFundingRial))
FROM v2.CouponCampaigns c JOIN v2.CouponReservations r ON r.CouponId=c.Id AND r.State=1 WHERE c.Id=@coupon
GROUP BY c.ReservedCount,c.UsedCount,c.HeldBudgetRial;
'@
 [void]$audit.Parameters.AddWithValue('@coupon',$coupon)
 if([string]$audit.ExecuteScalar() -ne '1|0|100000|1|60000|40000'){throw 'Budget/volume/source mismatch'}
 $audit.Dispose()
 if(((& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $Database)-join ';') -ne $initial){throw 'V1 changed during promotion rollout'}
 'PASS: rejected billing an invalid ad event; two coupon customers competed for one unit and one budget: one hold, correct supplier split and unchanged V1.'
} finally {
 foreach($conn in $connections){$conn.Dispose()}
 $env:KAFE2_V2_LOCALDB=$prior
}
