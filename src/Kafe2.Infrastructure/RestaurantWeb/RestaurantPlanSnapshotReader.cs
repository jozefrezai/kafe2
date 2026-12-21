using Kafe2.Application.RestaurantWeb;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum RestaurantPlanSnapshotStatus { Found, NotFound, CapacityExceeded }
public sealed record RestaurantPlanEditorFloor(Guid FloorId, string Label, short Level, int? WidthMm, int? HeightMm);
public sealed record RestaurantPlanEditorSeat(Guid SeatId, string Label, int Capacity, int WidthMm, int DepthMm);
public sealed record RestaurantPlanHistoryEntry(int Revision, string Status);
public sealed record RestaurantPlanSnapshot(
    string HallLabel, int LatestRevision, int? PublishedRevision,
    IReadOnlyList<RestaurantPlanEditorFloor> Floors, IReadOnlyList<RestaurantPlanEditorSeat> Inventory,
    IReadOnlyList<PlanPlacementInput> Placements, int? ViewingRevision = null,
    IReadOnlyList<RestaurantPlanHistoryEntry>? History = null);
public sealed record RestaurantPlanSnapshotResult(RestaurantPlanSnapshotStatus Status, RestaurantPlanSnapshot? Snapshot = null);

/// <summary>Reads one private editor snapshot on a consistent owner/branch/hall revision.</summary>
public sealed class RestaurantPlanSnapshotReader(KafeRestaurantWebDbContext db)
{
    private sealed record VersionRow(Guid Id, int Revision, byte State);
    private sealed record SeatRow(Guid Id, string Label, int Capacity);
    private sealed record PlacementRow(Guid FloorId, Guid SeatId, int Xmm, int Ymm, short RotationDegrees);

    public Task<RestaurantPlanSnapshotResult> ReadAsync(Guid owner, Guid branch, Guid hall, CancellationToken ct = default) =>
        ReadCoreAsync(owner, branch, hall, null, ct);

    public Task<RestaurantPlanSnapshotResult> ReadVersionAsync(Guid owner, Guid branch, Guid hall, int revision, CancellationToken ct = default) =>
        revision < 1 ? Task.FromResult(new RestaurantPlanSnapshotResult(RestaurantPlanSnapshotStatus.NotFound)) :
        ReadCoreAsync(owner, branch, hall, revision, ct);

    private async Task<RestaurantPlanSnapshotResult> ReadCoreAsync(Guid owner, Guid branch, Guid hall, int? revision, CancellationToken ct)
    {
        if (owner == Guid.Empty || branch == Guid.Empty || hall == Guid.Empty)
            return new(RestaurantPlanSnapshotStatus.NotFound);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var authorized = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS [Value] FROM dbo.Branches b WITH(HOLDLOCK)
                JOIN dbo.Businesses z WITH(HOLDLOCK) ON z.Id=b.BusinessId
            WHERE b.Id={branch} AND z.Type=2 AND z.OwnerId={owner}
            """).ToListAsync(ct);
        if (authorized.Count != 1) return new(RestaurantPlanSnapshotStatus.NotFound);
        // Same lock order as save/publication. No mixed revision while a mutation is in flight.
        var halls = await db.Database.SqlQuery<string>($"""
            SELECT Name AS [Value] FROM v3.RestaurantHalls WITH(HOLDLOCK)
            WHERE Id={hall} AND BranchId={branch}
            """).ToListAsync(ct);
        if (halls.Count != 1) return new(RestaurantPlanSnapshotStatus.NotFound);
        var versions = await db.Database.SqlQuery<VersionRow>($"""
            SELECT TOP(1) Id, Revision, State FROM v3.RestaurantPlanVersions WITH(HOLDLOCK)
            WHERE HallId={hall} AND BranchId={branch} ORDER BY Revision DESC
            """).ToListAsync(ct);
        var live = (await db.Database.SqlQuery<VersionRow>($"""
            SELECT Id,Revision,State FROM v3.RestaurantPlanVersions WITH(HOLDLOCK)
            WHERE HallId={hall} AND BranchId={branch} AND State=2
            """).ToListAsync(ct)).SingleOrDefault();
        var latest = versions.SingleOrDefault();
        var history = await db.Database.SqlQuery<VersionRow>($"""
            SELECT TOP(12) Id,Revision,State FROM v3.RestaurantPlanVersions WITH(HOLDLOCK)
            WHERE HallId={hall} AND BranchId={branch} AND State=3 ORDER BY Revision DESC
            """).ToListAsync(ct);
        // Only the latest draft that is based on the visible live plan is eligible to publish from this UI.
        var liveId=live?.Id;
        var publishable = latest is { State: 1 } && (await db.Database.SqlQuery<int>($"""
            SELECT 1 AS [Value] FROM v3.RestaurantPlanVersions WITH(HOLDLOCK)
            WHERE Id={latest.Id} AND (ReplacesVersionId={liveId}
                OR (ReplacesVersionId IS NULL AND {liveId} IS NULL))
            """).ToListAsync(ct)).Count==1;
        var readable = history.Concat(live is null ? [] : new[]{live}).Concat(latest is {State:1} ? new[]{latest} : []).ToArray();
        // Archived (including rolled back) plans never silently replace the live plan in the editor.
        var working = revision.HasValue ? readable.SingleOrDefault(v=>v.Revision==revision) :
            latest is {State:1 or 2} ? latest : live;
        if (revision.HasValue && working is null) return new(RestaurantPlanSnapshotStatus.NotFound);
        var workingVersion = working?.Id ?? Guid.Empty;
        var floors = await db.Database.SqlQuery<RestaurantPlanEditorFloor>($"""
            SELECT TOP(13) f.Id FloorId, f.Name Label, f.LevelNumber [Level], p.WidthMm, p.HeightMm
            FROM v3.RestaurantFloors f WITH(HOLDLOCK)
            LEFT JOIN v3.RestaurantPlanFloors p WITH(HOLDLOCK) ON p.FloorId=f.Id AND p.HallId={hall}
                AND p.BranchId={branch} AND p.PlanVersionId={workingVersion}
            WHERE f.HallId={hall} ORDER BY f.LevelNumber
            """).ToListAsync(ct);
        var inventory = await db.Database.SqlQuery<SeatRow>($"""
            SELECT TOP(201) s.Id,s.Label, CONVERT(int,s.Seats) Capacity FROM dbo.SeatResources s WITH(HOLDLOCK)
            WHERE s.BranchId={branch} AND s.Seats>0 ORDER BY s.Label,s.Id
            """).ToListAsync(ct);
        var placements = await db.Database.SqlQuery<PlacementRow>($"""
            SELECT TOP(201) p.FloorId,p.SeatId,p.Xmm,p.Ymm,p.RotationDegrees
            FROM v3.RestaurantSeatPlacements p WITH(HOLDLOCK)
            WHERE p.BranchId={branch} AND p.PlanVersionId={workingVersion}
            ORDER BY p.FloorId,p.SeatId
            """).ToListAsync(ct);
        if (floors.Count > 12 || inventory.Count > 200 || placements.Count > 200)
            return new(RestaurantPlanSnapshotStatus.CapacityExceeded);
        await tx.CommitAsync(ct);
        var seats = inventory.Select(s =>
        {
            var (width, depth) = RestaurantPlanGeometry.Footprint(s.Capacity);
            return new RestaurantPlanEditorSeat(s.Id, s.Label, s.Capacity, width, depth);
        }).ToArray();
        return new(RestaurantPlanSnapshotStatus.Found, new(halls[0], latest?.Revision ?? 0,
            live?.Revision, floors, seats,
            placements.Select(p => new PlanPlacementInput(p.FloorId, p.SeatId, p.Xmm, p.Ymm, p.RotationDegrees)).ToArray(),
            working?.Revision, readable.OrderByDescending(v=>v.Revision).Select(v=>new RestaurantPlanHistoryEntry(v.Revision,
                v.State==2 ? "live" : v.State==3 ? "archived" : publishable ? "draft" : "stale-draft")).ToArray()));
    }
}

