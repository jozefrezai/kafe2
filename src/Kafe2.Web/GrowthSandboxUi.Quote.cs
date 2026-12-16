using System.Text.RegularExpressions;
using Kafe2.Application.Finance;
using Kafe2.Application.Growth;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record QuoteInput(Guid BranchId,Guid VariantId,int Quantity,Guid? OfferId,Guid? ServiceId,
        bool ServiceConsent,string? Coupon);
    internal sealed record PreviewQuote(bool Preview,bool Reserved,string Menu,int Quantity,long MenuBefore,long MenuAfter,int Rate,
        string? ServiceTitle,long ServiceAfter,long CouponDiscount,long Total,int? ServiceRevision=null,long? ServiceUnitRial=null);
    internal static async Task<IResult> Quote(KafeDbContext core,Guid customer,QuoteInput input,CancellationToken ct)
    {
        if(input.BranchId==Guid.Empty||input.VariantId==Guid.Empty||input.Quantity is <1 or >12||input.OfferId==Guid.Empty||
            input.ServiceId==Guid.Empty||input.ServiceId.HasValue&&!input.ServiceConsent||input.Coupon?.Length>32)return Results.BadRequest();
        var branch=await new PublicBranchReader(core).FindAsync(input.BranchId,ct);
        if(branch is null)return Results.NotFound();
        var clock=SandboxElapsedClock.Instance;
        var now=clock.GetUtcNow();
        var visible=await new VersionedMenuPrices(core,clock).PublicMenuAsync(branch.Id,ct);
        var item=visible.SingleOrDefault(x=>x.VariantId==input.VariantId&&x.InStock);
        if(item is null)return Results.NotFound();
        var rate=0;
        if(input.OfferId is { } offer)
        {
            var zoneId=await core.Cities.AsNoTracking().Where(c=>c.Id==branch.CityId).Select(c=>c.TimeZoneId).SingleAsync(ct);
            var local=TimeZoneInfo.ConvertTime(now,TimeZoneInfo.FindSystemTimeZoneById(zoneId));
            var day=DateOnly.FromDateTime(local.DateTime);var time=TimeOnly.FromDateTime(local.DateTime);
            var discount=await core.Set<BranchOffer>().AsNoTracking()
                .Where(o=>o.Id==offer&&o.BranchId==branch.Id&&o.OwnerApproval==ReviewState.Accepted&&o.ManagerApproval==ReviewState.Accepted&&
                      o.StoppedUtc==null&&o.FirstLocalDate<=day&&o.LastLocalDate>=day&&o.StartsAtLocal<=time&&o.EndsAtLocal>time)
                .Select(o=>(int?)o.DiscountBasisPoints).SingleOrDefaultAsync(ct);
            if(discount is null)return Results.Conflict();
            rate=discount.Value;
        }
        await using var db=Open(core);
        var flags=await Flags(db,ct);
        long serviceNominal=0;string? serviceTitle=null;int? serviceRevision=null;
        if(input.ServiceId is { } id)
        {
            if(!flags.GetValueOrDefault(GrowthFeature.OptionalServices))return Results.Conflict();
            var terms=await (from s in db.Set<OptionalVenueService>().AsNoTracking()
                join t in db.Set<OptionalServiceTerms>().AsNoTracking() on s.Id equals t.ServiceId
                where s.Id==id&&s.BranchId==branch.Id&&s.Enabled&&t.EffectiveFromUtc<=now&&(t.EffectiveUntilUtc==null||t.EffectiveUntilUtc>now)
                select new {s.Name,t.PriceRial,t.Revision}).Take(2).ToListAsync(ct);
            if(terms.Count!=1)return Results.NotFound();
            serviceTitle=terms[0].Name;serviceNominal=terms[0].PriceRial;serviceRevision=terms[0].Revision;
        }
        long menuBefore,menuAfter,serviceAfter,grossBeforeCoupons;
        try{
            menuBefore=checked(item.PriceRial*input.Quantity);
            menuAfter=PriceAndRefundPolicy.ApplyDiscount(menuBefore,rate);
            serviceAfter=PriceAndRefundPolicy.ApplyDiscount(serviceNominal,rate);
            grossBeforeCoupons=checked(menuAfter+serviceAfter);
        }catch(OverflowException){return Results.BadRequest();}
        long couponDiscount=0;
        var code=input.Coupon?.Trim().ToUpperInvariant();
        if(!string.IsNullOrEmpty(code))
        {
            if(!Regex.IsMatch(code,@"\A[A-Z0-9][A-Z0-9-]{2,31}\z",RegexOptions.CultureInvariant))
                return Results.BadRequest(new {reason="InvalidCode"});
            if(!flags.GetValueOrDefault(GrowthFeature.Coupons))return Results.Conflict(new {reason="Disabled"});
            var candidates=await db.Set<CouponCampaign>().AsNoTracking().Where(x=>x.Code==code&&x.CityId==branch.CityId&&
                (x.BranchId==null||x.BranchId==branch.Id)).Take(2).ToListAsync(ct);
            if(candidates.Count!=1)return Results.BadRequest(new {reason="InvalidCode"});
            var c=candidates[0];
            var used=await db.Set<CouponReservation>().AsNoTracking().CountAsync(x=>x.CouponId==c.Id&&x.CustomerId==customer&&
                x.State!=CouponReservationState.Released,ct);
            var earlier=c.FirstPurchaseOnly && await core.Database.SqlQuery<int>($"""
                SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.Purchases p JOIN dbo.LedgerDocuments d ON d.PurchaseId=p.Id
                    WHERE p.PayerId={customer} AND d.EventKey LIKE 'invoice:close:%') THEN 1 ELSE 0 END AS [Value]
                """).SingleAsync(ct)!=0;
            var quote=GrowthPromotionPolicy.QuoteCoupon(new(c.Enabled,c.CityId,c.BranchId,c.StartsUtc,c.EndsUtc,c.Stackable,
                c.FirstPurchaseOnly,c.MinimumOrderRial,c.FixedDiscountRial,c.DiscountBasisPoints,c.PlatformFundingBasisPoints),
                new(branch.CityId,branch.Id,now,menuAfter,serviceAfter,input.ServiceConsent,false,!earlier,
                    c.TotalLimit-c.ReservedCount-c.UsedCount,c.PerCustomerLimit-used,c.BudgetRial-c.HeldBudgetRial-c.SpentRial));
            if(quote.Outcome!=CampaignOutcome.Accepted)
                return Results.Conflict(new {reason=quote.Outcome.ToString()});
            couponDiscount=quote.DiscountRial;
        }
        return Results.Ok(new PreviewQuote(true,false,item.Name,input.Quantity,menuBefore,menuAfter,rate,serviceTitle,
            serviceAfter,couponDiscount,grossBeforeCoupons-couponDiscount,serviceRevision,serviceRevision.HasValue?serviceNominal:null));
    }
}

