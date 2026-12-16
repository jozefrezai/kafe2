using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticFestivalOutcome { Disabled, Missing, Forbidden, Ineligible, Requested, Approved, Rejected, Replayed, Eligible }
public sealed record SyntheticFestivalResult(SyntheticFestivalOutcome Outcome,int CommissionReductionBasisPoints=0);

/// <summary>Isolated membership workflow: only the branch owner can opt into a campaign for that outlet.</summary>
public sealed class SyntheticFestivalMembershipWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    public Task<SyntheticFestivalResult> RequestAsync(Guid actor,Guid festival,Guid branch,CancellationToken ct=default)=>
        Write(actor,festival,branch,null,ct);
    public Task<SyntheticFestivalResult> DecideAsync(Guid actor,Guid festival,Guid branch,bool accepted,CancellationToken ct=default)=>
        Write(actor,festival,branch,accepted,ct);

    private async Task<SyntheticFestivalResult> Write(Guid actor,Guid festival,Guid branch,bool? decision,CancellationToken ct)
    {
        if(!Allowed())return new(SyntheticFestivalOutcome.Disabled);
        if(actor==Guid.Empty||festival==Guid.Empty||branch==Guid.Empty)return new(SyntheticFestivalOutcome.Missing);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.FestivalCampaigns WITH (UPDLOCK,HOLDLOCK) WHERE Id={festival}
            """).SingleOrDefaultAsync(ct);
        if(locked!=festival)return new(SyntheticFestivalOutcome.Missing);
        var campaign=await db.Set<FestivalCampaign>().AsNoTracking().SingleAsync(f=>f.Id==festival,ct);
        var ownership=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN b.CityId<>{campaign.CityId} THEN 0
                WHEN business.OwnerId={actor} THEN 1
                WHEN EXISTS(SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
                      WHERE s.UserId={actor} AND p.PermissionKey='Festivals.Recruit' AND
                         (s.BranchId=b.Id OR (s.BranchId IS NULL AND (s.CityId=b.CityId OR s.CityId IS NULL)))) THEN 2
                ELSE 0 END AS [Value]
            FROM dbo.Branches b JOIN dbo.Businesses business ON business.Id=b.BusinessId WHERE b.Id={branch}
            """).SingleOrDefaultAsync(ct);
        if(ownership==0||decision.HasValue&&ownership!=1)return new(SyntheticFestivalOutcome.Forbidden);
        var now=clock.GetUtcNow();
        if(!campaign.Enabled||!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.Festivals&&f.Enabled,ct))
            return new(SyntheticFestivalOutcome.Disabled);
        if(now<campaign.StartsUtc||now>=campaign.EndsUtc)return new(SyntheticFestivalOutcome.Ineligible);
        var member=await db.Set<FestivalMembership>().SingleOrDefaultAsync(x=>x.FestivalId==festival&&x.BranchId==branch,ct);
        if(decision is null)
        {
            if(member is not null)return new(SyntheticFestivalOutcome.Replayed);
            db.Add(new FestivalMembership {FestivalId=festival,BranchId=branch,RequestedUtc=now,Status=FestivalJoinState.Requested});
        }
        else
        {
            if(member is null)return new(SyntheticFestivalOutcome.Missing);
            var expected=decision.Value?FestivalJoinState.Approved:FestivalJoinState.Rejected;
            if(member.Status==expected)return new(SyntheticFestivalOutcome.Replayed);
            if(member.Status!=FestivalJoinState.Requested||now<member.RequestedUtc)return new(SyntheticFestivalOutcome.Ineligible);
            member.Status=expected;member.DecidedById=actor;member.DecidedUtc=now;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(decision is null?SyntheticFestivalOutcome.Requested:decision.Value?SyntheticFestivalOutcome.Approved:SyntheticFestivalOutcome.Rejected);
    }

    /// <summary>Reads eligibility only; budget reservation and historic checkout snapshots are not modified here.</summary>
    public async Task<SyntheticFestivalResult> CheckAsync(Guid festival,Guid branch,long verifiedOrderRial,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticFestivalOutcome.Disabled);
        if(festival==Guid.Empty||branch==Guid.Empty||verifiedOrderRial<0)return new(SyntheticFestivalOutcome.Missing);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.Festivals&&f.Enabled,ct))
            return new(SyntheticFestivalOutcome.Disabled);
        var now=clock.GetUtcNow();
        var result=await (from c in db.Set<FestivalCampaign>().AsNoTracking()
            join m in db.Set<FestivalMembership>().AsNoTracking() on c.Id equals m.FestivalId
            join o in db.Set<V1BranchReference>().AsNoTracking() on m.BranchId equals o.Id
            where c.Id==festival&&m.BranchId==branch&&c.Enabled&&c.StartsUtc<=now&&c.EndsUtc>now&&m.Status==FestivalJoinState.Approved&&
                verifiedOrderRial>=c.MinimumOrderRial&&c.UsedRial<c.BudgetRial
            select (int?)c.CommissionReductionBasisPoints).SingleOrDefaultAsync(ct);
        return result is { } discount?new(SyntheticFestivalOutcome.Eligible,discount):new(SyntheticFestivalOutcome.Ineligible);
    }

    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

