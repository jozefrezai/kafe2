
param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '\AKafe2_Demo_[a-f0-9]{12}\z' -or $Database -cne $env:KAFE2_WEB_SANDBOX){throw 'Only current isolated preview DB is allowed'}
$base='http://127.0.0.1:5202/api/discovery/ops'
function Need($condition,$text){if(!$condition){throw $text}}
function Owner([int]$alias){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 $null=Invoke-RestMethod "$base/signin" -Method Post -WebSession $session -Headers @{Origin='http://127.0.0.1:5202'} -ContentType 'application/json' -Body (@{role='owner';alias=$alias}|ConvertTo-Json -Compress)
 return $session
}
$one=Owner 1
$two=Owner 2
$x=Invoke-RestMethod "$base/growth-v2" -WebSession $one
$y=Invoke-RestMethod "$base/growth-v2" -WebSession $two
Need ($x.report.Count -eq 1 -and $x.report[0].bookings -eq 1 -and $x.totals.branches -eq 1 -and $y.report.Count -eq 1 -and $x.report[0].branchId -ne $y.report[0].branchId) 'Use fresh club fixture, distinct owners'
$primary=[guid]::Parse($x.report[0].branchId).ToString('D')
$foreign=[guid]::Parse($y.report[0].branchId).ToString('D')
$added=[guid]::NewGuid().ToString('D')
$outside=[guid]::NewGuid().ToString('D')
$sql=@"
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRAN;
DECLARE @seed uniqueidentifier=(SELECT TOP(1) Id FROM dbo.Bookings WHERE BranchId='$primary');
IF @seed IS NULL THROW 52019,'Fixture booking missing',1;
INSERT dbo.Branches(Id,BusinessId,CityId,Name,Address,Latitude,Longitude,BusinessReview,OwnerAcceptance,MapReview)
 SELECT '$added',BusinessId,CityId,N'موج دو آزمایشی',Address,Latitude,Longitude,BusinessReview,OwnerAcceptance,MapReview FROM dbo.Branches WHERE Id='$primary';
DECLARE @seat uniqueidentifier=NEWID(),@otherSeat uniqueidentifier=NEWID();
INSERT dbo.SeatResources(Id,BranchId,Label,Seats,OnlineSeats,DefaultVisitMinutes,CleanupMinutes,MinimumKind,MinimumRial)
 SELECT @seat,'$added','Synthetic report seat',Seats,OnlineSeats,DefaultVisitMinutes,CleanupMinutes,MinimumKind,MinimumRial FROM dbo.SeatResources WHERE Id=(SELECT SeatResourceId FROM dbo.Bookings WHERE Id=@seed);
INSERT dbo.SeatResources(Id,BranchId,Label,Seats,OnlineSeats,DefaultVisitMinutes,CleanupMinutes,MinimumKind,MinimumRial)
 SELECT @otherSeat,'$foreign','Synthetic foreign seat',Seats,OnlineSeats,DefaultVisitMinutes,CleanupMinutes,MinimumKind,MinimumRial FROM dbo.SeatResources WHERE Id=@seat;
INSERT dbo.Bookings(Id,BranchId,SeatResourceId,CustomerId,PartySize,StartsUtc,VisitEndsUtc,BlocksUntilUtc,HoldExpiresUtc,State)
 SELECT NEWID(),n.BranchId,n.SeatId,b.CustomerId,b.PartySize,DATEADD(minute,n.Shift,b.StartsUtc),DATEADD(minute,n.Shift,b.VisitEndsUtc),DATEADD(minute,n.Shift,b.BlocksUntilUtc),NULL,b.State
 FROM dbo.Bookings b CROSS JOIN (VALUES('$added',@seat,0),('$added',@seat,1440*-2),('$foreign',@otherSeat,0)) n(BranchId,SeatId,Shift) WHERE b.Id=@seed;
INSERT dbo.Bookings(Id,BranchId,SeatResourceId,CustomerId,PartySize,StartsUtc,VisitEndsUtc,BlocksUntilUtc,HoldExpiresUtc,State)
 SELECT '$outside','$added',@seat,CustomerId,PartySize,DATEADD(day,-55,StartsUtc),DATEADD(day,-55,VisitEndsUtc),DATEADD(day,-55,BlocksUntilUtc),NULL,State FROM dbo.Bookings WHERE Id=@seed;
COMMIT;
"@
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q $sql
if($LASTEXITCODE){throw 'Isolated two-branch fixture failed'}
$a=Invoke-RestMethod "$base/growth-v2" -WebSession $one
$b=Invoke-RestMethod "$base/growth-v2" -WebSession $two
Need ($a.totals.branches -eq 2 -and $a.totals.listedBranches -eq 2 -and $a.totals.bookings -eq 3) "Expected two own branches and three bookings: $($a.totals|ConvertTo-Json -Compress)"
Need ($a.totals.creditRial -ceq $x.totals.creditRial -and [decimal]$a.totals.creditRial -gt 0 -and $a.totals.debitRial -ceq $x.totals.debitRial) 'Finance failed to match seeded synthetic ledger'
Need ($foreign -notin @($a.report.branchId) -and $b.totals.branches -eq 1 -and $b.totals.bookings -eq 1 -and $a.report.Count -eq 2 -and $b.report.Count -eq 1) 'Owner scope leaked'
$r=Invoke-WebRequest "$base/growth-v2/owner" -Method Post -WebSession $two -Headers @{Origin='http://127.0.0.1:5202'} -ContentType 'application/json' -Body (@{action='list';branchId=$added}|ConvertTo-Json -Compress) -SkipHttpErrorCheck
Need ($r.StatusCode -eq 404) 'Cross-owner branch should be unavailable'
$q='?from='+[uri]::EscapeDataString([DateTimeOffset]::UtcNow.AddDays(-70).ToString('o'))+'&until='+[uri]::EscapeDataString([DateTimeOffset]::UtcNow.ToString('o'))
$wide=Invoke-RestMethod "$base/growth-v2$q" -WebSession $one
Need ($wide.totals.branches -eq 2 -and $wide.totals.bookings -eq 4) 'Date filter must change aggregate by the historical reservation only'
'PASS: first owner: 2 branches/3 current reservations and four on an extended range; second owner: 1 branch/1 booking; foreign branch denied; ledger totals match the isolated fixture.'
