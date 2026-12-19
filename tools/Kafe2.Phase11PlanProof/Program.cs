using Kafe2.Application.RestaurantWeb;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

var database=Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB");
if(!OperatingSystem.IsWindows()||database is null||!Regex.IsMatch(database,@"\AKafe2_Demo_[a-f0-9]{12}\z")||
  database!=Environment.GetEnvironmentVariable("KAFE2_PLAN_PROOF_DB")||
  !Guid.TryParseExact(Environment.GetEnvironmentVariable("KAFE2_PLAN_PROOF_MARKER"),"D",out var marker)||marker==Guid.Empty)
    throw new InvalidOperationException("Set an independently marked synthetic Windows LocalDB proof.");
var factory=new KafeRestaurantWebDesignFactory();
using var db=factory.CreateDbContext([]);
void Check(bool ok,string label){if(!ok)throw new InvalidOperationException(label);Console.WriteLine("PASS: "+label);}
ReviewReceiptProof.Run(Check);
var clock=TimeProvider.System;
Check((await db.Database.SqlQuery<int>($"""
    SELECT CASE WHEN COUNT(*)=1 AND SUM(CASE WHEN Marker={marker} THEN 1 ELSE 0 END)=1 THEN 1 ELSE 0 END AS [Value]
      FROM dbo.Phase11PlanProofMarker
    """).ToListAsync()).Single()==1,"isolated database marker and integrated LocalDB authentication");
var ownerData=(await db.Database.SqlQuery<ScopeRow>($"""
    SELECT TOP(1) br.Id BranchId,b.OwnerId
      FROM dbo.Branches br JOIN dbo.Businesses b ON b.Id=br.BusinessId
    WHERE b.Type=2 ORDER BY br.Id
    """).ToListAsync()).Single();
var (branch,owner)=ownerData;
var other=(await db.Database.SqlQuery<Guid>($"""
    SELECT TOP(1) s.Id AS [Value] FROM dbo.SeatResources s WHERE s.BranchId<>{branch} ORDER BY s.Id
    """).ToListAsync()).Single();
Guid[] seats=[Guid.NewGuid(),Guid.NewGuid()];
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT dbo.SeatResources(Id,BranchId,Label,Seats,OnlineSeats,DefaultVisitMinutes,CleanupMinutes,MinimumKind,MinimumRial)
      VALUES({seats[0]},{branch},{seats[0].ToString("N")},2,0,60,10,0,0),
            ({seats[1]},{branch},{seats[1].ToString("N")},4,0,60,10,0,0);
    """);
var oldBookings=(await db.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS [Value] FROM dbo.Bookings").ToListAsync()).Single();
var hall=Guid.NewGuid();var floor=Guid.NewGuid();var secondFloor=Guid.NewGuid();
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT v3.RestaurantHalls(Id,BranchId,Name) VALUES({hall},{branch},{hall.ToString("N")});
    INSERT v3.RestaurantFloors(Id,HallId,LevelNumber,Name) VALUES({floor},{hall},1,N'همکف'),({secondFloor},{hall},2,N'طبقهٔ بالا');
    """);
PlanFloorInput[] floors=[new(floor,6400,4200),new(secondFloor,4800,3100)];
PlanPlacementInput[] clear=[new(floor,seats[0],1600,1400,0),new(floor,seats[1],3800,2400,35)];
var reader=new RestaurantPlanSnapshotReader(db);
var empty=(await reader.ReadAsync(owner,branch,hall)).Snapshot;
Check(empty is {LatestRevision:0,PublishedRevision:null,Placements.Count:0}&&
      empty.Floors.Count==2&&empty.Floors[0] is {WidthMm:null}&&empty.Floors[0].FloorId==floor&&
      empty.Inventory.Single(s=>s.SeatId==seats[1]) is {WidthMm:1180,DepthMm:850,Capacity:4}&&
      empty.Inventory.All(s=>s.SeatId!=other),"empty editor snapshot lists only trusted branch inventory with authoritative footprints");
Check((await reader.ReadAsync(Guid.NewGuid(),branch,hall)).Status==RestaurantPlanSnapshotStatus.NotFound&&
      (await reader.ReadAsync(owner,Guid.NewGuid(),hall)).Status==RestaurantPlanSnapshotStatus.NotFound&&
      (await reader.ReadAsync(owner,branch,Guid.NewGuid())).Status==RestaurantPlanSnapshotStatus.NotFound,
      "editor snapshot is private to the restaurant owner and assigned branch and hall");

var w=new RestaurantPlanDraftWriter(db,clock);
Check((await w.SaveAsync(Guid.NewGuid(),branch,hall,0,floors,clear)).Status==RestaurantPlanDraftStatus.NotFound&&
      (await w.SaveAsync(owner,branch,Guid.NewGuid(),0,floors,clear)).Status==RestaurantPlanDraftStatus.NotFound,
      "non-owner and unrelated hall cannot create drafts");
Check((await w.SaveAsync(owner,branch,hall,0,floors,[clear[0],clear[1] with { SeatId=other }])).Status==RestaurantPlanDraftStatus.InvalidGeometry&&
      (await w.SaveAsync(owner,branch,hall,0,floors,[clear[0],clear[1] with { SeatId=seats[0] }])).Status==RestaurantPlanDraftStatus.InvalidGeometry,
      "foreign table and duplicate seat identity are refused");
Check((await w.SaveAsync(owner,branch,hall,0,floors,[clear[0] with { Xmm=30,RotationDegrees=45 }])).Status==RestaurantPlanDraftStatus.InvalidGeometry&&
      (await w.SaveAsync(owner,branch,hall,0,floors,[clear[0],clear[1] with { Xmm=1650,Ymm=1490 }])).Status==RestaurantPlanDraftStatus.InvalidGeometry,
      "server rejects a rotated protrusion and table collision against inventory-based footprints");
var saved=await w.SaveAsync(owner,branch,hall,0,floors,clear);
Check(saved is {Status:RestaurantPlanDraftStatus.Saved,VersionId:not null,Revision:1},"valid plan is saved as a new draft");
var version=saved.VersionId!.Value;
Check((await db.Database.SqlQuery<int>($"""
    SELECT COUNT(*) AS [Value] FROM v3.RestaurantSeatPlacements WHERE PlanVersionId={version}
    """).ToListAsync()).Single()==2&&
    (await db.Database.SqlQuery<int>($"""
    SELECT COUNT(*) AS [Value] FROM v3.RestaurantPlanVersions WHERE HallId={hall} AND State=2
    """).ToListAsync()).Single()==0,"save persists both placements without publishing the draft");
Check((await w.SaveAsync(owner,branch,hall,0,floors,clear)) is {Status:RestaurantPlanDraftStatus.StaleRevision,Revision:1},
    "same starting revision cannot create a duplicate draft");
Check(await new RestaurantLayoutPublicationWriter(db,clock).ChangeAsync(owner,branch,hall,version,null)==RestaurantPlanChange.Applied,
    "existing owner publication service accepts the saved draft without changing reservations");
async Task<RestaurantPlanDraftResult> Compete(int dx){
 await using var rival=factory.CreateDbContext([]);
 return await new RestaurantPlanDraftWriter(rival,clock).SaveAsync(owner,branch,hall,1,floors,[clear[0],clear[1] with { Xmm=3800+dx }]);
}
var r=await Task.WhenAll(Compete(-250),Compete(250));
Check(r.Count(x=>x.Status==RestaurantPlanDraftStatus.Saved)==1&&r.Count(x=>x.Status==RestaurantPlanDraftStatus.StaleRevision)==1,
    "hall lock serializes two independent saves against the same starting revision");
Check((await db.Database.SqlQuery<int>($"""
    SELECT COUNT(*) AS [Value] FROM v3.RestaurantPlanVersions WHERE HallId={hall} AND Id={version} AND State=2
    """).ToListAsync()).Single()==1&&
    (await db.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS [Value] FROM dbo.Bookings").ToListAsync()).Single()==oldBookings,
    "later draft leaves the live revision and existing reservation count unchanged");
var view=(await reader.ReadAsync(owner,branch,hall)).Snapshot;
Check(view is {LatestRevision:2,PublishedRevision:1,Placements.Count:2}&&view.Floors[0].WidthMm==6400&&
      view.Placements.Single(p=>p.SeatId==seats[1]).Xmm is 3550 or 4050,
      "read after save restores winning draft independently of the live revision");

var winningId=r.Single(p=>p.Status==RestaurantPlanDraftStatus.Saved).VersionId!.Value;
var publisher=new RestaurantLayoutPublicationWriter(db,clock);
Check(await publisher.ChangeAsync(owner,branch,hall,winningId,version)==RestaurantPlanChange.Applied&&
      await publisher.ChangeAsync(owner,branch,hall,version,winningId,restoreArchived:true)==RestaurantPlanChange.Applied,
      "editor fixture publishes a newer revision and restores the earlier one");
var restored=(await reader.ReadAsync(owner,branch,hall)).Snapshot;
Check(restored is {LatestRevision:2,PublishedRevision:1}&&restored.Placements.Single(p=>p.SeatId==seats[1]).Xmm==3800,
      "after rollback the snapshot loads live coordinates but preserves latest revision for stale-save protection");



var customer=new RestaurantCustomerPlanReader(db);
await db.Database.ExecuteSqlInterpolatedAsync($"""
    UPDATE dbo.Branches SET BusinessReview=1,OwnerAcceptance=1,MapReview=1,Latitude=28.97,Longitude=50.83 WHERE Id={branch};
    UPDATE dbo.SeatResources SET OnlineSeats=1 WHERE Id={seats[0]};
    """);
await PlanHttpsProof.Run(db,branch,hall,owner,floors,clear,oldBookings,Check);

var publicView=await customer.ReadAsync(branch,hall);
Check(publicView?.Floors[0].Tables.Single() is {Xmm:1600,Capacity:1,WidthMm:960},
    "customer reader sees only active layout and online tables, not draft positions or staff-only tables");
Check(await customer.ReadAsync(branch,Guid.NewGuid()) is null && await customer.ReadAsync(Guid.NewGuid(),hall) is null,
    "customer reader refuses mismatched branch, unknown hall and unscoped lookups");
var eligibility=new RestaurantWaitEntryEligibility(db,clock);
var options=await eligibility.ReadAsync(branch);
Check(options is {MaximumParty:>=1 and <=100,AdvanceDays:>=1,MaximumWindowMinutes:>=15} &&
      options.ServerUtc.Offset==TimeSpan.Zero && TimeZoneInfo.TryFindSystemTimeZoneById(options.TimeZoneId,out _),
    "waitlist option uses approved restaurant, actual online party range, server UTC and branch timezone");
var cafe=(await db.Database.SqlQuery<Guid>($"""
    SELECT TOP(1) b.Id AS [Value] FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId
    WHERE z.Type=1 ORDER BY b.Id
    """).ToListAsync()).Single();
await db.Database.ExecuteSqlInterpolatedAsync($"""
    UPDATE dbo.Branches SET BusinessReview=1,OwnerAcceptance=1,MapReview=1,Latitude=28.97,Longitude=50.83 WHERE Id={cafe};
    UPDATE dbo.SeatResources SET OnlineSeats=Seats WHERE BranchId={cafe} AND Seats>0;
    """);
Check(await eligibility.ReadAsync(cafe) is null && await eligibility.ReadAsync(Guid.NewGuid()) is null,
    "waitlist option is hidden for even an approved cafe with online tables, and for unknown branches");
await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.Branches SET BusinessReview=2 WHERE Id={branch};");
Check(await customer.ReadAsync(branch,hall) is null,"customer reader hides the plan as soon as branch approval is withdrawn");
Check(await eligibility.ReadAsync(branch) is null,"waitlist option is removed when restaurant approval is withdrawn");

sealed record ScopeRow(Guid BranchId,Guid OwnerId);
