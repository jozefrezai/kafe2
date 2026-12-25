// REVIEW ONLY / NEVER RUN before separate source, ownership and native LocalDB admission.
// Exact historical synthetic data declarations from 816799adeef2fb1f29b8bb5d44be7bdef2ab20f3,
// tools/Kafe2.Demo/Program.cs (e82a32e17b00921d04d9ff3dc4f10fe0e0c58aa5).
// This standalone tool never creates, migrates or drops a database, starts a web host,
// contacts a provider or runs a test. Parent harness owns the fresh local catalog.
using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Kafe2.Application.Finance;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

internal static class Program
{
    private const string Instance = @"(localdb)\MSSQLLocalDB";
    private static readonly Regex DemoName = new(@"\AKafe2_Demo_[a-f0-9]{12}\z", RegexOptions.CultureInvariant);
    private static readonly string[] EmptySeedTables =
    [
        "dbo.Cities", "dbo.AspNetUsers", "dbo.Businesses", "dbo.Branches", "dbo.LedgerAccounts",
        "dbo.MenuCategories", "dbo.MenuItems", "dbo.MenuVariants", "dbo.MenuVariantPrices",
        "dbo.CommissionSchedules", "dbo.CommissionTiers", "dbo.SeatResources", "dbo.OperatingHours",
        "dbo.BranchOffers", "v3.ModelOperationalBudgetPolicies", "v3.ModelOperationalBudgetLeases"
    ];

    public static async Task<int> Main(string[] args)
    {
        try
        {
            // No connection string accepted. Exact local fixture identity only, supplied by the
            // already-approved parent harness after pre-create absence and successful own CREATE.
            Need(OperatingSystem.IsWindows() && args.Length == 5 &&
                args[0] == "--seed-only" && args[1] == "--manual-approved");
            var name = args[2];
            Need(DemoName.IsMatch(name));
            Need(int.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out var expectedId) && expectedId > 4);
            Need(long.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out var expectedCreatedTicks) &&
                expectedCreatedTicks > 0 && expectedCreatedTicks <= DateTime.MaxValue.Ticks);
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
                if (entry.Key is string key && (key.StartsWith("KAFE2_", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("ASPNETCORE_ConnectionStrings__", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("SQLCONNSTR_", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("CUSTOMCONNSTR_", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("preexisting-fixture-configuration");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var ct = timeout.Token;
            var local = new SqlConnectionStringBuilder
            {
                DataSource = Instance, InitialCatalog = name, IntegratedSecurity = true,
                TrustServerCertificate = true, ConnectTimeout = 12, ConnectRetryCount = 0,
                Pooling = false, PersistSecurityInfo = false
            };
            await using var connection = new SqlConnection(local.ConnectionString);
            await connection.OpenAsync(ct);
            // Native local instance, current catalog and same owner/ID/creation timestamp;
            // no connection/migration to any other database, no caller-provided server.
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT CONVERT(int, SERVERPROPERTY('IsLocalDB')), DB_NAME(), database_id,
                           create_date, CASE WHEN owner_sid=SUSER_SID() THEN 1 ELSE 0 END
                    FROM sys.databases WHERE name=DB_NAME()
                    """;
                await using var reader = await command.ExecuteReaderAsync(ct);
                Need(await reader.ReadAsync(ct) && !reader.IsDBNull(0) && reader.GetInt32(0) == 1 &&
                    string.Equals(reader.GetString(1), name, StringComparison.Ordinal) &&
                    reader.GetInt32(2) == expectedId && reader.GetDateTime(3).Ticks == expectedCreatedTicks &&
                    reader.GetInt32(4) == 1);
                Need(!await reader.ReadAsync(ct));
            }
            // Same already-open connection retained, no retry or connection substitution.
            await using var db = new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
                .UseSqlServer(connection).Options);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await RequireMigrations(db, "SELECT MigrationId AS [Value] FROM dbo.__EFMigrationsHistory", PersistenceMigrations, ct);
            await RequireMigrations(db, "SELECT MigrationId AS [Value] FROM v2.__GrowthMigrationsHistory", GrowthMigrations, ct);
            await RequireMigrations(db, "SELECT MigrationId AS [Value] FROM dbo.__KafeV3WebMigrationsHistory", RestaurantWebMigrations, ct);
            // The table names are compile-time literals, never argument or environment-derived.
            foreach (var table in EmptySeedTables)
                Need(await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM " + table).SingleAsync(ct) == 0);
            var clock = new FixtureClock(new DateTimeOffset(2026, 12, 14, 10, 30, 0, TimeSpan.Zero));
            var city = new City { Id = Guid.NewGuid(), Name = "بوشهر نمونه", TimeZoneId = "Asia/Tehran" };
            var customer = new KafeUser { Id = Guid.NewGuid(), UserName = "demo-customer", NormalizedUserName = "DEMO-CUSTOMER" };
            db.AddRange(city, customer, new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.GatewayClearing },
                new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.OrderPrepayment },
                new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.PlatformRevenue },
                new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = customer.Id });
            var owners = new Dictionary<Guid, Guid>();
            var fixtures = new[] { ("کافه موج", "کنار ساحل · بوشهر نمونه", 2000, 28.958m, 50.83m),
                ("کافه ماهور", "بافت قدیم · بوشهر نمونه", 1500, 28.9854m, 50.8390m) };
            foreach (var (title, address, discount, lat, lon) in fixtures)
            {
                var owner = new KafeUser { Id = Guid.NewGuid(), PhoneNumber = title == "کافه موج" ? "+989000000002" : "+989000000003", PhoneNumberConfirmed = true };
                var biz = new Business { Id = Guid.NewGuid(), PublicName = title, OwnerId = owner.Id, Type = VenueType.Cafe };
                var b = new Branch { Id = Guid.NewGuid(), BusinessId = biz.Id, CityId = city.Id, Name = title, Address = address,
                    Latitude = lat, Longitude = lon, BusinessReview = ReviewState.Accepted, MapReview = ReviewState.Accepted, OwnerAcceptance = ReviewState.Accepted };
                owners.Add(b.Id, owner.Id);
                db.Add(new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.BranchPayable, BranchId = b.Id });
                var category = new MenuCategory { Id = Guid.NewGuid(), BranchId = b.Id, Name = "نوشیدنی‌های نمونه" };
                var menuItem = new MenuItem { Id = Guid.NewGuid(), BranchId = b.Id, CategoryId = category.Id, Kind = MenuItemKind.Product,
                    Name = "قهوهٔ دمی", Ingredients = "قهوه و آب", PreparationMinutes = 10, IsActive = true };
                var variant = new MenuVariant { Id = Guid.NewGuid(), BranchId = b.Id, ItemId = menuItem.Id, SizeName = "معمولی", StockOnHand = 10 };
                db.AddRange(category, menuItem, variant, new MenuVariantPrice { Id = Guid.NewGuid(), VariantId = variant.Id,
                    PriceRial = 750_000, EffectiveFromUtc = clock.GetUtcNow().AddDays(-1) });
                var cs = new CommissionSchedule { Id = Guid.NewGuid(), BranchId = b.Id, Revision = 1, EffectiveFromUtc = clock.GetUtcNow().AddDays(-1) };
                db.AddRange(owner, biz, b, cs, new CommissionTier { Id = Guid.NewGuid(), ScheduleId = cs.Id, MinimumRialInclusive = 0, RateBasisPoints = 800 },
                    new SeatResource { Id = Guid.NewGuid(), BranchId = b.Id, Label = "میز دو نفره", Seats = 2,
                        OnlineSeats = 2, DefaultVisitMinutes = 55, CleanupMinutes = 5 },
                    new OperatingHours { Id = Guid.NewGuid(), BranchId = b.Id, Weekday = DayOfWeek.Monday,
                        OpensAt = new(8, 0), ClosesAt = new(23, 0) },
                    new BranchOffer { Id = Guid.NewGuid(), BranchId = b.Id, DraftedById = owner.Id, DiscountBasisPoints = discount,
                        FirstLocalDate = new(2026, 12, 14), LastLocalDate = new(2026, 12, 14), StartsAtLocal = new(8, 0),
                        EndsAtLocal = new(22, 0), QuotaPerWindow = 6, OwnerApproval = ReviewState.Accepted, ManagerApproval = ReviewState.Accepted });
            }
            await db.SaveChangesAsync(ct);

            // The original hosted worker selects exactly two accepted branches; verify persisted
            // identities and absence of preconfigured policies/leases before committing.
            var stored = await db.Branches.AsNoTracking()
                .Where(x => x.BusinessReview == ReviewState.Accepted && x.MapReview == ReviewState.Accepted &&
                            x.OwnerAcceptance == ReviewState.Accepted)
                .Select(x => x.Id).ToArrayAsync(ct);
            Need(stored.Length == 2 && stored.Distinct().Count() == 2 &&
                stored.All(x => owners.ContainsKey(x)) && await db.Branches.CountAsync(ct) == 2);
            Need(await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM v3.ModelOperationalBudgetPolicies").SingleAsync(ct) == 0);
            Need(await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM v3.ModelOperationalBudgetLeases").SingleAsync(ct) == 0);
            await tx.CommitAsync(ct);
            Console.WriteLine("SYNTHETIC_DEMO_SEED_ONLY=1; APPROVED_BRANCHES=2; MODEL_POLICIES=0; MODEL_LEASES=0; TESTS_RUN=0");
            return 0;
        }
        catch
        {
            // Never emit exception, connection string, credentials, SQL or records.
            Console.Error.WriteLine("SYNTHETIC_DEMO_SEED_HOLD");
            return 1;
        }
    }

    private static void Need(bool condition)
    {
        if (!condition) throw new InvalidOperationException("fixture-precondition");
    }

    private static async Task RequireMigrations(KafeDbContext db, string fixedSql, string[] expected, CancellationToken ct)
    {
        var ids = await db.Database.SqlQueryRaw<string>(fixedSql).ToArrayAsync(ct);
        Need(ids.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(expected, StringComparer.Ordinal));
    }

    private sealed class FixtureClock(DateTimeOffset start) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => start;
    }
    private static readonly string[] PersistenceMigrations =
    [
        "20261214050607_InitialV1",
        "20261214051641_ProtectJournalHistory",
        "20261214053251_AddCustomerOtpChallenges",
        "20261214053356_AddCustomerSessions",
        "20261214055732_AddOrderPrepaymentClearing",
        "20261214060114_AddWalletHoldRelease",
        "20261214070000_AddRescheduleHolds",
        "20261214073000_AddRescheduleFinancialQuotes",
        "20261214080000_AddRescheduleApplied",
        "20261214081500_AddSimulatedRescheduleGateway",
        "20261214082000_AddSettlementFundingEvidence",
        "20261214082500_AddNoShowTerms",
        "20261214082700_AddOrganizationMfa",
        "20261214083900_AddBranchEvidence",
        "20261214084500_AddOrganizationEnrollment",
        "20261214085200_AddPrivateEvidenceAssets",
        "20261214085400_AddLateTableRelease",
        "20261214105500_AddCustomerProfilesAndDeviceLabels",
        "20261214131800_AddSandboxCityOfferRules",
        "20261216131500_AddCafeOwnerEnrollmentDrafts",
        "20261220074500_AddBranchSuspension",
        "20261220080000_AddUi13Appearance",
        "20261220081000_AddUi13Readability",
        "20261220120400_AddUi13RequestedPalettes",
        "20261220123000_AddUi13AppearanceGeometry",
        "20261220124000_AddUi13AppearanceTypography",
        "20261220130500_AddUi13AppearanceEffects",
        "20261220132000_AddUi13AppearanceLoginIdentity",
        "20261220135000_AddUi13AppearanceLoginArt",
        "20261220140900_AddUi13AppearanceTabIcon",
        "20261220141700_AddUi13AppearanceColorOverrides",
        "20261220230000_AddUi13ManagerLayouts",
        "20261222000000_AddGlobalOfferFloorRevisions",
        "20261222010000_AddZeroDueCheckoutProofs",
        "20261222020000_AddCafeRegistrationConsents",
        "20261222030000_AddOwnerEnrollmentOtpBindings",
        "20261222040000_AddPendingOwnerPhoneProofs",
        "20261222050000_AddZeroDueOnsiteProofs",
        "20261223190000_AddUi13AppearanceComponentPresets",
    ];

    private static readonly string[] GrowthMigrations =
    [
        "20261214165741_InitialGrowthFlags",
        "20261214165927_RewardCreditsAndPolicies",
        "20261214165959_GuardRewardReferences",
        "20261214170139_ReferralAndMarketerRewards",
        "20261214170310_AdvertisingFestivalsAndCoupons",
        "20261214170431_RegionVenueMediaAndServices",
        "20261214170634_GrowthOperationsAndReporting",
        "20261214170657_GrowthReportingViews",
        "20261214174652_GiftAwardCorrections",
        "20261214175301_BranchClubMilestoneSettings",
        "20261214175426_DurableScheduledReportRuns",
        "20261214190500_CustomerBirthdayConsent",
        "20261214191000_SponsoredCheckoutSnapshots",
        "20261214191400_SponsoredSettlementSandbox",
        "20261214192200_SponsoredCancellationSandbox",
        "20261215000100_SupportRoutingPreview",
        "20261215001500_BackupPlanPreview",
        "20261215052000_MarketerPayoutPreview",
        "20261215062500_PreviewReportScheduleCities",
    ];

    private static readonly string[] RestaurantWebMigrations =
    [
        "20261215073000_RestaurantHallLayout",
        "20261215073300_RestaurantWaitlist",
        "20261215073700_RestaurantAnalyticsBudget",
        "20261215074100_RestaurantFinanceReporting",
        "20261215075000_WebConsentAndPublishedIntegrity",
        "20261215094400_SandboxModelBudgetReservations",
        "20261215094500_RestaurantQueuePolicy",
        "20261215095000_RestaurantQuietSlotEvidence",
        "20261215103500_CentralDirectReservationHolds",
        "20261215104400_CentralTicketOrders",
        "20261216113000_SandboxModelDispatchClaim",
        "20261216133000_ModelOperationalBudgetLedger",
        "20261216150000_OperationalModelRoutes",
    ];
}
