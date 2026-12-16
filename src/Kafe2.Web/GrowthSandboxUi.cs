using System.Text.RegularExpressions;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal static bool Enabled => OperatingSystem.IsWindows() &&
        Environment.GetEnvironmentVariable("KAFE2_WEB_GROWTH_PREVIEW") == "isolated";

    private static KafeGrowthDbContext Open(KafeDbContext core)
    {
        if (!Enabled || !core.Database.IsSqlServer() ||
            core.Database.GetDbConnection() is not SqlConnection source)
            throw new InvalidOperationException("V2 preview is disabled.");
        var cs = new SqlConnectionStringBuilder(source.ConnectionString);
        if (!cs.IntegratedSecurity || !string.IsNullOrEmpty(cs.AttachDBFilename) ||
            !string.Equals(cs.DataSource, @"(localdb)\MSSQLLocalDB", StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(cs.InitialCatalog, @"\AKafe2_Demo_[a-f0-9]{12}\z", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("The selected database is not a disposable preview.");
        return new KafeGrowthDbContext(new DbContextOptionsBuilder<KafeGrowthDbContext>()
            .UseSqlServer(cs.ConnectionString, sql => sql.MigrationsHistoryTable("__GrowthMigrationsHistory", "v2")).Options);
    }

    private static Task<Dictionary<GrowthFeature,bool>> Flags(KafeGrowthDbContext db, CancellationToken ct) =>
        db.FeatureActivations.AsNoTracking().ToDictionaryAsync(x => x.Feature, x => x.Enabled, ct);

    internal static async Task<IResult> Customer(KafeDbContext core, Guid customer, CancellationToken ct)
    {
        await using var db = Open(core);
        var flags = await Flags(db, ct);
        var global = flags.GetValueOrDefault(GrowthFeature.GlobalRewards);
        var branch = flags.GetValueOrDefault(GrowthFeature.BranchClub);
        var refer = flags.GetValueOrDefault(GrowthFeature.Referrals);
        var notices = flags.GetValueOrDefault(GrowthFeature.ChannelNotifications);
        var birthday = flags.GetValueOrDefault(GrowthFeature.BirthdayGift);
        var clubs = await (from movement in db.Set<RewardPointMovement>().AsNoTracking()
            join program in db.Set<RewardProgram>().AsNoTracking() on movement.ProgramId equals program.Id
            where movement.BeneficiaryId == customer && program.Enabled &&
                (global && program.Kind == RewardProgramKind.GlobalClub || branch && program.Kind == RewardProgramKind.BranchClub)
            group movement by new { program.Id, program.Code, program.Kind, program.BranchId } into series
            orderby series.Key.Kind, series.Key.Code
            select new {series.Key.Code, series.Key.Kind, series.Key.BranchId, points = series.Sum(x => x.Points)})
            .Take(25).ToListAsync(ct);
        var now = TimeProvider.System.GetUtcNow();
        var gifts = await (from gift in db.Set<GiftCredit>().AsNoTracking()
            join program in db.Set<RewardProgram>().AsNoTracking() on gift.ProgramId equals program.Id
            where gift.BeneficiaryId == customer
            orderby gift.IssuedUtc descending, gift.Id
            select new {program.Kind, gift.IssuedRial, gift.AvailableRial, gift.IssuedUtc, gift.ExpiresUtc,
                expired = gift.ExpiresUtc != null && gift.ExpiresUtc <= now}).Take(50).ToListAsync(ct);
        var history = await (from movement in db.Set<GiftCreditMovement>().AsNoTracking()
            join gift in db.Set<GiftCredit>().AsNoTracking() on movement.CreditId equals gift.Id
            where gift.BeneficiaryId == customer orderby movement.RecordedUtc descending, movement.Id
            select new {movement.Kind,movement.AmountRial,movement.RecordedUtc}).Take(50).ToListAsync(ct);
        var referralCodes = refer ? await db.Set<ReferralCode>().AsNoTracking().Where(x => x.ReferrerId == customer &&
            x.RevokedUtc == null && (x.ExpiresUtc == null || x.ExpiresUtc > now))
            .OrderByDescending(x => x.CreatedUtc).Select(x => new { x.Code, x.ExpiresUtc }).Take(12).ToListAsync(ct) : null;
        var consent = notices ? await db.Set<ChannelConsent>().AsNoTracking().Where(x => x.CustomerId == customer)
            .OrderBy(x => x.Channel).Select(x => new {x.Channel, active = x.RevokedUtc == null, x.PolicyRevision}).ToListAsync(ct) : null;
        var preferences = notices ? await db.Set<CustomerGrowthPreferences>().AsNoTracking().Where(x => x.CustomerId == customer)
            .Select(x => new {x.SavedAreaId,x.RadiusMeters,x.QuietFrom,x.QuietUntil,x.TimeZoneId,x.DailyNoticeLimit})
            .SingleOrDefaultAsync(ct) : null;
        var tickets = flags.GetValueOrDefault(GrowthFeature.SupportChat) ?
            await db.Set<GrowthSupportThread>().AsNoTracking().Where(x => x.CustomerId == customer)
                .OrderByDescending(x => x.OpenedUtc).Select(x => new {x.Id,x.Subject,x.OpenedUtc,x.ClosedUtc}).Take(20).ToListAsync(ct) : null;
        var favorites = new List<object>();
        foreach(var id in (await new CustomerEngagementWriter(core, TimeProvider.System).ListFavoritesAsync(customer,ct)).Take(15))
        {
            var match=await new PublicBranchReader(core).FindAsync(id,ct);
            if(match is not null)favorites.Add(new {match.Id,match.Name});
        }
        var branchGoals=branch?await ClubGoals(core,db,customer,now,ct):null;
        var globalRules=global?await (from program in db.Set<RewardProgram>().AsNoTracking()
            join policy in db.Set<RewardPolicyVersion>().AsNoTracking() on program.Id equals policy.ProgramId
            where program.Kind==RewardProgramKind.GlobalClub && program.Enabled && policy.FundingSource==RewardFundingSource.Platform &&
                policy.EffectiveFromUtc<=now && (policy.EffectiveUntilUtc==null || policy.EffectiveUntilUtc>now)
            orderby program.Code
            select new {program.Code,policy.MinimumOrderRial,policy.FixedAwardRial,policy.AwardBasisPoints,policy.EffectiveUntilUtc})
            .Take(25).ToListAsync(ct):null;
        return Results.Ok(new { preview = true, features = new {global,branch,refer,notices,birthday,support=flags.GetValueOrDefault(GrowthFeature.SupportChat)},clubs,branchGoals,globalRules,gifts,history,referralCodes,consent,preferences,tickets,favorites });
    }

    internal static async Task<IResult> Staff(KafeDbContext core, Guid actor, string role, Guid homeCity,
        DateTimeOffset? from, DateTimeOffset? until, CancellationToken ct)
    {
        await using var db = Open(core);
        var flags = await Flags(db, ct);
        var now = TimeProvider.System.GetUtcNow();
        if (role == "Marketer")
        {
            var active = flags.GetValueOrDefault(GrowthFeature.MarketerRewards);
            var periods = active ? await db.Set<MarketerRewardPeriod>().AsNoTracking().Where(x => x.MarketerId == actor)
                .OrderByDescending(x => x.EffectiveFromUtc).Select(x => new {x.BranchId,x.FirstSaleAwardRial,x.CommissionShareBasisPoints,
                    x.EffectiveFromUtc,x.EffectiveUntilUtc, active = x.EffectiveFromUtc <= now && now < x.EffectiveUntilUtc})
                .Take(32).ToListAsync(ct) : null;
            var grants = active ? await db.Set<MarketerRewardEvent>().AsNoTracking().Where(x => x.BeneficiaryId == actor)
                .OrderByDescending(x => x.RecordedUtc).Select(x => new {x.AwardKind,x.GrantedRial,x.RecordedUtc}).Take(40).ToListAsync(ct) : null;
            var acquired=await (from b in core.Branches.AsNoTracking() join v in core.Businesses.AsNoTracking()
                on b.BusinessId equals v.Id where v.RecruitedById==actor
                orderby b.Name,b.Id select new {b.Name,b.Id,b.OwnerAcceptance,b.BusinessReview}).Take(50).ToListAsync(ct);
            var referrals=active?await db.Set<ReferralAttribution>().AsNoTracking().Where(x=>x.ReferrerId==actor)
                .GroupBy(x=>x.Channel).Select(g=>new {channel=g.Key,invited=g.Count(),qualified=g.Count(x=>x.QualifiedUtc!=null)})
                .OrderBy(x=>x.channel).ToListAsync(ct):null;
            var pendingPayout=active?await db.Set<MarketerRewardEvent>().AsNoTracking()
                .Where(x=>x.BeneficiaryId==actor).GroupBy(x=>x.AwardKind)
                .Select(g=>new{kind=g.Key,count=g.Count(),recordedRial=g.Sum(x=>(decimal)x.GrantedRial)})
                .OrderBy(x=>x.kind).ToListAsync(ct):null;
            return Results.Ok(new { preview = true, role, active, periods, grants, acquired, referrals, payout = "Unverified",
                payoutOverview = new{state=!active?"Disabled":pendingPayout!.Count==0?"NoRecordedAwards":"RecordedUnverified", amounts=pendingPayout,
                    isBankConnected=false,verifiedPaidRial=(long?)null} });
        }
        if (role is not ("Owner" or "Manager")) return Results.StatusCode(403);
        var start = from?.ToUniversalTime() ?? now.AddDays(-30);
        var end = until?.ToUniversalTime() ?? now;
        if (end <= start || end - start > TimeSpan.FromDays(366)) return Results.BadRequest();
        var report = await new GrowthScopedReportReader(db, TimeProvider.System).ReadAsync(actor, homeCity, start,end,50,ct);
        var branchIds = report.Select(b => b.BranchId).ToArray();
        var adsOn = flags.GetValueOrDefault(GrowthFeature.Advertising);
        var servicesOn = flags.GetValueOrDefault(GrowthFeature.OptionalServices);
        var services = servicesOn ? await db.Set<OptionalVenueService>().AsNoTracking().Where(x => branchIds.Contains(x.BranchId))
            .OrderBy(x => x.Name).Select(x => new {x.BranchId,x.Code,x.Name,x.Enabled}).Take(80).ToListAsync(ct) : null;
        var schedules = role == "Manager" && flags.GetValueOrDefault(GrowthFeature.ScheduledReports) ?
            await db.Set<GrowthScheduledReport>().AsNoTracking().Where(x => x.ManagerId == actor)
                .OrderBy(x => x.NextRunUtc).Select(x => new {x.ReportKey,x.NextRunUtc,x.Enabled}).Take(25).ToListAsync(ct) : null;
        var first = report.FirstOrDefault();
        var totals = role == "Owner" ? new {
            branches=first?.ScopeBranches??0, bookings=first?.ScopeBookings??0,
            creditRial=(first?.ScopeCreditRial??0).ToString("0", System.Globalization.CultureInfo.InvariantCulture),
            debitRial=(first?.ScopeDebitRial??0).ToString("0", System.Globalization.CultureInfo.InvariantCulture),
            listedBranches=report.Count } : null;
        return Results.Ok(new {preview = true, role, start, end, report, totals, adsOn, servicesOn, services, schedules});
    }
}

