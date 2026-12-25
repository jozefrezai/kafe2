using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum MenuPublishOutcome { Missing, Invalid, Forbidden, PrerequisiteMissing, Replayed, Changed, Unauthorized, BranchNotPublic }

public sealed class MenuPublicationWriter(KafeDbContext db, TimeProvider clock)
{
    // Existing trusted generic/sandbox contract remains unchanged.
    public Task<MenuPublishOutcome> SetPublishedAsync(Guid actor, Guid branchId, Guid itemId, bool publish,
        CancellationToken ct = default) => SetCoreAsync(actor, branchId, itemId, publish, null, null, null, ct);

    // Normal owner publication requires typed role auth and accepted ownership, not Catalog.Publish.
    public async Task<MenuPublishOutcome> SetPublishedForOwnerAsync(OrganizationSessions sessions, string? bearer,
        Guid branchId, Guid itemId, bool publish, CancellationToken ct = default)
    {
        if (!OrganizationSessions.IsPortalBearer(bearer, OrganizationPortalRole.Owner) || !sessions.UsesContext(db))
            return MenuPublishOutcome.Unauthorized;
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh normal owner publication context.");
        var initial = await sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Owner, ct);
        if (initial is null) return MenuPublishOutcome.Unauthorized;
        if (branchId == Guid.Empty) return MenuPublishOutcome.Missing;
        return await SetCoreAsync(initial.UserId, branchId, itemId, publish, sessions, bearer, initial, ct);
    }

    private async Task<MenuPublishOutcome> SetCoreAsync(Guid actor, Guid branchId, Guid itemId, bool publish,
        OrganizationSessions? sessions, string? bearer, OrganizationSessionPrincipal? initial, CancellationToken ct)
    {
        if (actor == Guid.Empty || (sessions is null && (branchId == Guid.Empty || itemId == Guid.Empty))) return MenuPublishOutcome.Invalid;
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh menu-publication context.");
        await using var tx = await db.Database.BeginTransactionAsync(sessions is null
            ? IsolationLevel.ReadCommitted : IsolationLevel.Serializable, ct);
        // Same user->branch lock order as normal authenticated mutation flows.
        if (sessions is not null && !await BookingAllocation.Lock(db, "AspNetUsers", actor, ct))
            return MenuPublishOutcome.Unauthorized;
        if (!await BookingAllocation.Lock(db, "Branches", branchId, ct)) return MenuPublishOutcome.Missing;
        if (sessions is not null)
        {
            if (!await SameOwnerSessionAsync()) return MenuPublishOutcome.Unauthorized;
            if (!await OrganizationSessions.PortalAccessCandidates(db, actor, OrganizationPortalRole.Owner)!
                    .AnyAsync(id => id == branchId, ct)) return MenuPublishOutcome.Forbidden;
            // Under the same branch lease as suspension/admission; hiding an item is still allowed
            // while suspended, but activating/replaying an active item cannot bypass current public status.
            if (publish && await new PublicBranchReader(db).FindAsync(branchId, ct) is null)
                return MenuPublishOutcome.BranchNotPublic;
        }
        else
        {
            var access = new BranchAccessReader(db);
            if (!await access.CanOwnerReadAsync(actor, branchId, ct) &&
                !await access.HasScopedPermissionAsync(actor, branchId, "Catalog.Publish", ct))
                return MenuPublishOutcome.Forbidden;
        }
        if (itemId == Guid.Empty) return MenuPublishOutcome.Invalid;
        var item = await db.Set<MenuItem>().SingleOrDefaultAsync(m => m.BranchId == branchId && m.Id == itemId, ct);
        if (item is null) return MenuPublishOutcome.Missing;
        if (item.IsActive == publish)
            return sessions is null || await SameOwnerSessionAsync()
                ? MenuPublishOutcome.Replayed : MenuPublishOutcome.Unauthorized;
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
        if (sessions is not null && !await SameOwnerSessionAsync()) return MenuPublishOutcome.Unauthorized;
        await tx.CommitAsync(ct);
        return MenuPublishOutcome.Changed;

        async Task<bool> SameOwnerSessionAsync() => initial is not null && sessions is not null &&
            await sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Owner, ct) == initial &&
            initial.ExpiresUtc > clock.GetUtcNow();
    }
}
