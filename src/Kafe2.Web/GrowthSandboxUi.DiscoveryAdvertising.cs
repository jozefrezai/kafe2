using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record DiscoveryAdvertisingFeed(IReadOnlyList<Guid> Search,IReadOnlyList<Guid> Map);

    internal static async Task<DiscoveryAdvertisingFeed> DiscoveryAdvertising(KafeDbContext core,Guid city,Guid[] publicResults,CancellationToken ct)
    {
        if(city==Guid.Empty||publicResults.Length==0)return new([],[]);
        try
        {
            await using var db=Open(core);
            if(!await db.FeatureActivations.AsNoTracking().AnyAsync(x=>x.Feature==GrowthFeature.Advertising&&x.Enabled,ct))
                return new([],[]);
            var now=TimeProvider.System.GetUtcNow();
            var active=await (from a in db.Set<AdvertisingFlight>().AsNoTracking()
                join t in db.Set<AdvertisingTariff>().AsNoTracking() on a.TariffId equals t.Id
                join p in db.Set<AdvertisingPlacement>().AsNoTracking() on t.PlacementId equals p.Id
                where publicResults.Contains(a.BranchId)&&p.CityId==city&&p.Enabled&&(p.Code=="search"||p.Code=="map")&&
                    a.Enabled&&a.StartsUtc<=now&&a.EndsUtc>now&&a.SpentRial<a.BudgetRial&&a.BudgetRial-a.SpentRial>=t.UnitPriceRial&&
                    t.EffectiveFromUtc<=now&&(t.EffectiveUntilUtc==null||t.EffectiveUntilUtc>now)
                select new {a.BranchId,p.Code}).Distinct().ToListAsync(ct);
            return new(publicResults.Where(id=>active.Any(x=>x.BranchId==id&&x.Code=="search")).Distinct().Take(3).ToArray(),
                publicResults.Where(id=>active.Any(x=>x.BranchId==id&&x.Code=="map")).Distinct().ToArray());
        }
        catch(SqlException) when(!ct.IsCancellationRequested)
        {
            // An unupgraded preview or failed advertisement lookup must not remove organic results.
            return new([],[]);
        }
    }
}
