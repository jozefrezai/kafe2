using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record OwnerSeat(string Label, int Seats, int OnlineSeats, int Minutes, long MinimumRial);
public sealed record OwnerMenuDraft(string Category, string Title, string Size, long PriceRial,
    int Preparation, int? Stock, string? Ingredients);
public enum OwnerCreateStatus { Missing, Invalid, Duplicate, Created }
public sealed record OwnerCreateResult(OwnerCreateStatus Status, Guid? Id = null);

public sealed class OwnerCatalogWriter(KafeDbContext db, TimeProvider clock)
{
    public Task<OwnerCreateResult> CreateSeatAsync(Guid actor, Guid branch, OwnerSeat input, CancellationToken ct) =>
        WriteAsync(actor, branch, nameof(SeatResource), "SeatResourceCreated", async (id, now) =>
        {
            var label = input.Label?.Trim();
            if (string.IsNullOrEmpty(label) || label.Length > 80 || label.Any(char.IsControl) ||
                input.Seats is < 1 or > 100 || input.OnlineSeats < 0 || input.OnlineSeats > input.Seats ||
                input.Minutes is < 15 or > 240 || input.MinimumRial is < 0 or > 1_000_000_000)
                return OwnerCreateStatus.Invalid;
            if (await db.SeatResources.AnyAsync(x => x.BranchId == branch && x.Label == label, ct))
                return OwnerCreateStatus.Duplicate;
            db.SeatResources.Add(new SeatResource
            {
                Id = id, BranchId = branch, Label = label, Seats = input.Seats, OnlineSeats = input.OnlineSeats,
                DefaultVisitMinutes = input.Minutes, CleanupMinutes = 10, MinimumRial = input.MinimumRial,
                MinimumKind = input.MinimumRial > 0 ? MinimumKind.PerTable : MinimumKind.None
            });
            return OwnerCreateStatus.Created;
        }, ct);

    public Task<OwnerCreateResult> CreateMenuDraftAsync(Guid actor, Guid branch, OwnerMenuDraft input, CancellationToken ct) =>
        WriteAsync(actor, branch, nameof(MenuItem), "MenuItemDrafted", async (id, now) =>
        {
            var group = input.Category?.Trim();
            var name = input.Title?.Trim();
            var size = input.Size?.Trim();
            var ingredients = input.Ingredients?.Trim() ?? "";
            if (string.IsNullOrEmpty(group) || group.Length > 120 || group.Any(char.IsControl) ||
                string.IsNullOrEmpty(name) || name.Length > 100 || name.Any(char.IsControl) ||
                string.IsNullOrEmpty(size) || size.Length > 60 || size.Any(char.IsControl) ||
                ingredients.Length > 300 || input.PriceRial is < 10 or > 1_000_000_000 ||
                input.Preparation is < 0 or > 180 || input.Stock is < 0 or > 100_000)
                return OwnerCreateStatus.Invalid;
            if (await db.Set<MenuItem>().AnyAsync(x => x.BranchId == branch && x.Name == name, ct))
                return OwnerCreateStatus.Duplicate;
            var category = await db.Set<MenuCategory>().Where(x => x.BranchId == branch && x.Name == group)
                .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
            if (category is null)
            {
                category = Guid.NewGuid();
                db.Add(new MenuCategory { Id = category.Value, BranchId = branch, Name = group });
            }
            var variant = Guid.NewGuid();
            db.Add(new MenuItem
            {
                Id = id, CategoryId = category.Value, BranchId = branch, IsActive = false, Name = name,
                Kind = MenuItemKind.Product, PreparationMinutes = input.Preparation, Ingredients = ingredients
            });
            db.Add(new MenuVariant { Id = variant, BranchId = branch, ItemId = id, SizeName = size, StockOnHand = input.Stock });
            db.Add(new MenuVariantPrice { Id = Guid.NewGuid(), VariantId = variant, EffectiveFromUtc = now, PriceRial = input.PriceRial });
            return OwnerCreateStatus.Created;
        }, ct);

    private async Task<OwnerCreateResult> WriteAsync(Guid actor, Guid branch, string kind, string action,
        Func<Guid, DateTimeOffset, Task<OwnerCreateStatus>> stage, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction != null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Owner catalog writes require a clean context.");
        // Serialize creation per branch and retain the ownership read lock through commit.
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (actor == Guid.Empty || branch == Guid.Empty || !await BookingAllocation.Lock(db, "Branches", branch, ct) ||
            !await new BranchAccessReader(db).CanOwnerReadAsync(actor, branch, ct) ||
            !await db.Branches.AnyAsync(x => x.Id == branch && x.OwnerAcceptance == ReviewState.Accepted, ct))
            return new(OwnerCreateStatus.Missing);
        var id = Guid.NewGuid();
        var now = clock.GetUtcNow();
        var status = await stage(id, now);
        if (status != OwnerCreateStatus.Created) return new(status);
        db.Add(new AuditRecord
        {
            Id = Guid.NewGuid(), CorrelationId = Guid.NewGuid(), RecordedUtc = now, ActorId = actor,
            BranchId = branch, TargetId = id, TargetKind = kind, Action = action
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(status, id);
    }
}
