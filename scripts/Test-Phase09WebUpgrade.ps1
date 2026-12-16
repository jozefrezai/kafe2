
$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$base=Get-Content artifacts/V3-web-baseline.json -Raw|ConvertFrom-Json
$demo=Get-Content artifacts/V2/phase08-demo-running.json -Raw|ConvertFrom-Json
$source=$base.Source
if($source -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $source -in @($demo.database,$base.Fixture)){throw 'Only intact V2 acceptance source allowed'}
& scripts/Confirm-PhaseGate.ps1 -Phase 8
$dirs=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Select-Object -ExpandProperty Name)
& scripts/Test-Phase04BackupRestore.ps1 -Source $source
$delta=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Where-Object {$_.Name -notin $dirs -and $_.Name -match '^phase04-backup-[a-f0-9]{12}$'})
if($delta.Count -ne 1){throw 'Expected one new populated test copy'}
$copy='Kafe2_Demo_'+$delta[0].Name.Substring(15)
$empty='Kafe2_Demo_'+[guid]::NewGuid().ToString('N').Substring(0,12)
if($copy -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $copy -in @($source,$demo.database,$base.Fixture,$empty)){throw 'Invalid isolated database'}
function ReadSql($name,$q){
 if($name -notin @($copy,$empty,$source,'master')){throw 'Wrong test database target'}
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $name -b -W -h-1 -Q ("SET NOCOUNT ON; " + $q)
 if($LASTEXITCODE){throw ('Fixture SQL check failed: '+($r -join ' '))}
 ($r -join '').Trim()
}
if((ReadSql 'master' "SELECT CASE WHEN DB_ID('$empty') IS NULL THEN 0 ELSE 1 END;") -ne '0'){throw 'Empty install database already exists'}
function Migrate($context,$target=''){
 $cmd=@('database','update');if($target){$cmd+=$target}
 $cmd+=@('--no-build','--project','src/Kafe2.Infrastructure','--startup-project','src/Kafe2.Infrastructure','--context',$context)
 dotnet tool run dotnet-ef @cmd
 if($LASTEXITCODE){throw "Isolated migration failed for $context / $target"}
}
$oldCore=$env:KAFE2_DESIGN_SQL;$oldV2=$env:KAFE2_V2_LOCALDB;$oldV3=$env:KAFE2_V3_WEB_LOCALDB
$latest='20261215075000_WebConsentAndPublishedIntegrity'
function SchemaTest($n){
 $q="SELECT CONCAT((SELECT COUNT(*) FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE s.name='v3'),'|',(SELECT COUNT(*) FROM dbo.__KafeV3WebMigrationsHistory),'|',(SELECT COUNT(*) FROM v2.FeatureActivations));"
 if((ReadSql $n $q) -ne '23|5|14'){throw ('Missing release tables: '+(ReadSql $n $q))}
}
try{
 $env:KAFE2_DESIGN_SQL="Server=(localdb)\MSSQLLocalDB;Database=$empty;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=10"
 $env:KAFE2_V2_LOCALDB=$empty;$env:KAFE2_V3_WEB_LOCALDB=$empty
 Migrate 'KafeDbContext'
 Migrate 'KafeGrowthDbContext'
 Migrate 'KafeRestaurantWebDbContext' $latest
 SchemaTest $empty
 if((ReadSql $empty 'SELECT CONCAT((SELECT COUNT(*) FROM dbo.Purchases),''|'',(SELECT COUNT(*) FROM dbo.LedgerDocuments),''|'',(SELECT COUNT(*) FROM v2.FeatureActivations WHERE Enabled=1));') -ne '0|0|0'){throw 'Blank install introduced real or synthetic trading data'}
 'PASS full clean install of V1 to V2 to V3 web; latest schema present and no trading data or enabled growth flags.'
 $hash=@"
SELECT CONCAT_WS('|',
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.Purchases ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.Bookings ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.PurchaseInvoices ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.LedgerDocuments ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.LedgerEntries ORDER BY DocumentId,LineNumber FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM v2.GiftCredits ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM v2.CouponCampaigns ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM v2.MarketerRewardEvents ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
"@
 $original=ReadSql $source $hash
 if($original.Split('|').Count -ne 8 -or (ReadSql $copy $hash) -cne $original){throw 'V2 source fingerprint missing or copy differs'}
 $env:KAFE2_V3_WEB_LOCALDB=$copy
 Migrate 'KafeRestaurantWebDbContext' $latest
 SchemaTest $copy
 if((ReadSql $copy $hash) -cne $original){throw 'Populated V2 data changed after V3 install'}
 $consent=@'
DECLARE @id uniqueidentifier=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id),@now datetimeoffset='2026-12-15T07:19:00+00:00';
IF EXISTS(SELECT 1 FROM v3.WebLocationConsentLatest WHERE CustomerId=@id AND IsAllowed=1) THROW 51360,'Location is on without consent',1;
INSERT v3.WebLocationConsentHistory VALUES(@id,1,1,NEWID(),1,@now);
IF NOT EXISTS(SELECT 1 FROM v3.WebLocationConsentLatest WHERE CustomerId=@id AND IsAllowed=1) THROW 51361,'Explicit opt-in not recorded',1;
INSERT v3.WebLocationConsentHistory VALUES(@id,2,1,NEWID(),0,DATEADD(second,1,@now));
IF NOT EXISTS(SELECT 1 FROM v3.WebLocationConsentLatest WHERE CustomerId=@id AND IsAllowed=0) THROW 51362,'Web revocation did not supersede allowance',1;
BEGIN TRY
 UPDATE v3.WebLocationConsentHistory SET IsAllowed=1 WHERE CustomerId=@id AND Revision=2;
 THROW 51363,'Old consent could be rewritten',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51350 THROW; END CATCH;
BEGIN TRY
 INSERT v3.WebLocationConsentHistory VALUES(@id,4,1,NEWID(),1,DATEADD(second,2,@now));
 THROW 51364,'Nonsequential consent accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51351 THROW; END CATCH;
IF EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID('v3.WebLocationConsentHistory') AND name IN('Latitude','Longitude','DeviceId','MobileId'))
 THROW 51365,'Unnecessary location or native device identifier persisted',1;
PRINT 'PASS: web location default off, explicit opt-in, append-only revocation and no stored coordinates or native device identifier.';
'@
 ReadSql $copy $consent
 Migrate 'KafeRestaurantWebDbContext' '0'
 if((ReadSql $copy $hash) -cne $original -or (ReadSql $copy "SELECT CASE WHEN OBJECT_ID('v3.RestaurantHalls') IS NULL THEN 1 ELSE 0 END;") -ne '1'){throw 'Rollback affected older data or failed to remove V3'}
 Migrate 'KafeRestaurantWebDbContext' $latest
 SchemaTest $copy
 if((ReadSql $copy $hash) -cne $original -or (ReadSql $source $hash) -cne $original){throw 'Reapply changed old snapshots'}
 'PASS complete V3 web upgrade, rollback and reapply on populated V2 source copy; original and copied purchases, active bookings, invoices, journal, gifts, coupons and marketer awards precisely match.'
}finally{$env:KAFE2_DESIGN_SQL=$oldCore;$env:KAFE2_V2_LOCALDB=$oldV2;$env:KAFE2_V3_WEB_LOCALDB=$oldV3}

