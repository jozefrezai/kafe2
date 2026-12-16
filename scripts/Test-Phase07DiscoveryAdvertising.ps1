param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '\AKafe2_Demo_[a-f0-9]{12}\z' -or $Database -cne $env:KAFE2_WEB_SANDBOX -or
   $env:KAFE2_WEB_GROWTH_PREVIEW -cne 'isolated'){throw 'Only isolated synthetic discovery fixture is allowed'}
$base='http://127.0.0.1:5202/api/discovery'
function Browse([string]$Q='',[string]$Sort='discount'){
 $escaped=[uri]::EscapeDataString($Q)
 Invoke-RestMethod $($base+"?q=$escaped&sort=$Sort&lat=28.96&lon=50.83") -TimeoutSec 10
}
function Need($condition,$text){if(!$condition){throw $text}}
$initial=Browse
Need ($initial.preview -and @($initial.offers).Count -eq 2) 'Expected two synthetic validated offers'
Need (@($initial.advertising.search).Count -eq 0 -and @($initial.advertising.map).Count -eq 0) 'Growth ads must be off by default'
$ordered=@{}
foreach($mode in 'discount','near','name'){$ordered[$mode]=((Browse '' $mode).offers.branchId -join '|')}
[guid]$a=$initial.offers[0].branchId;[guid]$b=$initial.offers[1].branchId
$q=@"
SET NOCOUNT ON; SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @city uniqueidentifier=(SELECT CityId FROM dbo.Branches WHERE Id='$a');
IF @city IS NULL OR NOT EXISTS(SELECT 1 FROM dbo.Branches WHERE Id='$b' AND CityId=@city) THROW 51561,'Invalid synthetic branches',1;
DECLARE @search uniqueidentifier=NEWID(),@map uniqueidentifier=NEWID(),@notforsearch uniqueidentifier=NEWID();
DECLARE @searchT uniqueidentifier=NEWID(),@mapT uniqueidentifier=NEWID(),@notforsearchT uniqueidentifier=NEWID();
DECLARE @now datetimeoffset=SYSUTCDATETIME();
UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=@now,ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=6;
INSERT v2.AdvertisingPlacements(Id,CityId,Code,Enabled) VALUES(@search,@city,'search',1),(@map,@city,'map',1),(@notforsearch,@city,'featured',1);
INSERT v2.AdvertisingTariffs(Id,PlacementId,Billing,Revision,UnitPriceRial,AttributionMinutes,EffectiveFromUtc) VALUES
(@searchT,@search,2,1,1000,60,DATEADD(day,-1,@now)),(@mapT,@map,2,1,1000,60,DATEADD(day,-1,@now)),
(@notforsearchT,@notforsearch,2,1,1000,60,DATEADD(day,-1,@now));
INSERT v2.AdvertisingFlights(Id,BranchId,TariffId,StartsUtc,EndsUtc,BudgetRial,SpentRial,Enabled) VALUES
(NEWID(),'$b',@searchT,DATEADD(minute,-15,@now),DATEADD(hour,2,@now),20000,0,1),
(NEWID(),'$b',@searchT,DATEADD(minute,-10,@now),DATEADD(hour,2,@now),20000,0,1),
(NEWID(),'$a',@mapT,DATEADD(minute,-15,@now),DATEADD(hour,2,@now),20000,0,1),
(NEWID(),'$a',@searchT,DATEADD(minute,-45,@now),DATEADD(minute,-15,@now),20000,0,1),
(NEWID(),'$a',@searchT,DATEADD(minute,-15,@now),DATEADD(hour,2,@now),20000,19500,1),
(NEWID(),'$b',@mapT,DATEADD(minute,15,@now),DATEADD(hour,2,@now),20000,0,1),
(NEWID(),'$a',@notforsearchT,DATEADD(minute,-15,@now),DATEADD(hour,2,@now),20000,0,1);
COMMIT;
"@
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q $q
if($LASTEXITCODE){throw 'Synthetic placement seed failed'}
foreach($mode in 'discount','near','name'){
 $r=Browse '' $mode
 Need (($r.offers.branchId -join '|') -ceq $ordered[$mode]) "Paid placement touched organic $mode order"
 Need (@($r.advertising.search).Count -eq 1 -and [guid]$r.advertising.search[0] -eq $b) 'Wrong or duplicated search placement'
 Need (@($r.advertising.map).Count -eq 1 -and [guid]$r.advertising.map[0] -eq $a) 'Wrong map placement'
 Need (@($r.advertising.PSObject.Properties.Name | Where-Object {$_ -notin @('search','map')}).Count -eq 0) 'Non-public metadata returned'
}
$onlyFirst=Browse $initial.offers[0].branchName
Need (@($onlyFirst.offers).Count -eq 1 -and @($onlyFirst.advertising.search).Count -eq 0 -and @($onlyFirst.advertising.map).Count -eq 1) 'Search result filtering did not apply to placement IDs'
$venue="$base/preview/growth-v2/venue"
$featured=Invoke-RestMethod "$venue/$a";$searchOnly=Invoke-RestMethod "$venue/$b"
Need ($featured.sponsored -eq $true -and $searchOnly.sponsored -eq $false) 'Search-only placement leaked to featured branch card'
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q "UPDATE v2.AdvertisingPlacements SET Enabled=0 WHERE Code='featured';"
Need (!$LASTEXITCODE) 'Failed to disable synthetic featured plan'
Need ((Invoke-RestMethod "$venue/$a").sponsored -eq $false) 'Map-only placement leaked to featured branch card'
Need (@((Browse).advertising.map).Count -eq 1) 'Hiding featured badge should not hide independent map placement'
'PASS: featured card appears only for its own active eligible placement; search-only and map-only placements do not bleed into the branch card.'
$none=Browse 'PHASE-07-DOES-NOT-EXIST'
Need (@($none.offers).Count -eq 0 -and @($none.advertising.search).Count -eq 0 -and @($none.advertising.map).Count -eq 0) 'Ad was shown without a matching public offer'
$counts=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q 'SET NOCOUNT ON; SELECT CAST((SELECT COUNT(*) FROM v2.AdvertisingEvents) AS varchar(10))+''|''+CAST((SELECT COUNT(*) FROM dbo.GatewayAttempts) AS varchar(10));'
Need (!$LASTEXITCODE -and @($counts|Where-Object {$_.Trim()})[0] -eq '0|0') 'Displaying advertisements recorded events or a gateway attempt'
'PASS: off by default; separate search and map placements; no organic reorder for name/distance/discount; no duplicates; expired, insufficient-budget, future and other placements excluded; filters honored; zero event or money operation.'
