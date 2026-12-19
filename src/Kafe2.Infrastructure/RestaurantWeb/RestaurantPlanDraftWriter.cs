using Kafe2.Application.RestaurantWeb;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum RestaurantPlanDraftStatus { Saved, NotFound, StaleRevision, InvalidGeometry }
public sealed record RestaurantPlanDraftResult(RestaurantPlanDraftStatus Status, Guid? VersionId = null, int? Revision = null);

/// <summary>Owner-scoped save of a new draft; never changes the live plan or a booking.</summary>
public sealed class RestaurantPlanDraftWriter(KafeRestaurantWebDbContext db, TimeProvider time)
{
    internal sealed record FloorRow(Guid Id);
    internal sealed record SeatRow(Guid Id, int Seats);
    internal sealed record VersionRow(Guid Id,int Revision,byte State);

    public async Task<RestaurantPlanDraftResult> SaveAsync(Guid owner,Guid branch,Guid hall,int expectedLatestRevision,
        IReadOnlyList<PlanFloorInput> floors,IReadOnlyList<PlanPlacementInput> placements,CancellationToken ct=default)
    {
        if(owner==Guid.Empty||branch==Guid.Empty||hall==Guid.Empty)
            return new(RestaurantPlanDraftStatus.NotFound);
        if(expectedLatestRevision<0||floors is null||placements is null||floors.Count is <1 or >12||placements.Count is <1 or >200)
            return new(RestaurantPlanDraftStatus.InvalidGeometry);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var authorized=(await db.Database.SqlQuery<int>($"""
            SELECT 1 AS [Value] FROM dbo.Branches b WITH(HOLDLOCK)
                JOIN dbo.Businesses z WITH(HOLDLOCK) ON z.Id=b.BusinessId
            WHERE b.Id={branch} AND z.Type=2 AND z.OwnerId={owner}
            """).ToListAsync(ct)).Count==1;
        if(!authorized) return new(RestaurantPlanDraftStatus.NotFound);
        if((await db.Database.SqlQuery<int>($"""
            SELECT 1 AS [Value] FROM v3.RestaurantHalls WITH(UPDLOCK,HOLDLOCK)
            WHERE Id={hall} AND BranchId={branch}
            """).ToListAsync(ct)).Count!=1) return new(RestaurantPlanDraftStatus.NotFound);
        var versions=await db.Database.SqlQuery<VersionRow>($"""
            SELECT Id,Revision,State FROM v3.RestaurantPlanVersions WITH(HOLDLOCK) WHERE HallId={hall} AND BranchId={branch}
              AND (State=2 OR Revision=(SELECT MAX(Revision) FROM v3.RestaurantPlanVersions WHERE HallId={hall} AND BranchId={branch}))
            """).ToListAsync(ct);
        var latest=versions.Count==0?0:versions.Max(v=>v.Revision);
        if(latest!=expectedLatestRevision||latest==int.MaxValue)
            return new(RestaurantPlanDraftStatus.StaleRevision,Revision:latest);
        var validFloors=(await db.Database.SqlQuery<FloorRow>($"""
            SELECT Id FROM v3.RestaurantFloors WITH(HOLDLOCK) WHERE HallId={hall}
            """).ToListAsync(ct)).Select(f=>f.Id).ToHashSet();
        if(floors.Any(f=>!validFloors.Contains(f.FloorId))) return new(RestaurantPlanDraftStatus.InvalidGeometry);
        // Capacity looks up V1 inventory in this branch and is not accepted from the editor request.
        var seats=(await db.Database.SqlQuery<SeatRow>($"""
            SELECT TOP(201) s.Id,s.Seats FROM dbo.SeatResources s WITH(HOLDLOCK)
              JOIN OPENJSON({System.Text.Json.JsonSerializer.Serialize(placements.Select(x=>x.SeatId).Distinct())})
                  WITH(SeatId uniqueidentifier '$') requested ON requested.SeatId=s.Id
            WHERE s.BranchId={branch}
            """).ToListAsync(ct)).ToDictionary(s=>s.Id,s=>s.Seats);
        if(!RestaurantPlanGeometry.IsValid(floors,seats,placements))
            return new(RestaurantPlanDraftStatus.InvalidGeometry);

        var id=Guid.NewGuid();var revision=latest+1;
        var live=versions.SingleOrDefault(v=>v.State==2)?.Id;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.RestaurantPlanVersions(Id,BranchId,HallId,Revision,State,CreatedUtc,ReplacesVersionId)
              VALUES({id},{branch},{hall},{revision},1,{time.GetUtcNow()},{live});
            INSERT v3.RestaurantPlanFloors(BranchId,HallId,PlanVersionId,FloorId,WidthMm,HeightMm)
              SELECT {branch},{hall},{id},FloorId,WidthMm,HeightMm
                FROM OPENJSON({System.Text.Json.JsonSerializer.Serialize(floors)})
                WITH(FloorId uniqueidentifier,WidthMm int,HeightMm int);
            INSERT v3.RestaurantSeatPlacements(BranchId,PlanVersionId,FloorId,SeatId,Xmm,Ymm,RotationDegrees)
              SELECT {branch},{id},FloorId,SeatId,Xmm,Ymm,RotationDegrees
                FROM OPENJSON({System.Text.Json.JsonSerializer.Serialize(placements)})
                WITH(FloorId uniqueidentifier,SeatId uniqueidentifier,Xmm int,Ymm int,RotationDegrees smallint);
            """,ct);
        await tx.CommitAsync(ct);
        return new(RestaurantPlanDraftStatus.Saved,id,revision);
    }
}
