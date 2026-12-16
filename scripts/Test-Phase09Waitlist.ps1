$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$base=Get-Content artifacts/V3-web-baseline.json -Raw|ConvertFrom-Json
$demo=Get-Content artifacts/V2/phase08-demo-running.json -Raw|ConvertFrom-Json
$seed=$base.Fixture
if($seed -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $seed -eq $demo.database -or $seed -eq $base.Source){throw 'Only isolated phase 9 fixture allowed'}
$dirs=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Select-Object -ExpandProperty Name)
& scripts/Test-Phase04BackupRestore.ps1 -Source $seed
$new=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Where-Object {$_.Name -notin $dirs -and $_.Name -match '^phase04-backup-[a-f0-9]{12}$'})
if($new.Count -ne 1){throw 'Expected one new independent clone'}
$n='Kafe2_Demo_'+$new[0].Name.Substring(15)
if($n -in @($seed,$demo.database,$base.Source) -or $n -notmatch '^Kafe2_Demo_[a-f0-9]{12}$'){throw 'Invalid target for waitlist'}
$dir=$new[0].FullName
$env:KAFE2_V3_WEB_LOCALDB=$n
dotnet tool run dotnet-ef database update 20261215073300_RestaurantWaitlist --no-build --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeRestaurantWebDbContext
if($LASTEXITCODE){throw 'Waitlist upgrade failed'}
function Sql($q){
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $n -b -W -h-1 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw ('Fixture SQL failed: '+($r -join ' '))}
 ($r -join '').Trim()
}
$waitA=[guid]::NewGuid();$waitB=[guid]::NewGuid();$holdA=[guid]::NewGuid();$holdB=[guid]::NewGuid();$a=[guid]::NewGuid();$b=[guid]::NewGuid()
$fixture=@"
DECLARE @br uniqueidentifier=(SELECT b.Id FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=2);
DECLARE @cafe uniqueidentifier=(SELECT b.Id FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=1);
DECLARE @seat uniqueidentifier=(SELECT TOP(1) r.Id FROM dbo.SeatResources r WHERE r.BranchId=@br);
DECLARE @buyerA uniqueidentifier=(SELECT TOP(1) u.Id FROM dbo.AspNetUsers u ORDER BY u.Id);
DECLARE @buyerB uniqueidentifier=(SELECT TOP(1) u.Id FROM dbo.AspNetUsers u WHERE u.Id<>@buyerA ORDER BY u.Id);
DECLARE @registered datetimeoffset='2026-12-15T10:00:00+00:00',@start datetimeoffset='2026-12-15T12:00:00+00:00',@end datetimeoffset='2026-12-15T16:00:00+00:00';
DECLARE @expire datetimeoffset='2026-12-15T10:10:00+00:00',@offer datetimeoffset='2026-12-15T10:02:00+00:00';
DECLARE @dedupe uniqueidentifier=NEWID();
INSERT v3.RestaurantWaitEntries(Id,BranchId,CustomerId,RequestKey,PartySize,RegisteredUtc,WindowStartUtc,WindowEndUtc,State,IsOpen)
 VALUES('$waitA',@br,@buyerA,@dedupe,2,@registered,@start,@end,1,1),
       ('$waitB',@br,@buyerB,NEWID(),2,@registered,@start,@end,1,1);
IF NOT EXISTS(SELECT 1 FROM v3.RestaurantWaitEntries a JOIN v3.RestaurantWaitEntries b ON b.Id='$waitB' AND a.Priority<b.Priority WHERE a.Id='$waitA')
 THROW 51290,'Registration priority not preserved',1;
BEGIN TRY
 INSERT v3.RestaurantWaitEntries(Id,BranchId,CustomerId,RequestKey,PartySize,RegisteredUtc,WindowStartUtc,WindowEndUtc,State,IsOpen)
 VALUES(NEWID(),@br,@buyerA,@dedupe,2,@registered,@start,@end,1,1);
 THROW 51291,'Duplicate wait request was accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER() NOT IN(2601,2627) THROW; END CATCH;
BEGIN TRY
 INSERT v3.RestaurantWaitEntries(Id,BranchId,CustomerId,RequestKey,PartySize,RegisteredUtc,WindowStartUtc,WindowEndUtc,State,IsOpen)
 VALUES(NEWID(),@cafe,@buyerA,NEWID(),2,@registered,@start,@end,1,1);
 THROW 51292,'Cafe wait request was accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51283 THROW; END CATCH;
INSERT dbo.Bookings(Id,BranchId,SeatResourceId,CustomerId,PartySize,StartsUtc,VisitEndsUtc,BlocksUntilUtc,HoldExpiresUtc,State)
VALUES('$holdA',@br,@seat,@buyerA,2,@start,DATEADD(minute,50,@start),DATEADD(minute,55,@start),@expire,1),
 ('$holdB',@br,@seat,@buyerB,2,DATEADD(hour,2,@start),DATEADD(minute,170,@start),DATEADD(minute,175,@start),@expire,1);
BEGIN TRY
 INSERT v3.RestaurantWaitInvitations(Id,BranchId,WaitEntryId,SeatId,SourceHoldBookingId,OfferedUtc,ExpiresUtc,State,IsActive)
 VALUES(NEWID(),@br,'$waitA',@seat,'$holdB',@offer,@expire,1,1);
 THROW 51293,'Hold for another customer was accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51284 THROW; END CATCH;
BEGIN TRY
 INSERT v3.RestaurantWaitInvitations(Id,BranchId,WaitEntryId,SeatId,SourceHoldBookingId,OfferedUtc,ExpiresUtc,State,IsActive)
 VALUES(NEWID(),@br,'$waitA',@seat,'$holdA',@offer,DATEADD(minute,1,@expire),1,1);
 THROW 51294,'Invitation outlived its core hold',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51284 THROW; END CATCH;
SELECT CONCAT(CONVERT(varchar(36),@br),'|',CONVERT(varchar(36),@seat));
"@
$parts=(Sql $fixture).Split('|');$br=[guid]::Parse($parts[0]);$seat=[guid]::Parse($parts[1])
function Worker($leaf,$id,$entry,$hold){
 $file=Join-Path $dir $leaf
 @"
SET NOCOUNT ON;
BEGIN TRY
  BEGIN TRANSACTION;
  INSERT v3.RestaurantWaitInvitations(Id,BranchId,WaitEntryId,SeatId,SourceHoldBookingId,OfferedUtc,ExpiresUtc,State,IsActive)
  VALUES('$id','$br','$entry','$seat','$hold','2026-12-15T10:02:00+00:00','2026-12-15T10:10:00+00:00',1,1);
  WAITFOR DELAY '00:00:00.500';
  COMMIT; PRINT 'SUCCESS';
END TRY BEGIN CATCH
  IF @@TRANCOUNT>0 ROLLBACK;
  IF ERROR_NUMBER() IN(2601,2627) PRINT 'DENIED'; ELSE THROW;
END CATCH;
"@ | Set-Content -LiteralPath $file
 $si=[Diagnostics.ProcessStartInfo]::new((Get-Command sqlcmd -CommandType Application).Source)
 $si.CreateNoWindow=$true;$si.UseShellExecute=$false;$si.RedirectStandardOutput=$true;$si.RedirectStandardError=$true
 foreach($x in '-I','-S','(localdb)\MSSQLLocalDB','-E','-d',$n,'-b','-W','-h','-1','-i',$file){$si.ArgumentList.Add($x)}
 [Diagnostics.Process]::Start($si)
}
$w=@()
try{
 $w+=Worker 'queue-race-a.sql' $a $waitA $holdA
 $w+=Worker 'queue-race-b.sql' $b $waitB $holdB
 $seen=@(foreach($pr in $w){
  if(!$pr.WaitForExit(20000)){throw 'Invitation race did not finish'}
  if($pr.ExitCode -ne 0){throw ('Invitation race SQL exception: '+$pr.StandardError.ReadToEnd()+$pr.StandardOutput.ReadToEnd())}
  $pr.StandardOutput.ReadToEnd().Trim()
 })
 if(($seen|Sort-Object)-join '|' -ne 'DENIED|SUCCESS'){throw "Expected one winner and one denial, got $($seen -join ',')"}
}finally{foreach($pr in $w){if(!$pr.HasExited){$pr.Kill();$pr.WaitForExit()};$pr.Dispose()}}
$winner=[guid]::Parse((Sql "SELECT CONVERT(varchar(36),Id) FROM v3.RestaurantWaitInvitations WHERE IsActive=1;"))
$nextId=if($winner -eq $a){$b}else{$a};$entry=if($winner -eq $a){$waitB}else{$waitA};$hold=if($winner -eq $a){$holdB}else{$holdA}
$q=@"
BEGIN TRY
 UPDATE v3.RestaurantWaitInvitations SET State=2,IsActive=0,ClosedUtc='2026-12-15T10:03:00+00:00',FinalBookingId=SourceHoldBookingId WHERE Id='$winner';
 THROW 51295,'Unconfirmed booking accepted as final',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51284 THROW; END CATCH;
UPDATE v3.RestaurantWaitInvitations SET State=3,IsActive=0,ClosedUtc='2026-12-15T10:04:00+00:00' WHERE Id='$winner';
INSERT v3.RestaurantWaitInvitations(Id,BranchId,WaitEntryId,SeatId,SourceHoldBookingId,OfferedUtc,ExpiresUtc,State,IsActive)
 VALUES('$nextId','$br','$entry','$seat','$hold','2026-12-15T10:04:00+00:00','2026-12-15T10:10:00+00:00',1,1);
UPDATE dbo.Bookings SET State=2,HoldExpiresUtc=NULL WHERE Id='$hold';
UPDATE v3.RestaurantWaitInvitations SET State=2,IsActive=0,ClosedUtc='2026-12-15T10:05:00+00:00',FinalBookingId=SourceHoldBookingId WHERE Id='$nextId';
SELECT CONCAT((SELECT COUNT(*) FROM v3.RestaurantWaitInvitations WHERE IsActive=1),'|',(SELECT COUNT(*) FROM v3.RestaurantWaitInvitations WHERE Id='$nextId' AND State=2 AND FinalBookingId='$hold'));
"@
if((Sql $q) -ne '0|1'){throw 'Release and confirmed same-source acceptance failed'}
'PASS: restaurant-only queue, ordered priority, retry duplicate rejected, V1 hold owner and deadline checked. Two concurrent invitations for one seat yielded exactly one active invite; only the same confirmed V1 booking may close the invitation.'
dotnet tool run dotnet-ef database update 20261215073000_RestaurantHallLayout --no-build --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeRestaurantWebDbContext
if($LASTEXITCODE -or (Sql "SELECT CASE WHEN OBJECT_ID('v3.RestaurantWaitEntries') IS NULL AND OBJECT_ID('v3.RestaurantHalls') IS NOT NULL THEN 1 ELSE 0 END;") -ne '1'){throw 'Waitlist rollback failed or removed prior layout'}
'PASS: waitlist rolled back only on its independent clone; existing layout schema remained. No live remotes, notifications, or payment.'
