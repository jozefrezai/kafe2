using System.Data;
using System.Numerics;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public enum PriceWriteOutcome { Recorded, Replayed, Missing, Forbidden, Invalid, OutOfOrder }
public readonly record struct PriceWriteResult(PriceWriteOutcome Outcome, Guid? RevisionId, bool IncreasedAboveThreshold);
public sealed record PublicMenuVariant(Guid ItemId, Guid VariantId, string Name, string Size, string Ingredients,
    string? ImageKey, MenuItemKind Kind, long PriceRial, int PreparationMinutes, bool InStock);

public sealed class VersionedMenuPrices(KafeDbContext db, TimeProvider clock)
{
    public async Task<PriceWriteResult> AppendAsync(Guid actor, Guid branchId, Guid variantId, long amountRial,
        DateTimeOffset effectiveFromUtc, int warningIncreaseBasisPoints, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        if (actor == Guid.Empty || branchId == Guid.Empty || variantId == Guid.Empty || amountRial < 0 ||
            effectiveFromUtc.Offset != TimeSpan.Zero || effectiveFromUtc == default ||
            warningIncreaseBasisPoints < 0)
            return new(PriceWriteOutcome.Invalid, null, false);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a new context for a price change.");
        var access = new BranchAccessReader(db);
        if (!await access.CanOwnerReadAsync(actor, branchId, ct) &&
            !await access.HasScopedPermissionAsync(actor, branchId, "Catalog.Prices", ct))
            return new(PriceWriteOutcome.Forbidden, null, false);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockVariantAsync(variantId, branchId, ct)) return new(PriceWriteOutcome.Missing, null, false);
        var open = await db.Set<MenuVariantPrice>().SingleOrDefaultAsync(x => x.VariantId == variantId &&
            x.EffectiveUntilUtc == null, ct);
        if (open is not null && open.EffectiveFromUtc == effectiveFromUtc && open.PriceRial == amountRial)
            return new(PriceWriteOutcome.Replayed, open.Id, false);
        if (effectiveFromUtc < now || (open is not null && effectiveFromUtc <= open.EffectiveFromUtc))
            return new(PriceWriteOutcome.OutOfOrder, null, false);
        var warning = open is not null && amountRial > open.PriceRial &&
            (open.PriceRial == 0 || ((BigInteger)amountRial - open.PriceRial) * 10_000 >
             (BigInteger)open.PriceRial * warningIncreaseBasisPoints);
        if (open is not null)
        {
            open.EffectiveUntilUtc = effectiveFromUtc;
            // Close the filtered unique index entry before inserting its successor, in the same transaction.
            await db.SaveChangesAsync(ct);
        }
        var versionId = Guid.NewGuid();
        db.Add(new MenuVariantPrice { Id = versionId, VariantId = variantId, PriceRial = amountRial,
            EffectiveFromUtc = effectiveFromUtc });
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor, BranchId = branchId, TargetId = variantId,
            TargetKind = "MenuVariant", Action = "PriceVersionAppended", ReasonCode = warning ? "PRICE_JUMP" : null,
            CorrelationId = versionId, RecordedUtc = now });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(PriceWriteOutcome.Recorded, versionId, warning);
    }

    public async Task<IReadOnlyList<PublicMenuVariant>> PublicMenuAsync(Guid branchId, CancellationToken ct = default)
    {
        if (await new PublicBranchReader(db).FindAsync(branchId, ct) is null) return [];
        var time = clock.GetUtcNow();
        return await (from item in db.Set<MenuItem>().AsNoTracking()
             join variation in db.Set<MenuVariant>().AsNoTracking() on new { item.BranchId, ItemId = item.Id }
                 equals new { variation.BranchId, variation.ItemId }
             join version in db.Set<MenuVariantPrice>().AsNoTracking() on variation.Id equals version.VariantId
             where item.BranchId == branchId && item.IsActive && version.EffectiveFromUtc <= time &&
                 (version.EffectiveUntilUtc == null || time < version.EffectiveUntilUtc)
             orderby item.Name, variation.SizeName, variation.Id
             select new PublicMenuVariant(item.Id, variation.Id, item.Name, variation.SizeName, item.Ingredients,
                 item.PublicImageKey, item.Kind, version.PriceRial, item.PreparationMinutes,
                 variation.StockOnHand == null || variation.StockOnHand > 0)).ToListAsync(ct);
    }

    private async Task<bool> LockVariantAsync(Guid variantId, Guid branchId, CancellationToken ct)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = "SELECT Id FROM dbo.MenuVariants WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id AND BranchId=@branch;";
        foreach (var (name, value) in new[] { ("@id", variantId), ("@branch", branchId) })
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name; p.DbType = DbType.Guid; p.Value = value;
            cmd.Parameters.Add(p);
        }
        return await cmd.ExecuteScalarAsync(ct) is Guid;
    }
}
