using System.Data;
using System.Globalization;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

/// <summary>Trusted synthetic profile evidence. It is not accepted from any public route, and no birth date is logged.</summary>
public sealed record SyntheticBirthdayProfile(Guid Customer,DateOnly GregorianBirthDate,bool ExplicitConsent);
public enum SyntheticBirthdayOutcome { Disabled, Missing, Ineligible, Budget, Replayed, Granted }
public sealed record SyntheticBirthdayResult(SyntheticBirthdayOutcome Outcome,long Rial=0);

public sealed class SyntheticBirthdayGrantWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    public async Task<SyntheticBirthdayResult> ApplyAsync(Guid programId,SyntheticBirthdayProfile profile,TimeZoneInfo customerTimeZone,
        long authorizedFixtureFundingRial,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticBirthdayOutcome.Disabled);
        if(programId==Guid.Empty||profile.Customer==Guid.Empty||!profile.ExplicitConsent||authorizedFixtureFundingRial<0)
            return new(SyntheticBirthdayOutcome.Ineligible);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        var now=clock.GetUtcNow();
        var local=TimeZoneInfo.ConvertTime(now,customerTimeZone).DateTime;
        var birth=profile.GregorianBirthDate.ToDateTime(TimeOnly.MinValue);
        if(birth.Year<1900||birth>=local.Date)return new(SyntheticBirthdayOutcome.Ineligible);
        var calendar=new PersianCalendar();
        var eligible=calendar.GetMonth(local)==calendar.GetMonth(birth)&&calendar.GetDayOfMonth(local)==calendar.GetDayOfMonth(birth);
        var key=GrowthAwardPolicy.BirthdayEvent(calendar.GetYear(local));
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.AspNetUsers WITH (UPDLOCK,HOLDLOCK) WHERE Id={profile.Customer}
            """).SingleOrDefaultAsync(ct);
        if(locked!=profile.Customer)return new(SyntheticBirthdayOutcome.Missing);
        var existing=await db.Set<GiftCredit>().AsNoTracking().SingleOrDefaultAsync(g=>
            g.ProgramId==programId&&g.BeneficiaryId==profile.Customer&&g.EventKey==key,ct);
        if(existing is not null)return new(SyntheticBirthdayOutcome.Replayed,existing.IssuedRial);
        var flag=await db.FeatureActivations.AsNoTracking().SingleAsync(f=>f.Feature==GrowthFeature.BirthdayGift,ct);
        if(!flag.Enabled||flag.ChangedUtc is null||!await db.Set<RewardProgram>().AsNoTracking().AnyAsync(p=>
            p.Id==programId&&p.Kind==RewardProgramKind.Birthday&&p.Enabled&&p.BranchId==null,ct))
            return new(SyntheticBirthdayOutcome.Disabled);
        var policies=await db.Set<RewardPolicyVersion>().AsNoTracking().Where(p=>p.ProgramId==programId&&p.FundingSource==RewardFundingSource.Platform&&
            p.EffectiveFromUtc<=now&&(p.EffectiveUntilUtc==null||p.EffectiveUntilUtc>now)).Take(2).ToListAsync(ct);
        if(policies.Count!=1)return new(SyntheticBirthdayOutcome.Ineligible);
        var policy=policies[0];
        var award=GrowthAwardPolicy.Birthday(new GrowthAwardTerms(true,flag.ChangedUtc,policy.EffectiveFromUtc,policy.EffectiveUntilUtc,
            policy.FixedAwardRial,policy.AwardBasisPoints,policy.MinimumOrderRial,policy.MaximumAwardRial),now,eligible,authorizedFixtureFundingRial);
        if(award.Outcome!=GrowthAwardOutcome.Awarded)return new(award.Outcome==GrowthAwardOutcome.InsufficientFunding
            ?SyntheticBirthdayOutcome.Budget:SyntheticBirthdayOutcome.Ineligible);
        db.Add(new GiftCredit {Id=Guid.NewGuid(),ProgramId=programId,PolicyId=policy.Id,BeneficiaryId=profile.Customer,EventKey=key,
            FundingSource=RewardFundingSource.Platform,IssuedRial=award.Rial,AvailableRial=award.Rial,IssuedUtc=now,
            ExpiresUtc=policy.GiftLifetimeDays is { } days?now.AddDays(days):null});
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SyntheticBirthdayOutcome.Granted,award.Rial);
    }

    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

