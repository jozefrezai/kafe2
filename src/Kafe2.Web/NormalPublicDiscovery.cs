using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Opt-in read-only public catalog for the ordinary portal's explicitly configured city.</summary>
internal static class NormalPublicDiscovery
{
    private sealed record Scope(Guid City, TimeZoneInfo Zone, TimeProvider Clock);

    internal static async Task<IResult> ListAsync(HttpContext http, string? q, string? sort,
        decimal? lat, decimal? lon, CancellationToken ct)
    {
        if (!TryResolve(http, out var db, out var city, out var clock)) return Empty();
        var scope = await ReadScope(db, city, clock, ct);
        if (scope is null) return Empty();
        var ordering = sort switch { "name" => OfferSort.Name, "near" when lat.HasValue => OfferSort.Distance, _ => OfferSort.Discount };
        var offers = await new PublicOfferSearch(db, scope.Clock)
            .BrowseAsync(new OfferSearch(scope.City, q, ordering, lat, lon) { IncludePublicAddress = true }, ct);
        return Results.Ok(new { preview = false, catalogEnabled = true, offers });
    }

    internal static async Task<IResult> DetailAsync(HttpContext http, Guid branchId, Guid offerId,
        DateOnly? date, CancellationToken ct)
    {
        if (branchId == Guid.Empty || offerId == Guid.Empty ||
            !TryResolve(http, out var db, out var city, out var clock))
            return Results.NotFound();
        var scope = await ReadScope(db, city, clock, ct);
        if (scope is null || !await Visible(db, scope, branchId, offerId, ct))
            return Results.NotFound();

        var branch = await new PublicBranchReader(db).FindAsync(branchId, ct);
        if (branch is null || branch.CityId != scope.City) return Results.NotFound();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(scope.Clock.GetUtcNow(), scope.Zone).DateTime);
        var latest = today.AddDays(6);
        var day = date ?? today;
        if (day < today || day > latest) return Results.BadRequest();
        var items = (await new NormalPublicMenuReader(db, scope.Clock).ReadAsync(branchId, ct))
            .Select(i => new { i.VariantId, i.Name, i.Size, i.PriceRial, i.InStock, i.CategoryName }).ToArray();

        // Do not return an earlier branch or offer snapshot after concurrent unpublication.
        if (!await Visible(db, scope, branchId, offerId, ct)) return Results.NotFound();
        return Results.Ok(new { preview = false, catalogEnabled = true, catalogOnly = true, branch.Name, branch.Address, date = day,
            firstDate = today, lastDate = latest, slots = Array.Empty<object>(), menu = items });
    }

    private static bool TryResolve(HttpContext http, out KafeDbContext db, out Guid city, out TimeProvider clock)
    {
        db = null!;
        city = Guid.Empty;
        clock = null!;
        var config = http.RequestServices.GetRequiredService<IConfiguration>();
        if (!string.Equals(config["NormalPublicDiscovery:Enabled"], "true", StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(config["NormalPublicDiscovery:CityId"], "D", out city) || city == Guid.Empty ||
            http.RequestServices.GetService<KafeDbContext>() is not { } context)
            return false;
        db = context;
        clock = http.RequestServices.GetRequiredService<TimeProvider>();
        return true;
    }

    private static IResult Empty() => Results.Ok(new {
        preview = false, catalogEnabled = false, offers = Array.Empty<PublicOffer>()
    });

    private static async Task<Scope?> ReadScope(KafeDbContext db, Guid city, TimeProvider clock, CancellationToken ct)
    {
        var zoneId = await db.Cities.AsNoTracking().Where(c => c.Id == city).Select(c => c.TimeZoneId).SingleOrDefaultAsync(ct);
        return zoneId is not null && TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone)
            ? new(city, zone, new RequestClock(clock.GetUtcNow())) : null;
    }

    private static async Task<bool> Visible(KafeDbContext db, Scope scope, Guid branchId, Guid offerId, CancellationToken ct)
    {
        var local = TimeZoneInfo.ConvertTime(scope.Clock.GetUtcNow(), scope.Zone);
        var day = DateOnly.FromDateTime(local.DateTime);
        var yesterday = day.AddDays(-1);
        var time = TimeOnly.FromDateTime(local.DateTime);
        var minimum = (await new GlobalOfferFloorStore(db, scope.Clock).ReadAsync(ct)).MinimumBasisPoints;
        return await VisibleCandidates(db,scope.City,branchId,offerId,day,yesterday,time,minimum).AnyAsync(ct);
    }

    internal static IQueryable<Guid> VisibleCandidates(KafeDbContext db,Guid city,Guid branchId,Guid offerId,
        DateOnly day,DateOnly yesterday,TimeOnly time,int minimum)
    {
        var maximum=PublicOfferPublicationPolicy.HighestPubliclyEligibleBasisPoints;
        return (from branch in db.Branches.AsNoTracking()
                join offer in db.Set<BranchOffer>().AsNoTracking() on branch.Id equals offer.BranchId
                where branch.Id == branchId && branch.CityId == city &&
                    !branch.IsSuspended && branch.BusinessReview == ReviewState.Accepted && branch.MapReview == ReviewState.Accepted &&
                    branch.OwnerAcceptance == ReviewState.Accepted && branch.Latitude != null && branch.Longitude != null &&
                    offer.Id == offerId && offer.OwnerApproval == ReviewState.Accepted && offer.ManagerApproval == ReviewState.Accepted &&
                    offer.StoppedUtc == null && offer.DiscountBasisPoints >= minimum && offer.DiscountBasisPoints <= maximum &&
                    ((offer.FirstLocalDate <= day && offer.LastLocalDate >= day &&
                    ((offer.StartsAtLocal < offer.EndsAtLocal && offer.StartsAtLocal <= time && time < offer.EndsAtLocal) ||
                     (offer.StartsAtLocal > offer.EndsAtLocal && offer.StartsAtLocal <= time))) ||
                     (offer.FirstLocalDate <= yesterday && offer.LastLocalDate >= yesterday &&
                      offer.StartsAtLocal > offer.EndsAtLocal && time < offer.EndsAtLocal))
                select branch.Id);
    }

    private sealed class RequestClock(DateTimeOffset utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utc;
    }
}
