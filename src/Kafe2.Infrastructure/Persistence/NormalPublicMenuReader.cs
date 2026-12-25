using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

/// <summary>Only the existing ordinary catalog fields and the displayed category name.</summary>
public sealed record NormalPublicMenuVariant(Guid VariantId, string Name, string Size, long PriceRial,
    bool InStock, string CategoryName);

/// <summary>Normal catalog projection; legacy PublicMenuAsync and preview consumers are unchanged.</summary>
public sealed class NormalPublicMenuReader(KafeDbContext db, TimeProvider clock)
{
    public async Task<IReadOnlyList<NormalPublicMenuVariant>> ReadAsync(Guid branchId, CancellationToken ct = default)
    {
        if (await new PublicBranchReader(db).FindAsync(branchId, ct) is null) return [];
        return await Candidates(db, branchId, clock.GetUtcNow()).ToListAsync(ct);
    }

    // Keep the same public item, variant, effective price and ordering contract as
    // VersionedMenuPrices.PublicMenuAsync; only normal catalog joins category metadata.
    internal static IQueryable<NormalPublicMenuVariant> Candidates(KafeDbContext db, Guid branchId,
        DateTimeOffset time) =>
        (from item in db.Set<MenuItem>().AsNoTracking()
         join variation in db.Set<MenuVariant>().AsNoTracking() on new { item.BranchId, ItemId = item.Id }
             equals new { variation.BranchId, variation.ItemId }
         join version in db.Set<MenuVariantPrice>().AsNoTracking() on variation.Id equals version.VariantId
         join category in db.Set<MenuCategory>().AsNoTracking() on new { item.BranchId, item.CategoryId }
             equals new { category.BranchId, CategoryId = category.Id }
         where item.BranchId == branchId && item.IsActive && version.EffectiveFromUtc <= time &&
             (version.EffectiveUntilUtc == null || time < version.EffectiveUntilUtc)
         orderby item.Name, variation.SizeName, variation.Id
         select new NormalPublicMenuVariant(variation.Id, item.Name, variation.SizeName, version.PriceRial,
             variation.StockOnHand == null || variation.StockOnHand > 0, category.Name)).Take(40);
}
