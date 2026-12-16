using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

internal static class PreorderRescheduleCheck
{
    internal static async Task<bool> IsAvailableAsync(KafeDbContext db, Purchase purchase, DateTimeOffset start,
        DateTimeOffset now, CancellationToken ct)
    {
        if (purchase.Kind == PurchaseKind.PrepaidCredit) return true;
        if (purchase.Kind != PurchaseKind.Preorder || start <= now) return false;
        var lines = await db.Set<PurchaseLine>().AsNoTracking().Where(l => l.PurchaseId == purchase.Id).Take(26).ToListAsync(ct);
        if (lines.Count is < 1 or > 25) return false;
        var zoneId = await (from b in db.Branches join c in db.Cities on b.CityId equals c.Id
            where b.Id == purchase.BranchId select c.TimeZoneId).SingleAsync(ct);
        var local = TimeZoneInfo.ConvertTime(start, TimeZoneInfo.FindSystemTimeZoneById(zoneId)).DateTime;
        var ids = new HashSet<Guid>();
        var minimumPrep = 0;
        foreach (var line in lines)
        {
            if (line.MenuVariantId is not { } id || id == Guid.Empty) return false;
            ids.Add(id);
            try
            {
                using var json = JsonDocument.Parse(line.OptionsSnapshotJson);
                if (json.RootElement.ValueKind != JsonValueKind.Object ||
                    !json.RootElement.TryGetProperty("StockParts", out var parts) || parts.ValueKind != JsonValueKind.Array ||
                    parts.GetArrayLength() > 20) return false;
                if (json.RootElement.TryGetProperty("PreparationMinutes", out var prep))
                {
                    if (!prep.TryGetInt32(out var minutes) || minutes < 0) return false;
                    minimumPrep = Math.Max(minimumPrep, minutes);
                }
                foreach (var part in parts.EnumerateArray())
                {
                    if (!part.TryGetProperty("VariantId", out var value) || !value.TryGetGuid(out var component) ||
                        component == Guid.Empty) return false;
                    ids.Add(component);
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { return false; }
        }
        var variants = ids.ToArray();
        var menu = await (from v in db.Set<MenuVariant>().AsNoTracking()
            join i in db.Set<MenuItem>().AsNoTracking() on v.ItemId equals i.Id
            where variants.Contains(v.Id) && v.BranchId == purchase.BranchId && i.BranchId == purchase.BranchId && i.IsActive
            select new { i.Id, i.PreparationMinutes }).ToListAsync(ct);
        if (menu.Count != variants.Length || Math.Max(minimumPrep, menu.Max(x => x.PreparationMinutes)) > (start - now).TotalMinutes)
            return false;
        var menuIds = menu.Select(i => i.Id).Distinct().ToArray();
        var windows = await db.Set<MenuServingWindow>().AsNoTracking().Where(w => w.BranchId == purchase.BranchId &&
            menuIds.Contains(w.ItemId)).ToListAsync(ct);
        return windows.GroupBy(w => w.ItemId).All(g => CheckoutStarter.ServedAt(g.ToList(), local));
    }
}