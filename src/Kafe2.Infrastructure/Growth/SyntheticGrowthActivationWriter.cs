using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticGrowthActivationOutcome { Disabled, Invalid, Forbidden, Stale, Unchanged, Changed }
public sealed record SyntheticGrowthActivationResult(SyntheticGrowthActivationOutcome Outcome,int Revision=0,bool Enabled=false);

/// <summary>Local-only feature administration proof. The actor is supplied by the authenticated application, not a client field.</summary>
public sealed class SyntheticGrowthActivationWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    public async Task<SyntheticGrowthActivationResult> SetAsync(Guid authenticatedActor,GrowthFeature feature,bool enabled,
        int expectedRevision,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticGrowthActivationOutcome.Disabled);
        if(authenticatedActor==Guid.Empty||!Enum.IsDefined(feature)||expectedRevision<0)
            return new(SyntheticGrowthActivationOutcome.Invalid);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var allowed=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
              WHERE s.UserId={authenticatedActor} AND s.BranchId IS NULL AND s.CityId IS NULL AND p.PermissionKey='Growth.Flags'
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);
        if(allowed!=1)return new(SyntheticGrowthActivationOutcome.Forbidden);
        var locked=await db.Database.SqlQuery<int>($"""
            SELECT Feature AS [Value] FROM v2.FeatureActivations WITH (UPDLOCK,HOLDLOCK) WHERE Feature={(int)feature}
            """).SingleOrDefaultAsync(ct);
        if(locked!=(int)feature)return new(SyntheticGrowthActivationOutcome.Invalid);
        var f=await db.FeatureActivations.SingleAsync(x=>x.Feature==feature,ct);
        if(f.Revision!=expectedRevision)return new(SyntheticGrowthActivationOutcome.Stale,f.Revision,f.Enabled);
        if(f.Enabled==enabled)return new(SyntheticGrowthActivationOutcome.Unchanged,f.Revision,f.Enabled);
        var now=clock.GetUtcNow();
        if(now.Offset!=TimeSpan.Zero||f.ChangedUtc is { } past&&past>now)return new(SyntheticGrowthActivationOutcome.Invalid,f.Revision,f.Enabled);
        f.Enabled=enabled;f.Revision=checked(f.Revision+1);f.ChangedUtc=now;f.ChangedByUserId=authenticatedActor;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SyntheticGrowthActivationOutcome.Changed,f.Revision,f.Enabled);
    }

    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

