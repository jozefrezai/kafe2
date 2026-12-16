using System.Data;
using System.Text.RegularExpressions;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed class SandboxOfferPolicyStore(KafeDbContext db, TimeProvider clock)
{
    public sealed record Rule(int Revision, int MaximumPercent);
    public const int MinimumPercent = 10;
    private static readonly Rule Initial = new(0, 80);
    public async Task<Rule> ReadAsync(Guid city, CancellationToken ct)
    {
        EnsureSandbox();
        return await db.Database.SqlQuery<Rule>($"""
            SELECT Revision, MaximumPercent FROM dbo.SandboxCityOfferRules WHERE CityId={city}
            """).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct) ?? Initial;
    }
    public async Task<Rule?> SaveLockedAsync(Guid actor, Guid city, int expected, int maximum, CancellationToken ct)
    {
        var current = await ReadAsync(city, ct);
        if (maximum is < MinimumPercent or > 99 || expected != current.Revision) return null;
        if (current.MaximumPercent == maximum) return current;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var revision = checked(current.Revision + 1);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.SandboxCityOfferRules (CityId,Revision,MaximumPercent) VALUES ({city},{revision},{maximum})
            """, ct);
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor, CorrelationId = Guid.NewGuid(),
            TargetId = city, TargetKind = "SandboxCityOfferRule", Action = "OfferMaximumChanged",
            RecordedUtc = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(revision, maximum);
    }
    public async Task<T> InCityLockAsync<T>(Guid city, Func<Task<T>> action, CancellationToken ct)
    {
        EnsureSandbox();
        if(city == Guid.Empty || db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Expected a valid sandbox city and a fresh context.");
        var resource = $"sandbox-city-offer-policy:{city:N}";
        await db.Database.OpenConnectionAsync(ct);
        var acquired = false;
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @lockResult int;
                EXEC @lockResult = sys.sp_getapplock @Resource={resource},@LockMode='Exclusive',@LockOwner='Session',@LockTimeout=5000;
                IF @lockResult < 0 THROW 51139,'Sandbox offer policy is busy.',1;
                """, ct);
            acquired = true;
            return await action();
        }
        finally
        {
            try
            {
                if (acquired) await db.Database.ExecuteSqlInterpolatedAsync($"""
                    EXEC sys.sp_releaseapplock @Resource={resource},@LockOwner='Session';
                    """, CancellationToken.None);
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }
    }

    private void EnsureSandbox()
    {
        var c = db.Database.GetDbConnection();
        if (!string.Equals(c.DataSource, @"(localdb)\MSSQLLocalDB", StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(c.Database, @"\AKafe2_Demo_[a-f0-9]{12}\z", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Offer policy preview requires isolated LocalDB.");
    }
}
