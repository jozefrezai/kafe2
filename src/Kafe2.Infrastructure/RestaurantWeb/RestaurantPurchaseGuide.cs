using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum PurchaseGuidanceState { Options, NothingVerified, Clarify }
public sealed record PurchaseGuidance(PurchaseGuidanceState State,string NextStep,IReadOnlyList<ModelOfferFact> Offers)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public int? VerifiedPartySize { get; init; }
}

/// <summary>Local, read-only Persian purchase guidance.</summary>
public sealed class RestaurantPurchaseGuide(KafeDbContext core,TimeProvider clock)
{
    private const string Guests=@"(?<guests>[0-9]{1,3}|یک|دو|سه|چهار|پنج|شش|هفت|هشت|نه|ده)";
    private const string Budget=@"(?<amount>[0-9]{1,9}|[0-9]{1,3}(?:٬[0-9]{3}){1,2}|[0-9]{1,3}(?:,[0-9]{3}){1,2}|[0-9]{1,3}[٫.][0-9]{1,3})(?: (?<scale>هزار|میلیون))? (?:تومان|تومن)";
    private const string Ending=@"(?: (?:چی پیشنهاد میدی|چی پیشنهاد میدهید|چه گزینهای هست))?[؟?]?\z";
    private const RegexOptions Options=RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex[] Intents =
    [
        new(@"\A(?:برای )?"+Guests+@" نفر (?:تا|با بودجه(?:ی)?|حداکثر) "+Budget+Ending,Options),
        new(@"\A(?:ما )?"+Guests+@" نفریم[,،]? (?:تا|با بودجه(?:ی)?|حداکثر) "+Budget+Ending,Options),
        new(@"\A(?:تا |سقف بودجه |بودجه(?:ی|م|مون)? )"+Budget+@" برای "+Guests+@" نفر"+Ending,Options)
    ];
    private static readonly Regex Spaces=new(@"[ \u00a0\u202f]+",Options);
    private static readonly Dictionary<string,int> GuestWords=new(StringComparer.Ordinal)
    {
        ["یک"]=1,["دو"]=2,["سه"]=3,["چهار"]=4,["پنج"]=5,
        ["شش"]=6,["هفت"]=7,["هشت"]=8,["نه"]=9,["ده"]=10
    };

    internal RestaurantModelCompareRequest? ParseIntent(string? text,Guid city,DateOnly localDate,DateTimeOffset selectedTime,long selectedCreditRial)
    {
        if(string.IsNullOrWhiteSpace(text) || text.Length>120 || city==Guid.Empty ||
           selectedTime.Offset!=TimeSpan.Zero || selectedTime<=clock.GetUtcNow() || selectedTime>clock.GetUtcNow().AddDays(90) ||
           selectedCreditRial is <=0 or >1_000_000_000) return null;
        if(text.Any(c=>char.IsControl(c) || (char.GetUnicodeCategory(c)==UnicodeCategory.Format && c!='\u200c')))
            return null;
        var normalized=Spaces.Replace(new string(text.Where(c=>c!='\u200c').Select(c=>c switch {
            >= '\u06f0' and <= '\u06f9'=>(char)('0'+c-'\u06f0'),
            >= '\u0660' and <= '\u0669'=>(char)('0'+c-'\u0660'),
            '\u064a'=>'\u06cc','\u0643'=>'\u06a9', _=>c
        }).ToArray())," ").Trim(' ');
        var intent=Intents.Select(pattern=>pattern.Match(normalized)).FirstOrDefault(m=>m.Success);
        if(intent is null) return null;
        var guests=intent.Groups["guests"].Value;
        if(!GuestWords.TryGetValue(guests,out var number) &&
           (!int.TryParse(guests,NumberStyles.None,CultureInfo.InvariantCulture,out number) || number is <1 or >100))
            return null;
        var raw=intent.Groups["amount"].Value;
        var scale=intent.Groups["scale"].Value switch {"هزار"=>1_000,"میلیون"=>1_000_000,_=>1};
        var isFraction=raw.Contains('.') || raw.Contains('٫');
        if((isFraction && scale==1) ||
           !decimal.TryParse(raw.Replace("٬","").Replace(",","").Replace('٫','.'),
               NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount))
            return null;
        var toman=amount*scale;
        if(toman is <=0 or >100_000_000 || toman!=decimal.Truncate(toman)) return null;

        return new(city,localDate,selectedTime,number,selectedCreditRial,(long)toman*10L);

    }

    public async Task<PurchaseGuidance> FindAsync(string? text, Guid city, DateOnly localDate,
        DateTimeOffset selectedTime, long selectedCreditRial, CancellationToken ct=default)
    {
        static PurchaseGuidance Clarify()=>new(PurchaseGuidanceState.Clarify,
            "تعداد نفر و سقف بودجه را مشخص کنید؛ مثلاً «برای دو نفر تا ۷۰۰ هزار تومان».",[]);
        static PurchaseGuidance NothingVerified()=>new(PurchaseGuidanceState.NothingVerified,
            "برای این زمان و بودجه گزینهٔ تأییدشده‌ای پیدا نشد. زمان یا بودجه را تغییر دهید.",[]);
        var request=ParseIntent(text,city,localDate,selectedTime,selectedCreditRial);
        if(request is null) return Clarify();

        // Narrow by the requested instant before ranking, so inactive inventory cannot fill the shortlist.
        var timeZoneId=await core.Cities.AsNoTracking().Where(c=>c.Id==city).Select(c=>c.TimeZoneId).SingleOrDefaultAsync(ct);
        if(timeZoneId is null) return NothingVerified();
        TimeZoneInfo zone;
        try {zone=TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);}
        catch(Exception ex) when(ex is TimeZoneNotFoundException or InvalidTimeZoneException) {return NothingVerified();}
        var local=TimeZoneInfo.ConvertTime(request.StartsUtc,zone).DateTime;
        if(DateOnly.FromDateTime(local)!=request.LocalDate || zone.IsAmbiguousTime(local)) return NothingVerified();
        var localTime=TimeOnly.FromDateTime(local);
        var previousDay=request.LocalDate.AddDays(-1);
        // Results are suggestions, not exhaustive or reserved. The guard checks real capacity and calculated price.

        var minimum = (await new GlobalOfferFloorStore(core, clock).ReadAsync(ct)).MinimumBasisPoints;
        var candidates=await (from o in core.Set<BranchOffer>().AsNoTracking()
            join b in core.Branches.AsNoTracking() on o.BranchId equals b.Id
            where b.CityId==city && !b.IsSuspended && b.BusinessReview==ReviewState.Accepted && b.OwnerAcceptance==ReviewState.Accepted &&
              b.MapReview==ReviewState.Accepted && b.Latitude!=null && b.Longitude!=null &&
              o.OwnerApproval==ReviewState.Accepted && o.ManagerApproval==ReviewState.Accepted && o.StoppedUtc==null &&
              o.DiscountBasisPoints>=minimum && o.DiscountBasisPoints<10000 &&
              (
                (o.FirstLocalDate<=request.LocalDate && o.LastLocalDate>=request.LocalDate && o.StartsAtLocal<=localTime &&
                  (o.StartsAtLocal>o.EndsAtLocal || localTime<o.EndsAtLocal)) ||
                (o.FirstLocalDate<=previousDay && o.LastLocalDate>=previousDay && o.StartsAtLocal>o.EndsAtLocal &&
                  localTime<o.EndsAtLocal)
              ) &&
              core.SeatResources.Any(s=>s.BranchId==b.Id && s.OnlineSeats>=request.Guests)

            orderby o.DiscountBasisPoints descending,o.Id
            select o.Id).Take(24).ToArrayAsync(ct);
        var guard=new RestaurantModelSuggestionGuard(core,clock);
        var verified=new List<ModelOfferFact>();
        foreach(var batch in candidates.Chunk(6))
        {
            var result=await guard.ResolveAsync(request,JsonSerializer.Serialize(new{action="compare",offerIds=batch}),ct);
            if(result.Status==ModelSuggestionStatus.Compared) verified.AddRange(result.Offers);
        }
        if(verified.Count==0)
            return NothingVerified();
        return new(PurchaseGuidanceState.Options,
            "پیشنهاد را باز کنید و قیمت و ظرفیت نهایی را قبل از پرداخت بررسی کنید. هنوز رزروی ثبت نشده است.",
            verified.OrderBy(x=>x.IndicativeRial).ThenBy(x=>x.OfferId).Take(6).ToArray())
            { VerifiedPartySize = request.Guests };
    }
}
