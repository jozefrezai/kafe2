using System.Data;
using System.Numerics;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record AdInput(string Action,Guid BranchId,Guid? Tariff,Guid? Flight,DateTimeOffset? From,
        DateTimeOffset? Until,long BudgetRial,int Units,bool Confirmed,bool? Enable);
    internal static async Task<IResult> Ads(KafeDbContext core,Guid user,string role,AdInput input,CancellationToken ct)
    {
        if(role!="Owner")return Results.StatusCode(403);
        if(input.BranchId==Guid.Empty||input.Action is not ("list" or "preview" or "draft" or "toggle"))return Results.BadRequest();
        if(!await new BranchAccessReader(core).CanOwnerReadAsync(user,input.BranchId,ct))return Results.NotFound();
        var city=await core.Branches.AsNoTracking().Where(b=>b.Id==input.BranchId).Select(x=>x.CityId).SingleAsync(ct);
        await using var db=Open(core);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(x=>x.Feature==GrowthFeature.Advertising&&x.Enabled,ct))
            return Results.Conflict();
        var now=TimeProvider.System.GetUtcNow();
        var offers=from t in db.Set<AdvertisingTariff>().AsNoTracking()
            join p in db.Set<AdvertisingPlacement>().AsNoTracking() on t.PlacementId equals p.Id
            where p.CityId==city&&p.Enabled&&t.EffectiveFromUtc<=now&&(t.EffectiveUntilUtc==null||t.EffectiveUntilUtc>now)
            select new {t.Id,p.Code,t.Billing,t.UnitPriceRial,t.EffectiveUntilUtc};
        var flights=db.Set<AdvertisingFlight>();
        if(input.Action=="list")
        {
            var available=await offers.OrderBy(x=>x.Code).ThenBy(x=>x.Billing).Take(50).ToListAsync(ct);
            var own=await (from x in flights.AsNoTracking()
                join t in db.Set<AdvertisingTariff>().AsNoTracking() on x.TariffId equals t.Id
                where x.BranchId==input.BranchId
                orderby x.StartsUtc descending,x.Id
                select new {x.Id,x.StartsUtc,x.EndsUtc,x.BudgetRial,x.SpentRial,x.Enabled,sponsored=true,t.Billing,
                valid=db.Set<AdvertisingEvent>().Count(e=>e.FlightId==x.Id&&e.Validation==AdvertisingValidation.Valid),
                invalid=db.Set<AdvertisingEvent>().Count(e=>e.FlightId==x.Id&&e.Validation==AdvertisingValidation.Invalid),
                pending=db.Set<AdvertisingEvent>().Count(e=>e.FlightId==x.Id&&e.Validation==AdvertisingValidation.Pending),
                impressions=t.Billing==AdvertisingBilling.ImpressionsPerThousand?(int?)db.Set<AdvertisingEvent>().Count(e=>
                    e.FlightId==x.Id&&e.Validation==AdvertisingValidation.Valid&&e.PurchaseId==null&&
                    e.ValidationReason=="internal-validation-accepted"):null,
                clicks=(t.Billing==AdvertisingBilling.Click||t.Billing==AdvertisingBilling.Purchase)?(int?)db.Set<AdvertisingEvent>().Count(e=>
                    e.FlightId==x.Id&&e.Validation==AdvertisingValidation.Valid&&e.PurchaseId==null&&
                    (t.Billing==AdvertisingBilling.Click&&e.ValidationReason=="internal-validation-accepted"||
                     t.Billing==AdvertisingBilling.Purchase&&e.ValidationReason=="verified-attribution-click")):null,
                purchases=t.Billing==AdvertisingBilling.Purchase?(int?)db.Set<AdvertisingEvent>().Where(e=>e.FlightId==x.Id&&
                    e.Validation==AdvertisingValidation.Valid&&e.PurchaseId!=null&&e.ValidationReason=="verified-attribution-purchase")
                    .Select(e=>e.PurchaseId).Distinct().Count():null})
                .Take(35).ToListAsync(ct);
            return Results.Ok(new {preview=true,sponsored=true,available,own});
        }
        if(input.Action=="toggle")
        {
            if(input.Flight is not {} id||id==Guid.Empty||input.Enable is null||input.Enable.Value&&!input.Confirmed)return Results.BadRequest();
            await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
            var lockId=await db.Database.SqlQuery<Guid>($"""
              SELECT Id AS [Value] FROM v2.AdvertisingFlights WITH(UPDLOCK,HOLDLOCK) WHERE Id={id} AND BranchId={input.BranchId}
              """).SingleOrDefaultAsync(ct);
            if(lockId!=id)return Results.NotFound();
            var active=await flights.SingleAsync(x=>x.Id==id,ct);
            if(input.Enable.Value&&(active.EndsUtc<=now||active.SpentRial>=active.BudgetRial||
                !await offers.AnyAsync(o=>o.Id==active.TariffId&&(o.EffectiveUntilUtc==null||o.EffectiveUntilUtc>=active.EndsUtc),ct)))return Results.Conflict();
            active.Enabled=input.Enable.Value;await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            return Results.Ok(new {preview=true,sponsored=true,enabled=active.Enabled,spentRial=active.SpentRial});
        }
        if(input.Tariff is not {} tariff||tariff==Guid.Empty||input.From is not {} start||input.Until is not {} end||
            start<now||end<=start||end-start>TimeSpan.FromDays(90)||input.Units is <1 or >10000||
            input.BudgetRial is <1 or >100_000_000_000L)return Results.BadRequest();
        var offer=await offers.Where(x=>x.Id==tariff&&(x.EffectiveUntilUtc==null||x.EffectiveUntilUtc>=end)).SingleOrDefaultAsync(ct);
        if(offer is null)return Results.NotFound();
        var units=offer.Billing==AdvertisingBilling.ImpressionsPerThousand?input.Units/1000:input.Units;
        var estimated=(BigInteger)units*offer.UnitPriceRial;
        if(estimated>input.BudgetRial)return Results.Conflict(new {reason="Budget"});
        if(input.Action=="preview")
            return Results.Ok(new {preview=true,sponsored=true,unit=offer.UnitPriceRial,offer.Billing,budget=input.BudgetRial,estimated=(long)estimated,charged=0});
        if(!input.Confirmed)return Results.BadRequest();
        var draft=new AdvertisingFlight {Id=Guid.NewGuid(),BranchId=input.BranchId,TariffId=tariff,
            StartsUtc=start.ToUniversalTime(),EndsUtc=end.ToUniversalTime(),BudgetRial=input.BudgetRial,Enabled=false};
        flights.Add(draft);await db.SaveChangesAsync(ct);
        return Results.Ok(new {preview=true,id=draft.Id,sponsored=true,enabled=false,charged=0});
    }
}

