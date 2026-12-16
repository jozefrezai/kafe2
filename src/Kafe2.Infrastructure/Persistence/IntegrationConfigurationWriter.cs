using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public enum IntegrationRevisionOutcome { Invalid, Forbidden, Missing, LiveRequiresVerification, Replayed, Changed, ChangedRequest }
public sealed record IntegrationDraft(Guid RequestId, IntegrationKind Kind, string ProviderKey, bool Sandbox,
    Guid? CityId, Guid? BranchId, int TimeoutSeconds, bool Enable, string? SecretReference = null,
    IntegrationPublicOptions? Options = null, int Priority = 0);
public sealed record IntegrationPublicOptions(GatewayMoneyUnit? AmountUnit = null, string? Template = null,
    RoutePoint? MapCenter = null, RouteMode? TravelMode = null)
{
    internal bool IsValidFor(IntegrationKind kind) =>
        (AmountUnit is not { } unit || kind == IntegrationKind.Payment && Enum.IsDefined(unit)) &&
        (Template is null || kind == IntegrationKind.Messaging && Template.Length is >= 1 and <= 60 &&
            Template.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) &&
        (MapCenter is not { } center || kind == IntegrationKind.Map && center.IsValid) &&
        (TravelMode is not { } mode || kind == IntegrationKind.Routing && Enum.IsDefined(mode));
}
public sealed record IntegrationDraftResult(IntegrationRevisionOutcome Outcome, int? Revision = null);
public sealed record SandboxIntegrationSelection(IntegrationKind Kind, string Provider, int Revision, int TimeoutSeconds,
    IntegrationPublicOptions? Options = null);

/// <summary>Versioned, least-scoped configuration. Drafts never provide a path to turn on a live provider.</summary>
public sealed class IntegrationConfigurationWriter(KafeDbContext db, TimeProvider clock)
{
    public async Task<IntegrationDraftResult> SaveAsync(Guid actor, IntegrationDraft d, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(d);
        if (actor == Guid.Empty || d.RequestId == Guid.Empty || !Enum.IsDefined(d.Kind) || d.BranchId == Guid.Empty ||
            d.Priority is < 0 or > 99 || d.CityId == Guid.Empty || d.BranchId.HasValue && d.CityId.HasValue || d.TimeoutSeconds is < 1 or > 45 ||
            d.ProviderKey is not { Length: >=2 and <=60 } ||
            !d.ProviderKey.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') ||
            d.SecretReference is { } secret && (secret.Length is < 10 or > 90 || !secret.StartsWith("env:KAFE2_", StringComparison.Ordinal) ||
                !secret[4..].All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_')))
            return new(IntegrationRevisionOutcome.Invalid);
        if (d.Options is { } publicOptions && !publicOptions.IsValidFor(d.Kind))
            return new(IntegrationRevisionOutcome.Invalid);
        var allowed = d.Kind switch
        { IntegrationKind.Payment => "mock-payment", IntegrationKind.Messaging => "mock-messaging",
          IntegrationKind.Map => "local-map", _ => "local-routing" };
        if (d.Sandbox && ((d.ProviderKey != allowed && d.ProviderKey != allowed + "-backup") || d.SecretReference is not null))
            return new(IntegrationRevisionOutcome.Invalid);
        if (!d.Sandbox && d.Enable) return new(IntegrationRevisionOutcome.LiveRequiresVerification);
        var city = d.CityId;
        if (d.BranchId is { } branch)
        {
            city = await db.Branches.AsNoTracking().Where(b => b.Id == branch).Select(b => (Guid?)b.CityId).SingleOrDefaultAsync(ct);
            if (city is null) return new(IntegrationRevisionOutcome.Missing);
        }
        else if (city.HasValue && !await db.Cities.AnyAsync(c => c.Id == city, ct))
            return new(IntegrationRevisionOutcome.Missing);
        var permitted = await (from a in db.Set<ScopedRoleAssignment>() join r in db.Set<RolePermission>() on a.RoleId equals r.RoleId
            where a.UserId == actor && r.PermissionKey == "Integrations.Configure" &&
                (a.BranchId == null && a.CityId == null ||
                 d.BranchId != null && a.BranchId == d.BranchId ||
                 city != null && a.BranchId == null && a.CityId == city)
            select a.Id).AnyAsync(ct);
        if (!permitted) return new(IntegrationRevisionOutcome.Forbidden);
        var environment = d.Sandbox ? "Sandbox" : "Live";
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", actor, ct)) return new(IntegrationRevisionOutcome.Forbidden);
        await LockStream($"{d.Kind}:{d.ProviderKey}:{environment}:{d.CityId}:{d.BranchId}", ct);
        var current = db.Set<IntegrationRevision>();
        var paramsJson = d.Options is null or { AmountUnit: null, Template: null, MapCenter: null, TravelMode: null }
            ? JsonSerializer.Serialize(new { d.TimeoutSeconds })
            : JsonSerializer.Serialize(new { d.TimeoutSeconds, d.Options });
        var prior = await (from a in db.Set<AuditRecord>() join r in current on a.TargetId equals r.Id
            where a.ActorId == actor && a.CorrelationId == d.RequestId && a.TargetKind == "IntegrationRevision"
            select r).AsNoTracking().SingleOrDefaultAsync(ct);
        if (prior is not null) return prior.Kind == d.Kind && prior.ProviderKey == d.ProviderKey && prior.EnvironmentName == environment &&
            prior.CityId == d.CityId && prior.BranchId == d.BranchId && prior.PublicSettingsJson == paramsJson &&
            prior.SecretReference == d.SecretReference && prior.Enabled == d.Enable && prior.Priority == d.Priority
                ? new(IntegrationRevisionOutcome.Replayed, prior.Revision) : new(IntegrationRevisionOutcome.ChangedRequest);
        var max = await current.Where(r => r.Kind == d.Kind && r.ProviderKey == d.ProviderKey &&
            r.EnvironmentName == environment && r.BranchId == d.BranchId && r.CityId == d.CityId)
            .Select(r => (int?)r.Revision).MaxAsync(ct) ?? 0;
        var row = new IntegrationRevision { Id = Guid.NewGuid(), Kind = d.Kind, ProviderKey = d.ProviderKey,
            EnvironmentName = environment, BranchId = d.BranchId, CityId = d.CityId, Revision = checked(max + 1),
            Priority = d.Priority, SecretReference = d.SecretReference, PublicSettingsJson = paramsJson, Enabled = d.Enable,
            EffectiveUtc = clock.GetUtcNow() };
        db.AddRange(row, new AuditRecord { Id = Guid.NewGuid(), ActorId = actor, BranchId = d.BranchId, TargetKind = "IntegrationRevision",
            TargetId = row.Id, Action = "IntegrationDraftRecorded", CorrelationId = d.RequestId, RecordedUtc = row.EffectiveUtc });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(IntegrationRevisionOutcome.Changed, row.Revision);
    }

    public async Task<SandboxIntegrationSelection?> ResolveSandboxAsync(IntegrationKind kind, Guid branchId, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(kind) || branchId == Guid.Empty) return null;
        var city = await db.Branches.AsNoTracking().Where(b => b.Id == branchId).Select(b => (Guid?)b.CityId).SingleOrDefaultAsync(ct);
        if (city is null) return null;
        var now = clock.GetUtcNow();
        var row = await db.Set<IntegrationRevision>().AsNoTracking().Where(r => r.Kind == kind && r.EnvironmentName == "Sandbox" &&
            r.EffectiveUtc <= now && !r.ProviderKey.EndsWith("-backup") && (r.BranchId == branchId || r.BranchId == null && (r.CityId == city || r.CityId == null)))
            .OrderByDescending(r => r.BranchId != null).ThenByDescending(r => r.CityId != null).ThenByDescending(r => r.Revision)
            .FirstOrDefaultAsync(ct);
        if (row is null || !row.Enabled || row.SecretReference is not null) return null;
        using var settings = JsonDocument.Parse(row.PublicSettingsJson);
        if (!settings.RootElement.TryGetProperty("TimeoutSeconds", out var timeout) || !timeout.TryGetInt32(out var seconds) ||
            seconds is <1 or >45) return null;
        IntegrationPublicOptions? options = null;
        if (settings.RootElement.TryGetProperty("Options", out var supplied))
        {
            try { options = supplied.Deserialize<IntegrationPublicOptions>(); }
            catch (JsonException) { return null; }
            if (options is null || !options.IsValidFor(kind)) return null;
        }
        return new(row.Kind, row.ProviderKey, row.Revision, seconds, options);
    }

    private async Task LockStream(string stream, CancellationToken ct)
    {
        await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@key,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; SELECT @r;";
        var p = cmd.CreateParameter(); p.ParameterName = "@key";
        p.Value = "kafe2:integration:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stream)));
        cmd.Parameters.Add(p);
        if (await cmd.ExecuteScalarAsync(ct) is not int r || r < 0) throw new TimeoutException("Integration revision lock unavailable.");
    }
}
