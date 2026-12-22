using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Kafe2.Infrastructure.Persistence;

namespace Kafe2.Web;

internal static class Ui13OwnerOperations
{
    internal static void Map(RouteGroupBuilder area, string cookie)
    {
        Ui13OwnerRestaurantPlan.Map(area, cookie);
        const string offers = "/branches/{branchId:guid}/offers";
        area.MapGet(offers, async (Guid branchId, OrganizationSessions sessions, KafeDbContext db,
            HttpContext http, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Owner, ct);
            if (actor is null) return Results.Unauthorized();
            if (await OwnerZone(db, actor.UserId, branchId, ct) is null) return Results.NotFound();
            var floor = await new GlobalOfferFloorStore(db, TimeProvider.System).ReadAsync(ct);
            return Results.Ok(new { minimumPercent = floor.MinimumBasisPoints / 100m });
        });
        area.MapPost(offers, async (Guid branchId, OwnerOffer input, OrganizationSessions sessions,
            KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Owner, ct);
            if (actor is null) return Results.Unauthorized();
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            var zone = await OwnerZone(db, actor.UserId, branchId, ct);
            if (zone is null) return Results.NotFound();
            var floor = await new GlobalOfferFloorStore(db, TimeProvider.System).ReadForMutationAsync(ct);
            var minimum = floor.MinimumBasisPoints;
            var now = DateTimeOffset.UtcNow;
            var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
            if (input.Percent < minimum / 100m || input.Percent > 100 || decimal.Round(input.Percent, 2) != input.Percent ||
                input.First > input.Last || input.First < DateOnly.FromDateTime(local) || input.Start == input.End ||
                !HasFutureOfferEnd(input.Last, input.Start, input.End, local) || input.Quota <= 0)
                return Results.BadRequest(new { minimumPercent = minimum / 100m });
            var id = Guid.NewGuid();
            db.Add(new BranchOffer { Id = id, BranchId = branchId, DraftedById = actor.UserId,
                FirstLocalDate = input.First, LastLocalDate = input.Last, StartsAtLocal = input.Start,
                EndsAtLocal = input.End, DiscountBasisPoints = (int)(input.Percent * 100), QuotaPerWindow = input.Quota,
                OwnerApproval = ReviewState.Accepted, ManagerApproval = ReviewState.Pending });
            foreach (var action in new[] { "OfferDrafted", "OfferOwnerAccepted" })
                db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor.UserId, BranchId = branchId,
                    TargetId = id, TargetKind = "BranchOffer", Action = action, RecordedUtc = now, CorrelationId = id });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { id });
        });
        const string publication = "/branches/{branchId:guid}/menu-publication";
        area.MapGet(publication, async (Guid branchId, OrganizationSessions sessions, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Owner, ct);
            if (actor is null) return Results.Unauthorized();
            if (await OwnerZone(db, actor.UserId, branchId, ct) is null) return Results.NotFound();
            var isPublic = await new PublicBranchReader(db).FindAsync(branchId, ct) is not null;
            var items = await db.Set<MenuItem>().AsNoTracking().Where(x => x.BranchId == branchId)
                .OrderBy(x => x.Name).ThenBy(x => x.Id).Select(x => new { x.Id, x.Name, x.IsActive })
                .Take(101).ToListAsync(ct);
            return Results.Ok(new { isPublic, items = items.Take(100), truncated = items.Count > 100 });
        });
        area.MapPost(publication + "/{itemId:guid}", async (Guid branchId, Guid itemId, Publication input,
            OrganizationSessions sessions, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Owner, ct);
            if (actor is null) return Results.Unauthorized();
            if (await OwnerZone(db, actor.UserId, branchId, ct) is null) return Results.NotFound();
            if (input.Publish && await new PublicBranchReader(db).FindAsync(branchId, ct) is null)
                return Results.Conflict(new { reason = "branch" });
            var result = await new MenuPublicationWriter(db, TimeProvider.System)
                .SetPublishedAsync(actor.UserId, branchId, itemId, input.Publish, ct);
            return result switch
            {
                MenuPublishOutcome.Changed or MenuPublishOutcome.Replayed =>
                    Results.Ok(new { active = input.Publish, changed = result == MenuPublishOutcome.Changed }),
                MenuPublishOutcome.PrerequisiteMissing => Results.Conflict(new { reason = "item" }),
                MenuPublishOutcome.Forbidden or MenuPublishOutcome.Missing => Results.NotFound(),
                _ => Results.BadRequest()
            };
        });

        const string blocks = "/branches/{branchId:guid}/table-blocks";
        area.MapGet(blocks, async (Guid branchId, OrganizationSessions sessions, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Owner, ct);
            if (actor is null) return Results.Unauthorized();
            var zone = await OwnerZone(db, actor.UserId, branchId, ct);
            if (zone is null) return Results.NotFound();
            var now = DateTimeOffset.UtcNow;
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
            var seats = await db.SeatResources.AsNoTracking().Where(x => x.BranchId == branchId)
                .OrderBy(x => x.Label).Select(x => new { x.Id, x.Label }).Take(201).ToArrayAsync(ct);
            if (seats.Length > 200) return Results.BadRequest();
            var closures = await db.Set<BranchClosure>().AsNoTracking()
                .Where(x => x.BranchId == branchId && x.EndsUtc > now && x.StartsUtc < now.AddDays(8))
                .OrderBy(x => x.StartsUtc).Select(x => new { x.SeatResourceId, x.StartsUtc, x.EndsUtc })
                .Take(101).ToListAsync(ct);
            return Results.Ok(new { seats, days = Enumerable.Range(0, 7).Select(today.AddDays),
                truncated = closures.Count > 100, closures = closures.Take(100).Select(x => new {
                    x.SeatResourceId, start = TimeZoneInfo.ConvertTime(x.StartsUtc, zone),
                    end = TimeZoneInfo.ConvertTime(x.EndsUtc, zone) }) });
        });
        area.MapPost(blocks, async (Guid branchId, TableBlock input, OrganizationSessions sessions,
            KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Owner, ct);
            if (actor is null) return Results.Unauthorized();
            var zone = await OwnerZone(db, actor.UserId, branchId, ct);
            if (zone is null) return Results.NotFound();
            var now = DateTimeOffset.UtcNow;
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
            var start = input.Day.ToDateTime(input.Start);
            var end = input.Day.ToDateTime(input.End);
            if (input.SeatId == Guid.Empty || input.Day < today || input.Day > today.AddDays(6) || end <= start ||
                input.Start.Ticks % TimeSpan.TicksPerMinute != 0 || input.End.Ticks % TimeSpan.TicksPerMinute != 0 ||
                zone.IsInvalidTime(start) || zone.IsInvalidTime(end) || zone.IsAmbiguousTime(start) || zone.IsAmbiguousTime(end))
                return Results.BadRequest();
            var block = new CalendarBlock(Guid.NewGuid(), branchId, input.SeatId,
                TimeZoneInfo.ConvertTimeToUtc(start, zone), TimeZoneInfo.ConvertTimeToUtc(end, zone));
            if (block.StartsUtc <= now) return Results.BadRequest();
            var result = await new CapacityCalendarWriter(db, TimeProvider.System).BlockAsync(actor.UserId, block, ct);
            return result switch
            {
                CalendarWriteOutcome.Recorded => Results.Ok(new { block.Id }),
                CalendarWriteOutcome.Collision or CalendarWriteOutcome.ChangedRequest => Results.Conflict(),
                CalendarWriteOutcome.Missing or CalendarWriteOutcome.Forbidden => Results.NotFound(),
                _ => Results.BadRequest()
            };
        });
        area.MapPost("/branches/{branchId:guid}/seats", async (Guid branchId, OwnerSeat input,
            OrganizationSessions sessions, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Owner, ct);
            if (actor is null) return Results.Unauthorized();
            var writer = new OwnerCatalogWriter(db, TimeProvider.System);
            return Response(await writer.CreateSeatAsync(actor.UserId, branchId, input, ct), false);
        });
        area.MapPost("/branches/{branchId:guid}/menu-drafts", async (Guid branchId, OwnerMenuDraft input,
            OrganizationSessions sessions, KafeDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Owner, ct);
            if (actor is null) return Results.Unauthorized();
            var writer = new OwnerCatalogWriter(db, TimeProvider.System);
            return Response(await writer.CreateMenuDraftAsync(actor.UserId, branchId, input, ct), true);
        });
    }

    private static bool HasFutureOfferEnd(DateOnly last, TimeOnly start, TimeOnly end, DateTime local)
    {
        // Last is the last start date. An overnight window ends on the following local day.
        if (start > end)
        {
            if (last == DateOnly.MaxValue) return false;
            last = last.AddDays(1);
        }
        return last.ToDateTime(end) > local;
    }

    private sealed record OwnerOffer(DateOnly First, DateOnly Last,
        [property: System.Text.Json.Serialization.JsonRequired] TimeOnly Start,
        [property: System.Text.Json.Serialization.JsonRequired] TimeOnly End, decimal Percent, int Quota);
    private sealed record Publication([property: System.Text.Json.Serialization.JsonRequired] bool Publish);
    private sealed record TableBlock(Guid SeatId, DateOnly Day, [property: System.Text.Json.Serialization.JsonRequired] TimeOnly Start, TimeOnly End);

    private static async Task<TimeZoneInfo?> OwnerZone(KafeDbContext db, Guid actor, Guid id, CancellationToken ct)
    {
        var zone = await (from branch in db.Branches
                          join business in db.Businesses on branch.BusinessId equals business.Id
                          join city in db.Cities on branch.CityId equals city.Id
                          where branch.Id == id && business.OwnerId == actor && branch.OwnerAcceptance == ReviewState.Accepted
                          select city.TimeZoneId).SingleOrDefaultAsync(ct);
        return zone is null ? null : TimeZoneInfo.FindSystemTimeZoneById(zone);
    }

    private static IResult Response(OwnerCreateResult result, bool menu) => result.Status switch
    {
        OwnerCreateStatus.Created => menu ? Results.Ok(new { itemId = result.Id, published = false })
            : Results.Ok(new { seatId = result.Id }),
        OwnerCreateStatus.Invalid => Results.BadRequest(new { message = menu
            ? "دسته، نام، اندازه، قیمت، موجودی و زمان آماده‌سازی را بررسی کنید."
            : "نام میز، ظرفیت، زمان و حداقل خرید را بررسی کنید." }),
        OwnerCreateStatus.Duplicate => Results.Conflict(new { message = "این نام در شعبه ثبت شده است." }),
        _ => Results.NotFound()
    };
}
