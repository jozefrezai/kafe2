using System.Data;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticBranchClubPlanOutcome { Disabled, Invalid, Forbidden, Conflict, Replayed, Created }
public sealed record SyntheticBranchClubPlanResult(SyntheticBranchClubPlanOutcome Outcome,Guid? ProgramId=null,Guid? PolicyId=null);

/// <summary>Isolated owner configuration; settings are tied to the immutable funded policy revision.</summary>
public sealed class SyntheticBranchClubPlanWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    internal sealed class StoredRule
    {
        public Guid PolicyId {get;set;}
        public int Kind {get;set;}
        public int VisitTarget {get;set;}
        public long SpendRial {get;set;}
        public int IdleDays {get;set;}
        public DateTimeOffset PeriodFromUtc {get;set;}
        public DateTimeOffset PeriodUntilUtc {get;set;}
    }

    public async Task<SyntheticBranchClubPlanResult> CreateAsync(Guid actor,Guid branchId,Guid requestId,BranchMilestoneKind kind,
        int visitTarget,long spendRial,int idleDays,long fixedGiftRial,int giftLifetimeDays,
        DateTimeOffset periodFrom,DateTimeOffset periodUntil,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticBranchClubPlanOutcome.Disabled);
        if(new[]{actor,branchId,requestId}.Any(g=>g==Guid.Empty)||fixedGiftRial<=0||giftLifetimeDays is <1 or >3650||
            periodFrom.Offset!=TimeSpan.Zero||periodUntil.Offset!=TimeSpan.Zero||periodUntil<=periodFrom||
            !((kind==BranchMilestoneKind.VisitCount&&visitTarget>0&&spendRial==0&&idleDays==0)||
              (kind==BranchMilestoneKind.NetSpend&&visitTarget==0&&spendRial>0&&idleDays==0)||
              (kind==BranchMilestoneKind.ReturnAfterIdle&&visitTarget==0&&spendRial==0&&idleDays is >=1 and <=3650)))
            return new(SyntheticBranchClubPlanOutcome.Invalid);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var owner=await db.Database.SqlQuery<Guid>($"""
            SELECT o.OwnerId AS [Value] FROM dbo.Branches b WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.Businesses o ON o.Id=b.BusinessId WHERE b.Id={branchId}
            """).SingleOrDefaultAsync(ct);
        if(owner!=actor)return new(SyntheticBranchClubPlanOutcome.Forbidden);
        var code=$"branch-club-{requestId:N}";
        var former=await db.Set<RewardProgram>().AsNoTracking().SingleOrDefaultAsync(x=>x.Code==code,ct);
        if(former is not null)
        {
            if(former.BranchId!=branchId)return new(SyntheticBranchClubPlanOutcome.Conflict);
            var prior=await db.Set<RewardPolicyVersion>().AsNoTracking().SingleAsync(p=>p.ProgramId==former.Id&&p.Revision==1,ct);
            var row=await db.Database.SqlQuery<StoredRule>($"""
                SELECT PolicyId,Kind,VisitTarget,SpendRial,IdleDays,PeriodFromUtc,PeriodUntilUtc
                FROM v2.BranchClubMilestoneSettings WHERE PolicyId={prior.Id}
                """).SingleAsync(ct);
            return prior.FixedAwardRial==fixedGiftRial&&prior.GiftLifetimeDays==giftLifetimeDays&&row.Kind==(int)kind&&
                row.VisitTarget==visitTarget&&row.SpendRial==spendRial&&row.IdleDays==idleDays&&row.PeriodFromUtc==periodFrom&&row.PeriodUntilUtc==periodUntil
                ?new(SyntheticBranchClubPlanOutcome.Replayed,former.Id,prior.Id):new(SyntheticBranchClubPlanOutcome.Conflict);
        }
        if(periodFrom<clock.GetUtcNow())return new(SyntheticBranchClubPlanOutcome.Invalid);
        var program=new RewardProgram {Id=Guid.NewGuid(),Code=code,Kind=RewardProgramKind.BranchClub,BranchId=branchId,Enabled=true};
        var policy=new RewardPolicyVersion {Id=Guid.NewGuid(),ProgramId=program.Id,Revision=1,FundingSource=RewardFundingSource.Branch,
            FixedAwardRial=fixedGiftRial,GiftLifetimeDays=giftLifetimeDays,EffectiveFromUtc=periodFrom,EffectiveUntilUtc=periodUntil};
        db.AddRange(program,policy);await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v2.BranchClubMilestoneSettings(PolicyId,ProgramId,Kind,VisitTarget,SpendRial,IdleDays,PeriodFromUtc,PeriodUntilUtc,CreatedById)
            VALUES({policy.Id},{program.Id},{(int)kind},{visitTarget},{spendRial},{idleDays},{periodFrom},{periodUntil},{actor})
            """,ct);
        await tx.CommitAsync(ct);
        return new(SyntheticBranchClubPlanOutcome.Created,program.Id,policy.Id);
    }

    public async Task<ClubGrantResult> ApplyConfiguredSaleAsync(Guid outboxId,Guid programId,CancellationToken ct=default)
    {
        if(!Allowed())return new(ClubGrantOutcome.Disabled);
        if(outboxId==Guid.Empty||programId==Guid.Empty)return new(ClubGrantOutcome.Missing);
        var versions=await db.Database.SqlQuery<StoredRule>($"""
            SELECT s.PolicyId,s.Kind,s.VisitTarget,s.SpendRial,s.IdleDays,s.PeriodFromUtc,s.PeriodUntilUtc
            FROM v2.BranchClubMilestoneSettings s JOIN dbo.OutboxEvents o ON o.Id={outboxId}
                AND o.ContractName='order-finance-closed' AND o.ContractVersion=1
            WHERE s.ProgramId={programId} AND o.OccurredUtc>=s.PeriodFromUtc AND o.OccurredUtc<s.PeriodUntilUtc
            """).Take(2).ToListAsync(ct);
        if(versions.Count!=1)return new(ClubGrantOutcome.Ineligible);
        var t=versions[0];
        return await new SyntheticGlobalClubGrantWriter(db).ApplyBranchMilestoneAsync(outboxId,programId,
            new BranchMilestoneTerms(t.PolicyId,(BranchMilestoneKind)t.Kind,t.VisitTarget,t.SpendRial,t.IdleDays,t.PeriodFromUtc,t.PeriodUntilUtc),ct);
    }
    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

