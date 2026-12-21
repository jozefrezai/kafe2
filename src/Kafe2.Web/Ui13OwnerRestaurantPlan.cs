using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

internal static class Ui13OwnerRestaurantPlan
{
    private sealed record RestaurantHallListRow(Guid? HallId, string? Label);

    internal static void Map(RouteGroupBuilder area, string cookie)
    {
        area.MapGet("/branches/{branchId:guid}/restaurant-halls", async (
            Guid branchId, OrganizationSessions sessions, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Owner, ct);
            if (actor is null) return Results.Unauthorized();
            var restaurantType = (byte)Kafe2.Domain.Trading.VenueType.Restaurant;
            List<RestaurantHallListRow> rows;
            try
            {
                rows = await db.Database.SqlQuery<RestaurantHallListRow>($"""
                    SELECT TOP(101) h.Id HallId, h.Name Label
                    FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId
                    LEFT JOIN v3.RestaurantHalls h ON h.BranchId=b.Id
                    WHERE b.Id={branchId} AND z.Type={restaurantType} AND z.OwnerId={actor.UserId}
                    ORDER BY h.Name,h.Id
                    """).ToListAsync(ct);
            }
            catch (SqlException ex) when (ex.Number == 208)
            {
                return Results.NotFound();
            }
            if (rows.Count == 0) return Results.NotFound();
            if (rows.Count > 100) return Results.UnprocessableEntity();
            return Results.Ok(new { halls = rows.Where(r => r.HallId.HasValue)
                .Select(r => new { r.HallId, r.Label }) });
        });
        area.MapGet("/branches/{branchId:guid}/halls/{hallId:guid}/restaurant-plan", async (
            Guid branchId, Guid hallId, OrganizationSessions sessions, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Owner, ct);
            if (actor is null) return Results.Unauthorized();
            var options = new DbContextOptionsBuilder<KafeRestaurantWebDbContext>()
                .UseSqlServer(db.Database.GetDbConnection()).Options;
            await using var restaurant = new KafeRestaurantWebDbContext(options);
            RestaurantPlanSnapshotResult result;
            try
            {
                result = await new RestaurantPlanSnapshotReader(restaurant).ReadAsync(actor.UserId, branchId, hallId, ct);
            }
            catch (SqlException ex) when (ex.Number == 208)
            {
                // Older portal databases may not yet include the restaurant schema.
                return Results.NotFound();
            }
            if (result.Status == RestaurantPlanSnapshotStatus.CapacityExceeded)
                return Results.UnprocessableEntity();
            if (result is not { Status: RestaurantPlanSnapshotStatus.Found, Snapshot: { } plan })
                return Results.NotFound();

            return Results.Ok(new
            {
                plan.HallLabel, plan.LatestRevision, plan.PublishedRevision, plan.ViewingRevision,
                floors = plan.Floors.Select(f => new { f.FloorId, f.Label, f.Level, f.WidthMm, f.HeightMm }),
                inventory = plan.Inventory.Select(s => new { s.SeatId, s.Label, s.Capacity, s.WidthMm, s.DepthMm }),
                placements = plan.Placements.Select(p => new { p.FloorId, p.SeatId, xMm = p.Xmm, yMm = p.Ymm, p.RotationDegrees })
            });
        });
    }
}

