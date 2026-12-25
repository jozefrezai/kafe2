using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public readonly record struct CheckoutStockLine(Guid? VariantId,int Quantity,string? OptionsSnapshotJson);

/// <summary>One authoritative aggregation of direct menu items and frozen bundle
/// components, shared by paid confirmation and the isolated zero-due claim.</summary>
public static class CheckoutStockAllocation
{
    // Paid history may predate the StockParts field; newly quoted free preorders
    // must contain the complete field, even when the array is empty.
    public static bool TryCollect(IEnumerable<CheckoutStockLine> lines,bool requireStockParts,
        out IReadOnlyDictionary<Guid,long> quantities)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var needed=new Dictionary<Guid,long>();
        quantities=new Dictionary<Guid,long>();
        var seenLine=false;
        try{
            foreach(var line in lines){
                seenLine=true;
                if(line.VariantId is not Guid main||main==Guid.Empty||line.Quantity<=0||line.OptionsSnapshotJson is null)return false;
                needed[main]=checked(needed.GetValueOrDefault(main)+line.Quantity);
                using var options=JsonDocument.Parse(line.OptionsSnapshotJson);
                if(options.RootElement.ValueKind!=JsonValueKind.Object)return false;
                if(!options.RootElement.TryGetProperty("StockParts",out var parts)){
                    if(requireStockParts)return false;
                    continue;
                }
                if(parts.ValueKind!=JsonValueKind.Array||parts.GetArrayLength()>20)return false;
                foreach(var part in parts.EnumerateArray()){
                    if(part.ValueKind!=JsonValueKind.Object||!part.TryGetProperty("VariantId",out var id)||
                        id.ValueKind!=JsonValueKind.String||!id.TryGetGuid(out var component)||component==Guid.Empty||component==main||
                        !part.TryGetProperty("PerUnit",out var count)||count.ValueKind!=JsonValueKind.Number||
                        !count.TryGetInt32(out var perUnit)||perUnit is <1 or >1000)return false;
                    needed[component]=checked(needed.GetValueOrDefault(component)+(long)line.Quantity*perUnit);
                }
            }
        }catch(Exception ex) when(ex is JsonException or OverflowException){return false;}
        if(!seenLine)return false;
        quantities=needed;return true;
    }

    // Only read and lock here; applying stock changes after all checks succeed
    // prevents partial allocation on a failed line and preserves transaction atomicity.
    internal static async Task<List<(MenuVariant Variant,int Quantity)>?> LockAvailableAsync(KafeDbContext db,Guid branchId,
        IReadOnlyDictionary<Guid,long> quantities,CancellationToken ct)
    {
        if(db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Stock allocation requires an active checkout transaction.");
        var changes=new List<(MenuVariant,int)>();
        foreach(var (id,quantity) in quantities.OrderBy(x=>x.Key)){
            if(id==Guid.Empty||quantity<=0||quantity>int.MaxValue||!await BookingAllocation.Lock(db,"MenuVariants",id,ct))return null;
            var variant=await db.Set<MenuVariant>().SingleOrDefaultAsync(v=>v.Id==id&&v.BranchId==branchId,ct);
            if(variant is null||variant.StockOnHand is {} stock&&stock<quantity)return null;
            if(variant.StockOnHand is not null)changes.Add((variant,(int)quantity));
        }
        return changes;
    }
    internal static void Apply(IEnumerable<(MenuVariant Variant,int Quantity)> changes)
    {
        foreach(var (variant,quantity) in changes)variant.StockOnHand-=quantity;
    }
}
