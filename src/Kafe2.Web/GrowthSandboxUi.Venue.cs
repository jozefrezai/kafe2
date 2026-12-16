using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal static async Task<IResult> Venue(KafeDbContext core, Guid branchId, CancellationToken ct)
    {
        if (branchId == Guid.Empty) return Results.NotFound();
        var publicBranch = await new PublicBranchReader(core).FindAsync(branchId, ct);
        if (publicBranch is null) return Results.NotFound();
        await using var db = Open(core);
        var status = await Flags(db, ct);
        var profileEnabled = status.GetValueOrDefault(GrowthFeature.DynamicProfiles);
        var servicesEnabled = status.GetValueOrDefault(GrowthFeature.OptionalServices);
        var zoneId = await core.Cities.AsNoTracking().Where(c=>c.Id==publicBranch.CityId).Select(c=>c.TimeZoneId).SingleAsync(ct);
        var clock = SandboxElapsedClock.Instance;
        var now = clock.GetUtcNow();
        var local = TimeZoneInfo.ConvertTime(now,TimeZoneInfo.FindSystemTimeZoneById(zoneId));
        var day = DateOnly.FromDateTime(local.DateTime);
        var time = TimeOnly.FromDateTime(local.DateTime);
        var weekly=await core.Set<OperatingHours>().AsNoTracking().Where(x=>x.BranchId==branchId)
            .OrderBy(x=>x.Weekday).ThenBy(x=>x.OpensAt)
            .Select(x=>new{x.Weekday,x.OpensAt,x.ClosesAt}).Take(57).ToListAsync(ct);
        var until=now.AddDays(30);
        var closureRows=await core.Set<BranchClosure>().AsNoTracking()
            .Where(x=>x.BranchId==branchId&&x.SeatResourceId==null&&x.EndsUtc>now&&x.StartsUtc<until)
            .OrderBy(x=>x.StartsUtc).ThenBy(x=>x.EndsUtc)
            .Select(x=>new{x.StartsUtc,x.EndsUtc}).Take(61).ToListAsync(ct);
        var closedNow=closureRows.Any(x=>x.StartsUtc<=now&&now<x.EndsUtc);
        var saysOpen=weekly.Any(h=>h.Weekday==local.DayOfWeek&&h.OpensAt<=time&&(h.ClosesAt<=h.OpensAt||time<h.ClosesAt)||
            h.Weekday==local.AddDays(-1).DayOfWeek&&h.ClosesAt<=h.OpensAt&&time<h.ClosesAt);
        var calendar=new { status=closedNow?"ClosedByException":weekly.Count==0||weekly.Count>56?"Unknown":saysOpen?"OpenBySchedule":"ClosedBySchedule",
            localDate=day,weekly=weekly.Take(56),closures=closureRows.Take(60),truncated=weekly.Count>56||closureRows.Count>60 };
        var profile = profileEnabled ? await db.Set<BranchGeoProfile>().AsNoTracking()
            .Where(x=>x.BranchId==branchId&&x.CityId==publicBranch.CityId)
            .Select(x=>new {x.ProfileSlug,x.PublicDescription}).SingleOrDefaultAsync(ct) : null;
        var media = profileEnabled ? await new GrowthVenueDiscoveryReader(db).MediaAsync(branchId,ct) : [];
        var imageIds=profileEnabled?await db.Set<BranchMediaAsset>().AsNoTracking()
            .Where(x=>x.BranchId==branchId&&x.Review==VenueMediaReview.Approved&&x.StorageKey.StartsWith(PreviewImagePrefix))
            .Select(x=>x.Id).Take(20).ToListAsync(ct):[];
        var videoIds=profileEnabled?await db.Set<BranchMediaAsset>().AsNoTracking()
            .Where(x=>x.BranchId==branchId&&x.Review==VenueMediaReview.Approved&&x.Kind==VenueMediaKind.Video&&
                x.DurationSeconds==2&&x.StorageKey.StartsWith(PreviewVideoPrefix))
            .OrderBy(x=>x.Position).ThenBy(x=>x.Id).Select(x=>x.Id).Take(20).ToListAsync(ct):[];
        var offers = await core.Set<BranchOffer>().AsNoTracking().Where(o=>o.BranchId==branchId&&o.StoppedUtc==null&&
            o.OwnerApproval==ReviewState.Accepted&&o.ManagerApproval==ReviewState.Accepted&&
            (o.LastLocalDate>day||o.LastLocalDate==day&&o.EndsAtLocal>time))
            .OrderBy(o=>o.FirstLocalDate).ThenBy(o=>o.StartsAtLocal).Take(20)
            .Select(o=>new {o.Id,o.FirstLocalDate,o.LastLocalDate,o.StartsAtLocal,o.EndsAtLocal,o.DiscountBasisPoints,
                active=!closedNow&&o.FirstLocalDate<=day&&o.LastLocalDate>=day&&o.StartsAtLocal<=time&&o.EndsAtLocal>time}).ToListAsync(ct);
        var services = servicesEnabled ? await (from s in db.Set<OptionalVenueService>().AsNoTracking()
            join t in db.Set<OptionalServiceTerms>().AsNoTracking() on s.Id equals t.ServiceId
            where s.BranchId==branchId&&s.Enabled&&t.EffectiveFromUtc<=now&&(t.EffectiveUntilUtc==null||t.EffectiveUntilUtc>now)
            orderby s.Name,t.Revision descending
            select new {s.Id,s.Name,t.PriceRial,t.MinimumLeadMinutes,selected=false}).Take(20).ToListAsync(ct) : null;
        var stars=await new CustomerEngagementWriter(core,clock).PublicStarsAsync(branchId,ct);
        var facilities=profileEnabled ? await (from link in db.Set<BranchFacility>().AsNoTracking()
            join item in db.Set<VenueFacility>().AsNoTracking() on link.FacilityId equals item.Id
            where link.BranchId==branchId&&item.Enabled orderby item.Name
            select new {item.Name,link.PublicDetails}).Take(24).ToListAsync(ct) : null;
        var help=await new GrowthPublishedContentReader(db).HelpAsync(publicBranch.CityId,ct);
        var seo=await new GrowthPublicPromotionReader(db,clock).FindSeoAsync(publicBranch.CityId,"growth-preview",ct);
        var raw=await db.Set<GrowthContentRevision>().AsNoTracking().Where(x=>x.CityId==publicBranch.CityId&&x.Published&&!x.IsTheme&&
            (x.ContentKey=="banner-growth-preview"||x.ContentKey=="article-growth-preview"))
            .OrderBy(x=>x.ContentKey).Select(x=>new {x.ContentKey,x.PayloadJson}).Take(4).ToListAsync(ct);
        var stories=new List<object>();
        foreach(var record in raw){
            try{
                using var parsed=System.Text.Json.JsonDocument.Parse(record.PayloadJson);
                var root=parsed.RootElement;
                string? Extract(string name,int cap)=>root.TryGetProperty(name,out var x)&&x.ValueKind==System.Text.Json.JsonValueKind.String&&
                    x.GetString() is { } value&&value.Length<=cap&&!value.Contains('<')&&!value.Contains('>')?value:null;
                if(Extract("title",130) is { } title)stories.Add(new {kind=record.ContentKey.StartsWith("banner-")?"banner":"article",
                    title,body=Extract("body",4000)??Extract("description",400)});
            }catch(System.Text.Json.JsonException){/* invalid content is never rendered */}
        }
        // Advertisement timing is the same real clock as the owner's plan; offer/booking calendar stays simulated.
        var adsNow=TimeProvider.System.GetUtcNow();
        var sponsored=status.GetValueOrDefault(GrowthFeature.Advertising)&&await (from a in db.Set<AdvertisingFlight>().AsNoTracking()
            join tariff in db.Set<AdvertisingTariff>().AsNoTracking() on a.TariffId equals tariff.Id
            join placement in db.Set<AdvertisingPlacement>().AsNoTracking() on tariff.PlacementId equals placement.Id
            where a.BranchId==branchId&&a.Enabled&&a.StartsUtc<=adsNow&&a.EndsUtc>adsNow&&a.SpentRial<a.BudgetRial&&
                placement.CityId==publicBranch.CityId&&placement.Enabled&&placement.Code!="search"&&placement.Code!="map"&&
                a.BudgetRial-a.SpentRial>=tariff.UnitPriceRial&&tariff.EffectiveFromUtc<=adsNow&&
                (tariff.EffectiveUntilUtc==null||tariff.EffectiveUntilUtc>adsNow)
            select a.Id).AnyAsync(ct);
        return Results.Ok(new { preview=true, sponsored, canHoldCoupon=SponsoredFixtureEnabled, branch=publicBranch, timezone=zoneId, profile, media, imageIds, videoIds, offers, services,stars,
            facilities,stories,help,seo,calendar,presentation=await VenuePresentation(db,publicBranch.CityId,ct), requiresExplicitConsent=true });
    }
}

