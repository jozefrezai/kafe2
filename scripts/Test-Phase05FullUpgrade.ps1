[CmdletBinding()]
param([string]$BaselineEvidence='docs/Reports/Evidence/phase04-final-regression.txt')
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 4
$l=Get-Content -LiteralPath $BaselineEvidence|Where-Object {$_ -match '^Test database: Kafe2_Test_Phase01_[a-f0-9]{12}$'}
if(@($l).Count -ne 1){throw 'Fresh V1 test database not identified'}
$source=$l.Substring(15)
$original=(& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $source)-join ';'
$before=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Select-Object -ExpandProperty Name)
& ./scripts/Test-Phase04BackupRestore.ps1 -Source $source
$delta=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Where-Object {$_.Name -notin $before -and $_.Name -match '^phase04-backup-[a-f0-9]{12}$'})
if($delta.Count -ne 1){throw 'Expected one new restore workspace'}
$target='Kafe2_Demo_'+$delta[0].Name.Substring(15)
$empty='Kafe2_Test_Phase01_'+[Guid]::NewGuid().ToString('N').Substring(0,12)
if($target -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $target -eq $source -or $empty -eq $source){throw 'Fresh clones not identified'}
$old=$env:KAFE2_V2_LOCALDB
$oldV1=$env:KAFE2_DESIGN_SQL
function Read-Sql($db,$sql){
 if($db -notin @($target,$empty,'master')){throw 'Wrong LocalDB database'}
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $db -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$sql)
 if($LASTEXITCODE -ne 0){throw 'V2 schema validation failed'}
 ($r|Where-Object {$_.Trim()}) -join [Environment]::NewLine
}
function Migrate([string]$context,[string]$to){
 $opts=@('tool','run','dotnet-ef','database','update')
 if($to){$opts+=$to}
 $opts+=@('--project','src/Kafe2.Infrastructure','--startup-project','src/Kafe2.Infrastructure','--context',$context,'--no-build')
 & dotnet @opts
 if($LASTEXITCODE -ne 0){throw "Isolated migration failed for $context"}
}
function Safe-Flag($db){
 if((Read-Sql $db 'SELECT CONCAT(COUNT_BIG(*),''|'',SUM(CONVERT(int,Enabled)),''|'',SUM(CASE WHEN Feature=3 AND Enabled=0 THEN 1 ELSE 0 END)) FROM v2.FeatureActivations;') -ne '14|0|1'){
     throw 'Expected fourteen disabled V2 flags including birthday'
 }
}
function Verify-V1([string]$db){
 if(((& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $db)-join ';') -ne $original){throw 'V1 snapshot changed'}
}
try {
 Verify-V1 $target
 if((Read-Sql master "SELECT CASE WHEN DB_ID(N'$empty') IS NULL THEN 0 ELSE 1 END;") -ne '0'){throw 'Fresh clean DB not proven'}
 dotnet build Kafe2.sln -c Release --no-restore
 if($LASTEXITCODE -ne 0){throw 'Release build failed'}
 # EF built the Debug assembly when scaffolding; explicitly build that selected migration configuration too.
 dotnet build src/Kafe2.Infrastructure/Kafe2.Infrastructure.csproj --no-restore
 if($LASTEXITCODE -ne 0){throw 'Migration executable build failed'}
 $env:KAFE2_DESIGN_SQL="Server=(localdb)\MSSQLLocalDB;Database=$empty;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=10"
 $env:KAFE2_V2_LOCALDB=$empty
 Migrate 'KafeDbContext' ''
 Migrate 'KafeGrowthDbContext' ''
 Safe-Flag $empty
 if((Read-Sql $empty 'SELECT CONCAT((SELECT COUNT_BIG(*) FROM dbo.Purchases),''|'',(SELECT COUNT_BIG(*) FROM v2.DailyBranchActivity),''|'',(SELECT COUNT_BIG(*) FROM v2.DailyDeliveryCosts));') -ne '0|0|0'){throw 'Fresh install unexpectedly populated'}
 'PASS: fresh V1 + full V2 schema and views installed in an empty synthetic LocalDB with no business records.'
 $env:KAFE2_V2_LOCALDB=$target
 Migrate 'KafeGrowthDbContext' ''
 Safe-Flag $target
 Verify-V1 $target
 $operations=@'
SET XACT_ABORT OFF;
BEGIN TRY
 BEGIN TRAN;
 DECLARE @cust uniqueidentifier=(SELECT TOP(1) PayerId FROM dbo.Purchases ORDER BY Id),
         @other uniqueidentifier,@id uniqueidentifier=NEWID(),@thread uniqueidentifier=NEWID(),
         @stamp datetimeoffset='2026-12-14T08:30:00+00:00';
 SELECT TOP(1) @other=Id FROM dbo.AspNetUsers WHERE Id<>@cust ORDER BY Id;
 IF (SELECT SUM(BookingCount) FROM v2.DailyBranchActivity)<>(SELECT COUNT_BIG(*) FROM dbo.Bookings)
  THROW 51600,'Branch reporting totals do not match booked rows',1;
 INSERT v2.ChannelConsents(CustomerId,Channel,PolicyRevision,GrantedUtc,RevokedUtc)
 VALUES(@cust,4,1,@stamp,DATEADD(minute,1,@stamp));
 BEGIN TRY
  INSERT v2.NoticeSubscriptions(CustomerId,Channel,Topic,Active,MinGapMinutes)
  VALUES(@cust,1,'fixture:promo',1,60);
  THROW 51601,'Subscription without channel consent accepted',1;
 END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
 INSERT v2.NoticeSubscriptions(CustomerId,Channel,Topic,Active,MinGapMinutes)
 VALUES(@cust,4,'fixture:promo',0,60);
 IF NOT EXISTS(SELECT 1 FROM v2.ChannelConsents WHERE CustomerId=@cust AND Channel=4 AND RevokedUtc IS NOT NULL)
  THROW 51602,'Consent revocation was lost',1;
 INSERT v2.GrowthMessageTemplates(Id,Channel,TemplateKey,Revision,BodyTemplate,Published)
 VALUES(@id,4,'fixture:notice',1,N'Synthetic template',0);
 BEGIN TRY
  INSERT v2.GrowthDeliveries(Id,CustomerId,TemplateId,Channel,EventKey,State,Attempts,DueUtc,CostRial)
  VALUES(NEWID(),@cust,@id,4,'fixture:queued',1,0,@stamp,1);
  THROW 51603,'Queued notice already billed',1;
 END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
 INSERT v2.GrowthSupportThreads(Id,CustomerId,Subject,OpenedUtc) VALUES(@thread,@cust,N'Synthetic thread',@stamp);
 BEGIN TRY
  INSERT v2.GrowthSupportReviews(ThreadId,CustomerId,Stars,SubmittedUtc)
  VALUES(@thread,@other,5,@stamp);
  THROW 51604,'A different customer rated a closed support thread',1;
 END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
 IF EXISTS(SELECT 1 FROM v2.DailyDeliveryCosts) THROW 51605,'A queue produced simulated send costs',1;
 ROLLBACK TRAN;
 SELECT 'PASS: report counts matched; revoked consent persisted; missing consent, charging before sending and cross-customer review rejected.';
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK TRAN;
 THROW;
END CATCH;
'@
 Read-Sql $target $operations
 Migrate 'KafeGrowthDbContext' '0'
 $left=Read-Sql $target "SELECT COUNT(*) FROM sys.objects WHERE schema_id=SCHEMA_ID('v2') AND [type] IN('U','V') AND name<>'__GrowthMigrationsHistory';"
 if($left -ne '0'){throw 'An application table or report view remained after rollback'}
 Verify-V1 $target
 Migrate 'KafeGrowthDbContext' ''
 Safe-Flag $target
 Verify-V1 $target
 Verify-V1 $source
 'PASS: full migration added, reversed and reapplied only on the restored copy; bookings, wallet and payable sums, open disputes and frozen orders unchanged.'
 "Synthetic fresh database $empty; restored copy $target."
} finally {$env:KAFE2_V2_LOCALDB=$old;$env:KAFE2_DESIGN_SQL=$oldV1}
