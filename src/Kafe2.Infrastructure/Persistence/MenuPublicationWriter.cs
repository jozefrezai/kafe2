using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum MenuPublishOutcome { Missing, Invalid, Forbidden, PrerequisiteMissing, Replayed, Changed }

public sealed class MenuPublicationWriter(KafeDbContext db, TimeProvider clock)
{
    public async Task<MenuPublishOutcome> SetPublishedAsync(Guid actor, Guid branchId, Guid itemId, bool publish,
        CancellationToken ct = default)
    {
        if (actor == Guid.Empty || branchId == Guid.Empty || itemId == Guid.Empty) return MenuPublishOutcome.Invalid;
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh menu-publication context.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Branches", branchId, ct)) return MenuPublishOutcome.Missing;
        var access = new BranchAccessReader(db);
        if (!await access.CanOwnerReadAsync(actor, branchId, ct) &&
            !await access.HasScopedPermissionAsync(actor, branchId, "Catalog.Publish", ct))
            return MenuPublishOutcome.Forbidden;
        var item = await db.Set<MenuItem>().SingleOrDefaultAsync(m => m.BranchId == branchId && m.Id == itemId, ct);
        if (item is null) return MenuPublishOutcome.Missing;
        if (item.IsActive == publish) return MenuPublishOutcome.Replayed;
        var now = clock.GetUtcNow();
        if (publish && (string.IsNullOrWhiteSpace(item.Name) || !await db.Set<MenuCategory>().AnyAsync(c => c.Id == item.CategoryId &&
            c.BranchId == branchId, ct) || !await (from v in db.Set<MenuVariant>() join p in db.Set<MenuVariantPrice>() on v.Id equals p.VariantId
            where v.ItemId == itemId && v.BranchId == branchId && p.EffectiveFromUtc <= now &&
                  (p.EffectiveUntilUtc == null || p.EffectiveUntilUtc > now)
            select v.Id).AnyAsync(ct))) return MenuPublishOutcome.PrerequisiteMissing;
        item.IsActive = publish;
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor, BranchId = branchId, CorrelationId = Guid.NewGuid(),
            TargetId = itemId, TargetKind = "MenuItem", Action = publish ? "MenuItemPublished" : "MenuItemUnpublished", RecordedUtc = now });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return MenuPublishOutcome.Changed;
    }
}
