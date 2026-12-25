using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum OfferSort { Discount = 1, Distance, Name }
public sealed record OfferSearch(Guid CityId, string? Query, OfferSort Sort, decimal? NearLatitude, decimal? NearLongitude,
    VenueType? VenueType = null, int MinDiscountBasisPoints = 1, int Take = 30)
{
    // Only the normal public catalog opts into searching the already-public address.
    public bool IncludePublicAddress { get; init; }
}
public sealed record PublicOffer(Guid BranchId, string BranchName, string Address, VenueType VenueType,
    decimal Latitude, decimal Longitude, Guid OfferId, int DiscountBasisPoints, double? DistanceKilometers);

public sealed class PublicOfferSearch(KafeDbContext db, TimeProvider clock)
{
    public async Task<IReadOnlyList<PublicOffer>> BrowseAsync(OfferSearch search, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (search.CityId == Guid.Empty || !Enum.IsDefined(search.Sort) || search.Take is < 1 or > 100 ||
            search.MinDiscountBasisPoints is < 1 or > 10_000 || search.Query?.Length > 120 ||
            search.NearLatitude.HasValue != search.NearLongitude.HasValue ||
            search.NearLatitude is < -90 or > 90 || search.NearLongitude is < -180 or > 180 ||
            (search.Sort == OfferSort.Distance && search.NearLatitude is null))
            throw new ArgumentException("Invalid public offer search.", nameof(search));

        var timeZone = await db.Cities.AsNoTracking().Where(c => c.Id == search.CityId)
            .Select(c => c.TimeZoneId).SingleOrDefaultAsync(ct);
        if (timeZone is null) return [];
        var nowLocal = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(timeZone));
        var query = search.Query?.Trim();
        var today = DateOnly.FromDateTime(nowLocal.DateTime);
        var yesterday = today.AddDays(-1);
        var localTime = TimeOnly.FromDateTime(nowLocal.DateTime);

        var minimum = Math.Max(search.MinDiscountBasisPoints, (await new GlobalOfferFloorStore(db, clock).ReadAsync(ct)).MinimumBasisPoints);
        var candidates = await Candidates(db,search,query,today,yesterday,localTime,minimum).ToListAsync(ct);
        if (candidates.Count > 5000)
            throw new InvalidOperationException("Search candidate limit exceeded. Narrow the filter before ranking.");

        var nearestTo = search.NearLatitude is { } lat && search.NearLongitude is { } lon ? (lat, lon) : ((decimal, decimal)?)null;
        var branches = candidates.GroupBy(x => x.BranchId).Select(g => g.First()).Select(x => nearestTo is { } origin
            ? x with { DistanceKilometers = Distance(origin.Item1, origin.Item2, x.Latitude, x.Longitude) }
            : x);
        var sorted = search.Sort switch
        {
            OfferSort.Distance => branches.OrderBy(x => x.DistanceKilometers).ThenByDescending(x => x.DiscountBasisPoints),
            OfferSort.Name => branches.OrderBy(x => x.BranchName, StringComparer.Ordinal),
            _ => branches.OrderByDescending(x => x.DiscountBasisPoints).ThenBy(x => x.DistanceKilometers)
        };
        return sorted.ThenBy(x => x.BranchId).Take(search.Take).ToArray();
    }

    // The same server publication interlock is evaluated into a query parameter,
    // not translated as a method inside SQL. Keep the candidate bound before ranking.
    internal static IQueryable<PublicOffer> Candidates(KafeDbContext db,OfferSearch search,string? query,
        DateOnly today,DateOnly yesterday,TimeOnly localTime,int minimum)
    {
        var maximum=PublicOfferPublicationPolicy.HighestPubliclyEligibleBasisPoints;
        // Only the ordinary public catalog opts in. Normalize the same Arabic/Persian
        // letter variants on both sides of the search, never on stored/displayed values.
        if (search.IncludePublicAddress)
            query = query?.Replace("ي", "ی").Replace("ى", "ی").Replace("ك", "ک");
        return (from branch in db.Branches.AsNoTracking()
            join business in db.Businesses.AsNoTracking() on branch.BusinessId equals business.Id
            join offer in db.Set<BranchOffer>().AsNoTracking() on branch.Id equals offer.BranchId
            where branch.CityId == search.CityId && !branch.IsSuspended && branch.BusinessReview == ReviewState.Accepted &&
                branch.OwnerAcceptance == ReviewState.Accepted && branch.MapReview == ReviewState.Accepted &&
                branch.Latitude != null && branch.Longitude != null &&
                (search.VenueType == null || business.Type == search.VenueType) &&
                (query == null || query == "" || (search.IncludePublicAddress
                    ? branch.Name.Replace("ي", "ی").Replace("ى", "ی").Replace("ك", "ک").Contains(query) ||
                      business.PublicName.Replace("ي", "ی").Replace("ى", "ی").Replace("ك", "ک").Contains(query) ||
                      branch.Address.Replace("ي", "ی").Replace("ى", "ی").Replace("ك", "ک").Contains(query)
                    : branch.Name.Contains(query) || business.PublicName.Contains(query))) &&
                offer.OwnerApproval == ReviewState.Accepted && offer.ManagerApproval == ReviewState.Accepted &&
                offer.StoppedUtc == null && offer.DiscountBasisPoints >= minimum && offer.DiscountBasisPoints <= maximum &&
                (
                    (offer.FirstLocalDate <= today && offer.LastLocalDate >= today &&
                        ((offer.StartsAtLocal < offer.EndsAtLocal && offer.StartsAtLocal <= localTime && localTime < offer.EndsAtLocal) ||
                         (offer.StartsAtLocal > offer.EndsAtLocal && offer.StartsAtLocal <= localTime))) ||
                    (offer.FirstLocalDate <= yesterday && offer.LastLocalDate >= yesterday &&
                        offer.StartsAtLocal > offer.EndsAtLocal && localTime < offer.EndsAtLocal)
                )
            orderby branch.Id, offer.DiscountBasisPoints descending, offer.Id
            select new PublicOffer(branch.Id, branch.Name, branch.Address, business.Type, branch.Latitude!.Value,
                branch.Longitude!.Value, offer.Id, offer.DiscountBasisPoints, null)).Take(5001);
    }

    private static double Distance(decimal fromLat, decimal fromLon, decimal toLat, decimal toLon)
    {
        const double rad = Math.PI / 180d;
        var lat1 = (double)fromLat * rad;
        var lat2 = (double)toLat * rad;
        var dlon = (double)(toLon - fromLon) * rad;
        var u = Math.Pow(Math.Sin((lat2 - lat1) / 2), 2) + Math.Cos(lat1) * Math.Cos(lat2) * Math.Pow(Math.Sin(dlon / 2), 2);
        return 6371.0088d * 2 * Math.Asin(Math.Sqrt(Math.Clamp(u, 0d, 1d)));
    }
}
