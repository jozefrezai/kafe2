using System.Text;
using System.Text.Json;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum ModelSuggestionStatus { Compared, NoVerifiedOffer, Handoff, Rejected }
public sealed record RestaurantModelCompareRequest(Guid CityId,DateOnly LocalDate,DateTimeOffset StartsUtc,int Guests,
    long NominalCreditRial,long CustomerBudgetRial);
public sealed record ModelOfferFact(Guid BranchId,Guid OfferId,string BranchName,int DiscountBasisPoints,long IndicativeRial,
    DateTimeOffset StartsUtc);
public sealed record RestaurantModelSuggestion(ModelSuggestionStatus Status,IReadOnlyList<ModelOfferFact> Offers);

/// <summary>Consumes suggestions from a synthetic model only as a constrained choice of public offer IDs, never a command or quote.</summary>
public sealed class RestaurantModelSuggestionGuard(KafeDbContext db, TimeProvider time)
{
    public async Task<RestaurantModelSuggestion> ResolveAsync(RestaurantModelCompareRequest request,string? untrustedModelReply,
        CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(request);
        static RestaurantModelSuggestion Result(ModelSuggestionStatus status)=>new(status,[]);
        if(request.CityId==Guid.Empty || request.Guests is <1 or >100 || request.NominalCreditRial is <=0 or >1_000_000_000 ||
            request.CustomerBudgetRial is <=0 or >1_000_000_000 || request.StartsUtc.Offset!=TimeSpan.Zero ||
            request.StartsUtc<=time.GetUtcNow() || request.StartsUtc>time.GetUtcNow().AddDays(90) ||
            string.IsNullOrWhiteSpace(untrustedModelReply) || Encoding.UTF8.GetByteCount(untrustedModelReply)>2048)
            return Result(ModelSuggestionStatus.Rejected);
        var ids=new HashSet<Guid>();
        try
        {
            using var json=JsonDocument.Parse(untrustedModelReply,new JsonDocumentOptions{MaxDepth=4});
            var root=json.RootElement;
            if(root.ValueKind!=JsonValueKind.Object) return Result(ModelSuggestionStatus.Rejected);
            var props=root.EnumerateObject().ToArray();
            if(props.Select(x=>x.Name).Distinct(StringComparer.Ordinal).Count()!=props.Length ||
                !root.TryGetProperty("action",out var action) || action.ValueKind!=JsonValueKind.String)
                return Result(ModelSuggestionStatus.Rejected);
            if(action.GetString()=="handoff" && props.Length==1) return Result(ModelSuggestionStatus.Handoff);
            if(action.GetString()!="compare" || props.Length!=2 || !root.TryGetProperty("offerIds",out var offers) ||
                offers.ValueKind!=JsonValueKind.Array || offers.GetArrayLength() is <1 or >6)
                return Result(ModelSuggestionStatus.Rejected);
            foreach(var value in offers.EnumerateArray())
                if(value.ValueKind!=JsonValueKind.String || !value.TryGetGuid(out var key) || key==Guid.Empty || !ids.Add(key))
                    return Result(ModelSuggestionStatus.Rejected);
        }
        catch(JsonException){return Result(ModelSuggestionStatus.Rejected);}

        var zoneId=await db.Cities.AsNoTracking().Where(c=>c.Id==request.CityId).Select(c=>c.TimeZoneId).SingleOrDefaultAsync(ct);
        if(zoneId is null || DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(request.StartsUtc,
            TimeZoneInfo.FindSystemTimeZoneById(zoneId)).DateTime)!=request.LocalDate)
            return Result(ModelSuggestionStatus.NoVerifiedOffer);
        var minimum = (await new GlobalOfferFloorStore(db, time).ReadAsync(ct)).MinimumBasisPoints;
        var candidates=await (from o in db.Set<BranchOffer>().AsNoTracking()
            join b in db.Branches.AsNoTracking() on o.BranchId equals b.Id
            where ids.Contains(o.Id) && b.CityId==request.CityId && !b.IsSuspended && b.BusinessReview==ReviewState.Accepted &&
              b.OwnerAcceptance==ReviewState.Accepted && b.MapReview==ReviewState.Accepted && b.Latitude!=null && b.Longitude!=null &&
              o.OwnerApproval==ReviewState.Accepted && o.ManagerApproval==ReviewState.Accepted && o.StoppedUtc==null &&
              o.DiscountBasisPoints>=minimum && o.DiscountBasisPoints<10000
            select new { b.Id,b.Name,OfferId=o.Id,o.DiscountBasisPoints }).ToListAsync(ct);
        var facts=new List<ModelOfferFact>();
        var grid=new AvailabilityGridReader(db,time);
        foreach(var c in candidates)
        {
            var estimate=PriceAndRefundPolicy.ApplyDiscount(request.NominalCreditRial,c.DiscountBasisPoints);
            if(estimate<=0 || estimate>request.CustomerBudgetRial) continue;
            var available=await grid.ReadAsync(c.Id,c.OfferId,request.LocalDate,request.Guests,ct);
            if(available is null || !available.Slots.Any(s=>s.StartsUtc==request.StartsUtc &&
                s.Tables.Any(t=>t.MinimumRial<=request.NominalCreditRial))) continue;
            facts.Add(new(c.Id,c.OfferId,c.Name,c.DiscountBasisPoints,estimate,request.StartsUtc));
        }
        return facts.Count==0 ? Result(ModelSuggestionStatus.NoVerifiedOffer)
            : new(ModelSuggestionStatus.Compared,facts.OrderBy(x=>x.IndicativeRial).ThenBy(x=>x.OfferId).ToArray());
    }
}

