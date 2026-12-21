using Kafe2.Application.RestaurantWeb;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record RestaurantCustomerTable(string Label,int Capacity,int Xmm,int Ymm,
    int RotationDegrees,int WidthMm,int DepthMm);
public sealed record RestaurantCustomerFloor(string Label,int Level,int WidthMm,int HeightMm,
    IReadOnlyList<RestaurantCustomerTable> Tables);
public sealed record RestaurantCustomerPlan(string HallLabel,IReadOnlyList<RestaurantCustomerFloor> Floors);

/// <summary>Published orientation map only, not a quotation, claim of table availability, or access to drafts.</summary>
public sealed class RestaurantCustomerPlanReader(KafeRestaurantWebDbContext db)
{
    private sealed record HallRow(Guid? VersionId,string HallLabel);
    private sealed record FloorRow(Guid FloorId,string Label,int Level,int WidthMm,int HeightMm);
    private sealed record SeatRow(Guid FloorId,string Label,int Capacity,int PhysicalSeats,int Xmm,int Ymm,int RotationDegrees);

    public async Task<RestaurantCustomerPlan?> ReadAsync(Guid branch, Guid hall, CancellationToken ct=default)
    {
        if(branch==Guid.Empty||hall==Guid.Empty)return null;
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var accepted=(int)ReviewState.Accepted;
        var restaurant=(int)VenueType.Restaurant;
        var scope=(await db.Database.SqlQuery<int>($"""
            SELECT 1 AS [Value] FROM dbo.Branches b WITH(HOLDLOCK)
            JOIN dbo.Businesses z WITH(HOLDLOCK) ON z.Id=b.BusinessId
            WHERE b.Id={branch} AND z.Type={restaurant} AND b.IsSuspended=0 AND b.BusinessReview={accepted}
                AND b.OwnerAcceptance={accepted} AND b.MapReview={accepted}
                AND b.Latitude IS NOT NULL AND b.Longitude IS NOT NULL
            """).ToListAsync(ct)).SingleOrDefault();
        if(scope!=1)return null;
        var layout=(await db.Database.SqlQuery<HallRow>($"""
            SELECT p.Id VersionId,h.Name HallLabel FROM v3.RestaurantHalls h WITH(HOLDLOCK)
            LEFT JOIN v3.RestaurantPlanVersions p WITH(HOLDLOCK) ON p.HallId=h.Id AND p.BranchId=h.BranchId AND p.State=2
            WHERE h.BranchId={branch} AND h.Id={hall}
            """).ToListAsync(ct)).SingleOrDefault();
        if(layout?.VersionId is not {} version)return null;
        var floors=await db.Database.SqlQuery<FloorRow>($"""
            SELECT TOP(13) f.FloorId,l.Name Label,CONVERT(int,l.LevelNumber) [Level],f.WidthMm,f.HeightMm
            FROM v3.RestaurantPlanFloors f WITH(HOLDLOCK)
            JOIN v3.RestaurantFloors l WITH(HOLDLOCK) ON l.Id=f.FloorId AND l.HallId=f.HallId
            WHERE f.PlanVersionId={version} AND f.BranchId={branch} AND f.HallId={hall} ORDER BY l.LevelNumber
            """).ToListAsync(ct);
        var tables=await db.Database.SqlQuery<SeatRow>($"""
            SELECT TOP(201) p.FloorId,r.Label,CONVERT(int,r.OnlineSeats) Capacity,CONVERT(int,r.Seats) PhysicalSeats,p.Xmm,p.Ymm,
                CONVERT(int,p.RotationDegrees) RotationDegrees
            FROM v3.RestaurantSeatPlacements p WITH(HOLDLOCK)
            JOIN dbo.SeatResources r WITH(HOLDLOCK) ON r.Id=p.SeatId AND r.BranchId=p.BranchId
            WHERE p.PlanVersionId={version} AND p.BranchId={branch} AND r.OnlineSeats>0
            ORDER BY p.FloorId,r.Label,p.SeatId
            """).ToListAsync(ct);
        if(floors.Count is <1 or >12||tables.Count is <1 or >200)return null;
        await tx.CommitAsync(ct);
        return new(layout.HallLabel,floors.Select(f=>new RestaurantCustomerFloor(f.Label,f.Level,f.WidthMm,f.HeightMm,
            tables.Where(t=>t.FloorId==f.FloorId).Select(t=>
            {
                var (width,depth)=RestaurantPlanGeometry.Footprint(t.PhysicalSeats);
                return new RestaurantCustomerTable(t.Label,t.Capacity,t.Xmm,t.Ymm,t.RotationDegrees,width,depth);
            }).ToArray())).ToArray());
    }
}
