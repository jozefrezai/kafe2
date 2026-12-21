using System.Data.Common;
using System.Globalization;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web.Api;

internal static class CatalogV1
{
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        // Called only for the loopback LocalDB sandbox. Do not mount preview identity,
        // fake payments, or role routes here. Production requires separate verified wiring.
        CatalogGuidanceV1.MapLocal(endpoints,SandboxElapsedClock.Instance);
        var api = endpoints.MapGroup("/api/v1");
        api.AddEndpointFilter(async (request, next) =>
        {
            request.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(request); }
            catch (DbException) { return Problem(503, "catalog_unavailable", "Catalog temporarily unavailable."); }
        });

        api.MapGet("/cities", async (KafeDbContext db, CancellationToken ct) =>
        {
            var rows = await db.Cities.AsNoTracking().OrderBy(x => x.Name).ThenBy(x => x.Id).Take(100)
                .Select(x => new CityDto(x.Id, x.Name, x.TimeZoneId)).ToArrayAsync(ct);
            return Results.Ok(new ListDto<CityDto>(rows));
        });
        api.MapGet("/cafes", (HttpContext http, KafeDbContext db, CancellationToken ct) => Search(http, db, VenueType.Cafe, ct));
        api.MapGet("/restaurants", (HttpContext http, KafeDbContext db, CancellationToken ct) => Search(http, db, VenueType.Restaurant, ct));
        api.MapGet("/search", (HttpContext http, KafeDbContext db, CancellationToken ct) => Search(http, db, null, ct));

        api.MapGet("/branches/{branchId}", async Task<IResult> (string branchId, KafeDbContext db, CancellationToken ct) =>
        {
            if (!ReadGuid(branchId, out var id)) return Bad();
            var row = await new PublicBranchReader(db).FindAsync(id, ct);
            if (row is null) return Missing();
            return Results.Ok(new BranchDto(row.Id, row.CityId, row.Name, row.Address, Kind(row.Kind),
                row.Latitude, row.Longitude));
        });
        api.MapGet("/branches/{branchId}/menu", async Task<IResult> (string branchId, KafeDbContext db, CancellationToken ct) =>
        {
            if (!ReadGuid(branchId, out var id)) return Bad();
            if (await new PublicBranchReader(db).FindAsync(id, ct) is null) return Missing();
            var rows = await new VersionedMenuPrices(db, SandboxElapsedClock.Instance).PublicMenuAsync(id, ct);
            return Results.Ok(new ListDto<MenuDto>(rows.Take(100).Select(x => new MenuDto(x.ItemId, x.VariantId,
                x.Name, x.Size, x.Ingredients, x.PriceRial, x.PreparationMinutes, x.InStock)).ToArray()));
        });
        api.MapGet("/branches/{branchId}/availability", async Task<IResult>
            (string branchId, HttpContext http, KafeDbContext db, CancellationToken ct) =>
        {
            var q = http.Request.Query;
            if (!Parameters(q, "offerId", "date", "party") || !ReadGuid(branchId, out var id) ||
                !ReadGuid(q["offerId"].ToString(), out var offer) ||
                !DateOnly.TryParseExact(q["date"].ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day) || !Int(q, "party", 2, 1, 12, out var party)) return Bad();
            var reader = new AvailabilityGridReader(db, SandboxElapsedClock.Instance);
            var result = await reader.ReadAsync(id, offer, day, party, ct);
            if (result is null) return Missing();
            return Results.Ok(new AvailabilityDto(result.LocalDate, result.TimeZone, result.Slots.Take(96)
                .Select(s => new SlotDto(s.StartsUtc, s.Tables.Count, s.Tables.Min(t => t.MinimumRial))).ToArray()));
        });
        api.MapGet("/branches/{branchId}/rating", async Task<IResult>
            (string branchId, HttpContext http, KafeDbContext db, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0 || !ReadGuid(branchId, out var id)) return Bad();
            var aggregate = await new CustomerEngagementWriter(db, SandboxElapsedClock.Instance).PublicStarsAsync(id, ct);
            if (aggregate is null) return Missing();
            return Results.Ok(new BranchRatingDto(id, aggregate.Count, aggregate.Average));
        });
        api.MapGet("/maps", () => Results.Ok(new MapDto("bushehr-osm-local", "walking", "web-local",
            "/maps/bushehr-streets.json", "https://www.openstreetmap.org/copyright")));
    }

    private static async Task<IResult> Search(HttpContext http, KafeDbContext db, VenueType? fixedKind, CancellationToken ct)
    {
        var q = http.Request.Query;
        if (!Parameters(q, "cityId", "q", "sort", "lat", "lon", "venueType", "limit") ||
            !ReadGuid(q["cityId"].ToString(), out var city) || q["q"].ToString().Length > 120 ||
            !Int(q, "limit", 30, 1, 100, out var limit) ||
            !Coordinate(q, "lat", 90, out var lat) || !Coordinate(q, "lon", 180, out var lon) ||
            lat.HasValue != lon.HasValue) return Bad();
        var sort = q["sort"].ToString() switch
        { "" or "discount" => OfferSort.Discount, "near" => OfferSort.Distance, "name" => OfferSort.Name, _ => (OfferSort)0 };
        if (sort == 0 || sort == OfferSort.Distance && lat is null) return Bad();
        var venue = q["venueType"].ToString() switch
        { "" => fixedKind, "cafe" => VenueType.Cafe, "restaurant" => VenueType.Restaurant, _ => (VenueType)0 };
        if (venue == 0 || fixedKind is not null && q.ContainsKey("venueType")) return Bad();
        if (!await db.Cities.AsNoTracking().AnyAsync(x => x.Id == city, ct)) return Missing();
        IReadOnlyList<PublicOffer> rows;
        try { rows = await new PublicOfferSearch(db, SandboxElapsedClock.Instance)
            .BrowseAsync(new OfferSearch(city, q["q"].ToString(), sort, lat, lon, VenueType: venue, Take: limit), ct); }
        catch (InvalidOperationException e) when (e.Message.StartsWith("Search candidate limit exceeded.", StringComparison.Ordinal))
        { return Problem(422, "filter_too_broad", "Narrow the search filters."); }
        return Results.Ok(new ListDto<OfferDto>(rows.Select(x => new OfferDto(x.BranchId, x.BranchName, x.Address,
            Kind(x.VenueType), x.Latitude, x.Longitude, x.OfferId, x.DiscountBasisPoints, x.DistanceKilometers)).ToArray()));
    }

    private static bool Parameters(IQueryCollection q, params string[] allowed) =>
        q.All(x => x.Value.Count == 1 && allowed.Contains(x.Key, StringComparer.Ordinal));
    private static bool ReadGuid(string text, out Guid value) => Guid.TryParseExact(text, "D", out value) && value != Guid.Empty;
    private static bool Int(IQueryCollection q, string key, int fallback, int min, int max, out int result)
    {
        result = fallback;
        return !q.ContainsKey(key) || int.TryParse(q[key], NumberStyles.None, CultureInfo.InvariantCulture, out result)
            && result >= min && result <= max;
    }
    private static bool Coordinate(IQueryCollection q, string key, decimal bound, out decimal? result)
    {
        result = null;
        if (!q.ContainsKey(key)) return true;
        if (!decimal.TryParse(q[key], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value) || value < -bound || value > bound) return false;
        result = value;
        return true;
    }
    private static string Kind(VenueType kind) => kind == VenueType.Cafe ? "cafe" : "restaurant";
    private static IResult Bad() => Problem(400, "invalid_request", "Check request parameters.");
    private static IResult Missing() => Problem(404, "not_found", "Resource not found.");
    private static IResult Problem(int status, string code, string title) => Results.Problem(statusCode: status,
        type: "about:blank", title: title, extensions: new Dictionary<string, object?> { ["code"] = code });
    private sealed record ListDto<T>(T[] Items);
    private sealed record CityDto(Guid Id, string Name, string TimeZone);
    private sealed record OfferDto(Guid BranchId, string BranchName, string Address, string VenueType,
        decimal Latitude, decimal Longitude, Guid OfferId, int DiscountBasisPoints, double? DistanceKilometers);
    private sealed record BranchDto(Guid Id, Guid CityId, string Name, string Address, string VenueType,
        decimal Latitude, decimal Longitude);
    private sealed record MenuDto(Guid ItemId, Guid VariantId, string Name, string Size, string Ingredients,
        long PriceRial, int PreparationMinutes, bool InStock);
    private sealed record SlotDto(DateTimeOffset StartsUtc, int Tables, long MinimumRial);
    private sealed record AvailabilityDto(DateOnly LocalDate, string TimeZone, SlotDto[] Slots);
    private sealed record BranchRatingDto(Guid BranchId, int Count, decimal? Average);
    private sealed record MapDto(string Provider, string RouteMode, string Routing, string StreetDataUrl, string AttributionUrl);
}