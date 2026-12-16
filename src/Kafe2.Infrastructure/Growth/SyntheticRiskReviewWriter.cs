using System.Data;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

/// <summary>Isolated risk observations and attribution. No automatic suspension, sanctions or account editing.</summary>
public sealed class SyntheticRiskReviewWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    public async Task<(RiskSuggestion Suggestion,Guid? Id)> EvaluateAdWindowAsync(Guid branch,DateOnly utcDay,int minSample,int thresholdBasisPoints,
        CancellationToken ct=default)
    {
        if(!Allowed()||branch==Guid.Empty)return (new(RiskSuggestionOutcome.Invalid),null);
        EnsureFresh();
        var now=clock.GetUtcNow();
        var from=new DateTimeOffset(utcDay.ToDateTime(TimeOnly.MinValue),TimeSpan.Zero);
        if(from.Year<2000||from>=now||now-from>TimeSpan.FromDays(32))return (new(RiskSuggestionOutcome.Invalid),null);
        var until=from.AddDays(1);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.RiskMonitoring&&f.Enabled,ct))
            return (new(RiskSuggestionOutcome.Invalid),null);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Branches WITH (UPDLOCK,HOLDLOCK) WHERE Id={branch}
            """).SingleOrDefaultAsync(ct);
        if(locked!=branch)return (new(RiskSuggestionOutcome.Invalid),null);
        var events=db.Set<AdvertisingEvent>().AsNoTracking().Where(e=>e.SeenUtc>=from&&e.SeenUtc<until&&
            (e.Validation==AdvertisingValidation.Invalid||e.Validation==AdvertisingValidation.Valid)&&
            db.Set<AdvertisingFlight>().Any(f=>f.Id==e.FlightId&&f.BranchId==branch));
        var n=await events.GroupBy(_=>1).Select(a=>new{All=a.LongCount(),Bad=a.LongCount(e=>e.Validation==AdvertisingValidation.Invalid)})
            .SingleOrDefaultAsync(ct);
        var suggestion=GrowthRiskPolicy.InvalidAdRatio(n?.All??0,n?.Bad??0,minSample,thresholdBasisPoints);
        if(suggestion.Outcome!=RiskSuggestionOutcome.ReviewSuggested)return (suggestion,null);
        var key=$"{branch:N}:{utcDay:yyyy-MM-dd}";
        var former=await db.Set<GrowthRiskObservation>().AsNoTracking().SingleOrDefaultAsync(x=>x.RuleKey==suggestion.ReasonCode&&x.SignalKey==key,ct);
        if(former is not null)return (suggestion,former.Id);
        var record=new GrowthRiskObservation {Id=Guid.NewGuid(),BranchId=branch,SignalKey=key,RuleKey=suggestion.ReasonCode!,
            Severity=suggestion.Severity!.Value,RecordedUtc=now};
        db.Add(record);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return (suggestion,record.Id);
    }

    public async Task<bool> ReviewAsync(Guid authenticatedActor,Guid observationId,CancellationToken ct=default)
    {
        if(!Allowed()||authenticatedActor==Guid.Empty||observationId==Guid.Empty)return false;
        EnsureFresh();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.GrowthRiskObservations WITH (UPDLOCK,HOLDLOCK) WHERE Id={observationId}
            """).SingleOrDefaultAsync(ct);
        if(locked!=observationId)return false;
        var record=await db.Set<GrowthRiskObservation>().SingleAsync(o=>o.Id==observationId,ct);
        if(record.BranchId is not { } branch)return false;
        var authorized=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
                SELECT 1 FROM dbo.Branches b JOIN dbo.ScopedRoleAssignments s ON s.UserId={authenticatedActor}
                 JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
                WHERE b.Id={branch} AND p.PermissionKey='Risk.Review'
                  AND (s.BranchId=b.Id OR (s.BranchId IS NULL AND (s.CityId=b.CityId OR s.CityId IS NULL)))
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);
        if(authorized!=1)return false;
        if(record.ReviewedUtc.HasValue)return true;
        record.ReviewedById=authenticatedActor;record.ReviewedUtc=clock.GetUtcNow();
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return true;
    }

    private void EnsureFresh()
    {
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
    }
    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

