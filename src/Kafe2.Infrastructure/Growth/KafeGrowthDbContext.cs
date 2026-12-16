using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Kafe2.Infrastructure.Growth;

public enum GrowthFeature
{
    GlobalRewards=1, BranchClub=2, BirthdayGift=3, Referrals=4, MarketerRewards=5,
    Advertising=6, Festivals=7, Coupons=8, DynamicProfiles=9, OptionalServices=10,
    ChannelNotifications=11, SupportChat=12, ScheduledReports=13, RiskMonitoring=14
}

public sealed class GrowthFeatureActivation
{
    public GrowthFeature Feature { get; set; }
    public bool Enabled { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset? ChangedUtc { get; set; }
    public Guid? ChangedByUserId { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

/// <summary>Additive V2 schema and history. V1 identity, bookings, outlets and ledger remain authoritative.</summary>
public sealed class KafeGrowthDbContext(DbContextOptions<KafeGrowthDbContext> options) : DbContext(options)
{
    public DbSet<GrowthFeatureActivation> FeatureActivations => Set<GrowthFeatureActivation>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasDefaultSchema("v2");
        RewardSchema.Map(builder);
        ReferralSchema.Map(builder);
        PromotionSchema.Map(builder);
        VenueExpansionSchema.Map(builder);
        GrowthOperationsSchema.Map(builder);
        builder.Entity<GrowthFeatureActivation>(entity =>
        {
            entity.ToTable("FeatureActivations", table =>
            {
                table.HasCheckConstraint("CK_V2_Feature_Range", "[Feature] BETWEEN 1 AND 14");
                table.HasCheckConstraint("CK_V2_Feature_Audit",
                    "([Revision] = 0 AND [Enabled] = 0 AND [ChangedUtc] IS NULL AND [ChangedByUserId] IS NULL) OR ([Revision] > 0 AND [ChangedUtc] IS NOT NULL AND [ChangedByUserId] IS NOT NULL)");
            });
            entity.HasKey(x=>x.Feature);
            entity.Property(x=>x.Feature).ValueGeneratedNever();
            entity.Property(x=>x.RowVersion).IsRowVersion();
            entity.HasData(Enum.GetValues<GrowthFeature>().Select(x=>new {Feature=x,Enabled=false,Revision=0}).ToArray());
        });
    }
}

/// <summary>Design-time and CLI migration steps are restricted to deliberately named synthetic LocalDBs.</summary>
public sealed class KafeGrowthDesignFactory : IDesignTimeDbContextFactory<KafeGrowthDbContext>
{
    public KafeGrowthDbContext CreateDbContext(string[] args)
    {
        var name=Environment.GetEnvironmentVariable("KAFE2_V2_LOCALDB");
        if(!OperatingSystem.IsWindows()||name is null||
            !System.Text.RegularExpressions.Regex.IsMatch(name,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z"))
            throw new InvalidOperationException("Set KAFE2_V2_LOCALDB to an isolated synthetic LocalDB name.");
        var conn=new Microsoft.Data.SqlClient.SqlConnectionStringBuilder
        {
            DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=name,IntegratedSecurity=true,
            ConnectTimeout=10,TrustServerCertificate=true
        };
        return new KafeGrowthDbContext(new DbContextOptionsBuilder<KafeGrowthDbContext>()
            .UseSqlServer(conn.ConnectionString,sql=>sql.MigrationsHistoryTable("__GrowthMigrationsHistory","v2")).Options);
    }
}

