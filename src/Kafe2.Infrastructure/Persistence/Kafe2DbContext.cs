using Kafe2.Domain.Availability;
using Kafe2.Domain.Business;
using Kafe2.Domain.Catalog;
using Kafe2.Domain.Common;
using Kafe2.Domain.Finance;
using Kafe2.Domain.Identity;
using Kafe2.Domain.Operations;
using Kafe2.Domain.Orders;
using Kafe2.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kafe2.Infrastructure.Persistence;

public sealed class Kafe2DbContext(DbContextOptions<Kafe2DbContext> options)
    : IdentityDbContext<ApplicationUser, ApplicationRole, Guid>(options)
{
    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserPermissionScope> UserPermissionScopes => Set<UserPermissionScope>();
    public DbSet<MarketerAssignment> MarketerAssignments => Set<MarketerAssignment>();
    public DbSet<City> Cities => Set<City>();
    public DbSet<Neighborhood> Neighborhoods => Set<Neighborhood>();
    public DbSet<Business> Businesses => Set<Business>();
    public DbSet<BusinessOwner> BusinessOwners => Set<BusinessOwner>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<BranchApproval> BranchApprovals => Set<BranchApproval>();
    public DbSet<OpeningHour> OpeningHours => Set<OpeningHour>();
    public DbSet<BranchClosure> BranchClosures => Set<BranchClosure>();
    public DbSet<DiningTable> DiningTables => Set<DiningTable>();
    public DbSet<CapacityPolicy> CapacityPolicies => Set<CapacityPolicy>();
    public DbSet<OccupancyBlock> OccupancyBlocks => Set<OccupancyBlock>();
    public DbSet<OnlineCapacitySlot> OnlineCapacitySlots => Set<OnlineCapacitySlot>();
    public DbSet<Menu> Menus => Set<Menu>();
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();
    public DbSet<MenuPriceVersion> MenuPriceVersions => Set<MenuPriceVersion>();
    public DbSet<Offer> Offers => Set<Offer>();
    public DbSet<CommissionSchedule> CommissionSchedules => Set<CommissionSchedule>();
    public DbSet<CommissionTier> CommissionTiers => Set<CommissionTier>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<ReservationHold> ReservationHolds => Set<ReservationHold>();
    public DbSet<ReservationTermsSnapshot> ReservationTermsSnapshots => Set<ReservationTermsSnapshot>();
    public DbSet<ReservationTransfer> ReservationTransfers => Set<ReservationTransfer>();
    public DbSet<AttendanceRecord> AttendanceRecords => Set<AttendanceRecord>();
    public DbSet<CafeOrder> CafeOrders => Set<CafeOrder>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();
    public DbSet<OrderIncrease> OrderIncreases => Set<OrderIncrease>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<InvoiceDispute> InvoiceDisputes => Set<InvoiceDispute>();
    public DbSet<RefundRequest> RefundRequests => Set<RefundRequest>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<WalletAccount> WalletAccounts => Set<WalletAccount>();
    public DbSet<WalletTransaction> WalletTransactions => Set<WalletTransaction>();
    public DbSet<WalletHold> WalletHolds => Set<WalletHold>();
    public DbSet<FinancialAccount> FinancialAccounts => Set<FinancialAccount>();
    public DbSet<LedgerDocument> LedgerDocuments => Set<LedgerDocument>();
    public DbSet<LedgerLine> LedgerLines => Set<LedgerLine>();
    public DbSet<SettlementRequest> SettlementRequests => Set<SettlementRequest>();
    public DbSet<Rating> Ratings => Set<Rating>();
    public DbSet<RatingPrivateNote> RatingPrivateNotes => Set<RatingPrivateNote>();
    public DbSet<SupportTicket> SupportTickets => Set<SupportTicket>();
    public DbSet<SupportMessage> SupportMessages => Set<SupportMessage>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes()
                     .Where(entityType => typeof(Entity).IsAssignableFrom(entityType.ClrType)))
        {
            var entity = modelBuilder.Entity(entityType.ClrType);
            entity.HasKey(nameof(Entity.Id));
            entity.Property(nameof(Entity.Id)).ValueGeneratedNever();
            entity.Property(nameof(Entity.CreatedUtc)).IsRequired();
            entity.Property(nameof(Entity.RowVersion)).IsRowVersion();
        }

        ConfigureIdentityAndAccess(modelBuilder);
        ConfigureBusinessAndAvailability(modelBuilder);
        ConfigureCatalog(modelBuilder);
        ConfigureOrders(modelBuilder);
        ConfigureFinance(modelBuilder);
        ConfigureOperations(modelBuilder);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnsureUtcOffsets();
        StampUpdates();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnsureUtcOffsets();
        StampUpdates();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnsureUtcOffsets()
    {
        foreach (var entry in ChangeTracker.Entries().Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            foreach (var property in entry.Properties.Where(property => property.Metadata.ClrType == typeof(DateTimeOffset)))
            {
                if (property.CurrentValue is DateTimeOffset value && value.Offset != TimeSpan.Zero)
                {
                    throw new InvalidOperationException($"زمان {entry.Metadata.ClrType.Name}.{property.Metadata.Name} باید UTC باشد.");
                }
            }
        }
    }

    private void StampUpdates()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in ChangeTracker.Entries<Entity>().Where(entry => entry.State == EntityState.Modified))
        {
            entry.Entity.UpdatedUtc = now;
        }
    }

    private static void ConfigureIdentityAndAccess(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ApplicationUser>().Property(user => user.RowVersion).IsRowVersion();
        modelBuilder.Entity<UserProfile>().HasIndex(profile => profile.UserId).IsUnique();
        modelBuilder.Entity<UserProfile>().Property(profile => profile.DisplayName).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<UserProfile>().HasOne<ApplicationUser>().WithOne().HasForeignKey<UserProfile>(profile => profile.UserId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Permission>().Property(permission => permission.Key).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<Permission>().Property(permission => permission.Description).HasMaxLength(400).IsRequired();
        modelBuilder.Entity<Permission>().HasIndex(permission => permission.Key).IsUnique();

        modelBuilder.Entity<RolePermission>().HasIndex(x => new { x.RoleId, x.PermissionId }).IsUnique();
        modelBuilder.Entity<RolePermission>().HasOne<ApplicationRole>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<RolePermission>().HasOne<Permission>().WithMany().HasForeignKey(x => x.PermissionId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<UserPermissionScope>().HasIndex(x => new { x.UserId, x.PermissionId, x.ScopeType, x.ScopeId }).IsUnique();
        modelBuilder.Entity<UserPermissionScope>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<UserPermissionScope>().HasOne<Permission>().WithMany().HasForeignKey(x => x.PermissionId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<UserPermissionScope>().ToTable(table => table.HasCheckConstraint("CK_UserPermissionScopes_Scope", "([ScopeType] = 1 AND [ScopeId] IS NULL) OR ([ScopeType] <> 1 AND [ScopeId] IS NOT NULL)"));

        modelBuilder.Entity<MarketerAssignment>().HasIndex(x => new { x.MarketerUserId, x.BranchId }).IsUnique().HasFilter("[RevokedUtc] IS NULL");
        modelBuilder.Entity<MarketerAssignment>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.MarketerUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<MarketerAssignment>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AssignedByUserId).OnDelete(DeleteBehavior.Restrict);
    }

    private static void ConfigureBusinessAndAvailability(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<City>().Property(x => x.Name).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<City>().Property(x => x.TimeZoneId).HasMaxLength(100).IsRequired();
        modelBuilder.Entity<City>().HasIndex(x => x.Name).IsUnique();
        modelBuilder.Entity<Neighborhood>().Property(x => x.Name).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<Neighborhood>().HasIndex(x => new { x.CityId, x.Name }).IsUnique();
        modelBuilder.Entity<Neighborhood>().HasOne<City>().WithMany().HasForeignKey(x => x.CityId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Business>().Property(x => x.Name).HasMaxLength(180).IsRequired();
        modelBuilder.Entity<Business>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BusinessOwner>().HasIndex(x => new { x.BusinessId, x.OwnerUserId }).IsUnique();
        modelBuilder.Entity<BusinessOwner>().HasIndex(x => x.BusinessId).IsUnique().HasFilter("[IsPrimary] = 1 AND [RevokedUtc] IS NULL");
        modelBuilder.Entity<BusinessOwner>().HasOne<Business>().WithMany().HasForeignKey(x => x.BusinessId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BusinessOwner>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Branch>().Property(x => x.Name).HasMaxLength(160).IsRequired();
        modelBuilder.Entity<Branch>().Property(x => x.Address).HasMaxLength(500).IsRequired();
        modelBuilder.Entity<Branch>().Property(x => x.PostalCode).HasMaxLength(20).IsRequired();
        modelBuilder.Entity<Branch>().Property(x => x.TimeZoneId).HasMaxLength(100).IsRequired();
        modelBuilder.Entity<Branch>().Property(x => x.Latitude).HasPrecision(9, 6);
        modelBuilder.Entity<Branch>().Property(x => x.Longitude).HasPrecision(9, 6);
        modelBuilder.Entity<Branch>().HasIndex(x => new { x.BusinessId, x.Name }).IsUnique();
        modelBuilder.Entity<Branch>().HasIndex(x => new { x.CityId, x.Status });
        modelBuilder.Entity<Branch>().HasOne<Business>().WithMany().HasForeignKey(x => x.BusinessId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Branch>().HasOne<City>().WithMany().HasForeignKey(x => x.CityId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Branch>().HasOne<Neighborhood>().WithMany().HasForeignKey(x => x.NeighborhoodId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Branch>().ToTable(table =>
        {
            table.HasCheckConstraint("CK_Branches_Latitude", "[Latitude] >= -90 AND [Latitude] <= 90");
            table.HasCheckConstraint("CK_Branches_Longitude", "[Longitude] >= -180 AND [Longitude] <= 180");
        });

        modelBuilder.Entity<BranchApproval>().Property(x => x.ReviewNote).HasMaxLength(1000);
        modelBuilder.Entity<BranchApproval>().HasIndex(x => new { x.BranchId, x.CreatedUtc });
        modelBuilder.Entity<BranchApproval>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BranchApproval>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ReviewedByUserId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<OpeningHour>().HasIndex(x => new { x.BranchId, x.DayOfWeek }).IsUnique();
        modelBuilder.Entity<OpeningHour>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BranchClosure>().Property(x => x.Reason).HasMaxLength(300).IsRequired();
        modelBuilder.Entity<BranchClosure>().HasIndex(x => new { x.BranchId, x.StartsOnLocal, x.EndsOnLocal });
        modelBuilder.Entity<BranchClosure>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BranchClosure>().ToTable(table => table.HasCheckConstraint("CK_BranchClosures_DateRange", "[EndsOnLocal] >= [StartsOnLocal]"));

        modelBuilder.Entity<DiningTable>().Property(x => x.Label).HasMaxLength(40).IsRequired();
        modelBuilder.Entity<DiningTable>().HasIndex(x => new { x.BranchId, x.Label }).IsUnique();
        modelBuilder.Entity<DiningTable>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<DiningTable>().ToTable(table => table.HasCheckConstraint("CK_DiningTables_Seats", "[Seats] > 0"));

        modelBuilder.Entity<CapacityPolicy>().HasIndex(x => x.BranchId).IsUnique();
        modelBuilder.Entity<CapacityPolicy>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CapacityPolicy>().ToTable(table => table.HasCheckConstraint("CK_CapacityPolicies_Ranges", "[OnlineCapacityPercent] BETWEEN 0 AND 100 AND [DefaultDurationMinutes] > 0 AND [PreparationBufferMinutes] >= 0 AND [MaxActiveHoldsPerCustomer] > 0"));

        modelBuilder.Entity<OccupancyBlock>().HasIndex(x => new { x.BranchId, x.StartsUtc, x.EndsUtc });
        modelBuilder.Entity<OccupancyBlock>().HasIndex(x => new { x.DiningTableId, x.StartsUtc, x.EndsUtc });
        modelBuilder.Entity<OccupancyBlock>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<OccupancyBlock>().HasOne<DiningTable>().WithMany().HasForeignKey(x => x.DiningTableId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<OccupancyBlock>().HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<OccupancyBlock>().ToTable(table => table.HasCheckConstraint("CK_OccupancyBlocks_TimeRange", "[EndsUtc] > [StartsUtc]"));

        modelBuilder.Entity<OnlineCapacitySlot>().HasIndex(x => new { x.BranchId, x.StartsUtc }).IsUnique();
        modelBuilder.Entity<OnlineCapacitySlot>().HasIndex(x => new { x.BranchId, x.StartsUtc, x.EndsUtc });
        modelBuilder.Entity<OnlineCapacitySlot>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<OnlineCapacitySlot>().ToTable(table => table.HasCheckConstraint("CK_OnlineCapacitySlots_Counts", "[EndsUtc] > [StartsUtc] AND [Capacity] >= 0 AND [HeldCount] >= 0 AND [ReservedCount] >= 0 AND [HeldCount] + [ReservedCount] <= [Capacity]"));
    }

    private static void ConfigureCatalog(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Menu>().Property(x => x.Name).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<Menu>().HasIndex(x => new { x.BranchId, x.Name }).IsUnique();
        modelBuilder.Entity<Menu>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<MenuItem>().Property(x => x.Name).HasMaxLength(180).IsRequired();
        modelBuilder.Entity<MenuItem>().Property(x => x.Description).HasMaxLength(1200);
        modelBuilder.Entity<MenuItem>().Property(x => x.CategoryName).HasMaxLength(100);
        modelBuilder.Entity<MenuItem>().HasIndex(x => new { x.MenuId, x.IsAvailable });
        modelBuilder.Entity<MenuItem>().HasOne<Menu>().WithMany().HasForeignKey(x => x.MenuId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<MenuPriceVersion>().HasIndex(x => new { x.MenuItemId, x.EffectiveFromUtc }).IsUnique();
        modelBuilder.Entity<MenuPriceVersion>().HasOne<MenuItem>().WithMany().HasForeignKey(x => x.MenuItemId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<MenuPriceVersion>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ChangedByUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<MenuPriceVersion>().ToTable(table => table.HasCheckConstraint("CK_MenuPriceVersions_Values", "[PriceRial] >= 0 AND ([EffectiveToUtc] IS NULL OR [EffectiveToUtc] > [EffectiveFromUtc])"));

        modelBuilder.Entity<Offer>().Property(x => x.Title).HasMaxLength(180).IsRequired();
        modelBuilder.Entity<Offer>().HasIndex(x => new { x.BranchId, x.StartsUtc, x.EndsUtc, x.Status });
        modelBuilder.Entity<Offer>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Offer>().ToTable(table => table.HasCheckConstraint("CK_Offers_Values", "[DiscountRateBasisPoints] BETWEEN 1000 AND 10000 AND ([MinimumPurchaseBeforeDiscountRial] IS NULL OR [MinimumPurchaseBeforeDiscountRial] >= 0) AND [OnlineCapacity] >= 0 AND [EndsUtc] > [StartsUtc] AND [Version] > 0"));

        modelBuilder.Entity<CommissionSchedule>().Property(x => x.Name).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<CommissionSchedule>().HasIndex(x => new { x.BranchId, x.EffectiveFromUtc }).IsUnique();
        modelBuilder.Entity<CommissionSchedule>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CommissionSchedule>().ToTable(table => table.HasCheckConstraint("CK_CommissionSchedules_TimeRange", "[EffectiveToUtc] IS NULL OR [EffectiveToUtc] > [EffectiveFromUtc]"));
        modelBuilder.Entity<CommissionTier>().HasIndex(x => new { x.CommissionScheduleId, x.MinimumAmountRial }).IsUnique();
        modelBuilder.Entity<CommissionTier>().HasOne<CommissionSchedule>().WithMany().HasForeignKey(x => x.CommissionScheduleId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CommissionTier>().ToTable(table => table.HasCheckConstraint("CK_CommissionTiers_Values", "[MinimumAmountRial] >= 0 AND ([MaximumAmountRial] IS NULL OR [MaximumAmountRial] > [MinimumAmountRial]) AND [RateBasisPoints] BETWEEN 0 AND 10000"));
    }

    private static void ConfigureOrders(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Reservation>().HasIndex(x => new { x.BranchId, x.StartsUtc, x.EndsUtc });
        modelBuilder.Entity<Reservation>().HasIndex(x => new { x.CustomerUserId, x.StartsUtc, x.Status });
        modelBuilder.Entity<Reservation>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Reservation>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CustomerUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Reservation>().HasOne<Offer>().WithMany().HasForeignKey(x => x.OfferId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Reservation>().HasOne<DiningTable>().WithMany().HasForeignKey(x => x.DiningTableId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Reservation>().ToTable(table => table.HasCheckConstraint("CK_Reservations_Values", "[EndsUtc] > [StartsUtc] AND [GuestCount] > 0 AND [PriceBeforeDiscountRial] >= 0 AND [DiscountRial] >= 0 AND [AmountDueRial] >= 0 AND [OfferVersion] > 0"));

        modelBuilder.Entity<ReservationHold>().Property(x => x.IdempotencyKey).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<ReservationHold>().HasIndex(x => new { x.CustomerUserId, x.IdempotencyKey }).IsUnique();
        modelBuilder.Entity<ReservationHold>().HasIndex(x => new { x.BranchId, x.StartsUtc, x.EndsUtc, x.Status });
        modelBuilder.Entity<ReservationHold>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ReservationHold>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CustomerUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ReservationHold>().HasOne<DiningTable>().WithMany().HasForeignKey(x => x.DiningTableId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ReservationHold>().HasOne<OnlineCapacitySlot>().WithMany().HasForeignKey(x => x.OnlineCapacitySlotId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ReservationHold>().ToTable(table => table.HasCheckConstraint("CK_ReservationHolds_TimeRange", "[EndsUtc] > [StartsUtc] AND [ExpiresUtc] > [CreatedUtc]"));

        modelBuilder.Entity<ReservationTermsSnapshot>().Property(x => x.TermsText).HasMaxLength(4000).IsRequired();
        modelBuilder.Entity<ReservationTermsSnapshot>().HasIndex(x => new { x.ReservationId, x.Version }).IsUnique();
        modelBuilder.Entity<ReservationTermsSnapshot>().HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ReservationTermsSnapshot>().ToTable(table => table.HasCheckConstraint("CK_ReservationTerms_Version", "[Version] > 0 AND [CancellationRefundPercentBasisPoints] BETWEEN 0 AND 10000"));

        modelBuilder.Entity<ReservationTransfer>().Property(x => x.AcceptanceTokenHash).HasMaxLength(256).IsRequired();
        modelBuilder.Entity<ReservationTransfer>().HasIndex(x => x.AcceptanceTokenHash).IsUnique();
        modelBuilder.Entity<ReservationTransfer>().HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ReservationTransfer>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.FromCustomerUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ReservationTransfer>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ToCustomerUserId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<AttendanceRecord>().HasIndex(x => x.ReservationId).IsUnique();
        modelBuilder.Entity<AttendanceRecord>().Property(x => x.QrTokenHash).HasMaxLength(256).IsRequired();
        modelBuilder.Entity<AttendanceRecord>().Property(x => x.SixDigitCodeHash).HasMaxLength(256).IsRequired();
        modelBuilder.Entity<AttendanceRecord>().HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AttendanceRecord>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RecordedByUserId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<CafeOrder>().HasIndex(x => x.ReservationId).IsUnique();
        modelBuilder.Entity<CafeOrder>().HasIndex(x => new { x.BranchId, x.CreatedUtc });
        modelBuilder.Entity<CafeOrder>().HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CafeOrder>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CafeOrder>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CustomerUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CafeOrder>().ToTable(table => table.HasCheckConstraint("CK_CafeOrders_Amounts", "[InitialAmountRial] >= 0 AND [IncreaseAmountRial] >= 0 AND [AmountPaidRial] >= 0"));

        modelBuilder.Entity<OrderLine>().Property(x => x.DescriptionSnapshot).HasMaxLength(500).IsRequired();
        modelBuilder.Entity<OrderLine>().HasOne<CafeOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<OrderLine>().ToTable(table => table.HasCheckConstraint("CK_OrderLines_Values", "[UnitPriceRial] >= 0 AND [Quantity] > 0 AND [DiscountRateBasisPoints] BETWEEN 0 AND 10000"));
        modelBuilder.Entity<OrderIncrease>().HasIndex(x => new { x.OrderId, x.CreatedUtc });
        modelBuilder.Entity<OrderIncrease>().HasOne<CafeOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<OrderIncrease>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RequestedByCustomerUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<OrderIncrease>().ToTable(table => table.HasCheckConstraint("CK_OrderIncreases_Values", "[AmountRial] > 0 AND [CommissionRateBasisPointsSnapshot] BETWEEN 0 AND 10000"));

        modelBuilder.Entity<Invoice>().HasIndex(x => new { x.OrderId, x.Version }).IsUnique();
        modelBuilder.Entity<Invoice>().HasIndex(x => new { x.Status, x.CustomerResponseDeadlineUtc });
        modelBuilder.Entity<Invoice>().HasOne<CafeOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Invoice>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Invoice>().ToTable(table => table.HasCheckConstraint("CK_Invoices_Values", "[Version] > 0 AND [TotalAmountRial] >= 0"));
        modelBuilder.Entity<InvoiceLine>().Property(x => x.Description).HasMaxLength(500).IsRequired();
        modelBuilder.Entity<InvoiceLine>().HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<InvoiceLine>().ToTable(table => table.HasCheckConstraint("CK_InvoiceLines_Values", "[Quantity] > 0 AND [AmountRial] >= 0"));

        modelBuilder.Entity<InvoiceDispute>().Property(x => x.Reason).HasMaxLength(2000).IsRequired();
        modelBuilder.Entity<InvoiceDispute>().Property(x => x.Status).HasMaxLength(32).IsRequired();
        modelBuilder.Entity<InvoiceDispute>().HasIndex(x => new { x.InvoiceId, x.Status });
        modelBuilder.Entity<InvoiceDispute>().HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<InvoiceDispute>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CustomerUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<InvoiceDispute>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ResolvedByUserId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<RefundRequest>().Property(x => x.Reason).HasMaxLength(1200).IsRequired();
        modelBuilder.Entity<RefundRequest>().Property(x => x.Status).HasMaxLength(32).IsRequired();
        modelBuilder.Entity<RefundRequest>().Property(x => x.IdempotencyKey).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<RefundRequest>().HasIndex(x => x.IdempotencyKey).IsUnique();
        modelBuilder.Entity<RefundRequest>().HasOne<CafeOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<RefundRequest>().HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<RefundRequest>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<RefundRequest>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.DecidedByUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<RefundRequest>().ToTable(table => table.HasCheckConstraint("CK_RefundRequests_Amount", "[AmountRial] > 0"));
    }

    private static void ConfigureFinance(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Payment>().Property(x => x.Provider).HasMaxLength(80).IsRequired();
        modelBuilder.Entity<Payment>().Property(x => x.ExternalTransactionId).HasMaxLength(180);
        modelBuilder.Entity<Payment>().Property(x => x.IdempotencyKey).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<Payment>().HasIndex(x => new { x.Provider, x.ExternalTransactionId }).IsUnique().HasFilter("[ExternalTransactionId] IS NOT NULL");
        modelBuilder.Entity<Payment>().HasIndex(x => new { x.Provider, x.IdempotencyKey }).IsUnique();
        modelBuilder.Entity<Payment>().HasIndex(x => new { x.OrderId, x.Status });
        modelBuilder.Entity<Payment>().HasOne<CafeOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Payment>().ToTable(table => table.HasCheckConstraint("CK_Payments_Amount", "[AmountRial] > 0"));

        modelBuilder.Entity<PaymentAllocation>().HasIndex(x => new { x.PaymentId, x.Source, x.WalletTransactionId }).IsUnique();
        modelBuilder.Entity<PaymentAllocation>().HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PaymentAllocation>().HasOne<WalletTransaction>().WithMany().HasForeignKey(x => x.WalletTransactionId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PaymentAllocation>().ToTable(table => table.HasCheckConstraint("CK_PaymentAllocations_Amount", "[AmountRial] > 0"));

        modelBuilder.Entity<WalletAccount>().HasIndex(x => x.CustomerUserId).IsUnique();
        modelBuilder.Entity<WalletAccount>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CustomerUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<WalletAccount>().ToTable(table => table.HasCheckConstraint("CK_WalletAccounts_NonNegative", "[AvailableBalanceRial] >= 0 AND [HeldBalanceRial] >= 0"));

        modelBuilder.Entity<WalletTransaction>().Property(x => x.TransactionType).HasMaxLength(40).IsRequired();
        modelBuilder.Entity<WalletTransaction>().Property(x => x.ReferenceType).HasMaxLength(80).IsRequired();
        modelBuilder.Entity<WalletTransaction>().HasIndex(x => new { x.WalletAccountId, x.ReferenceType, x.ReferenceId, x.TransactionType }).IsUnique();
        modelBuilder.Entity<WalletTransaction>().HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.WalletAccountId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<WalletTransaction>().HasOne<LedgerDocument>().WithMany().HasForeignKey(x => x.LedgerDocumentId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<WalletTransaction>().ToTable(table => table.HasCheckConstraint("CK_WalletTransactions_Amount", "[AmountRial] > 0"));

        modelBuilder.Entity<WalletHold>().HasIndex(x => x.ReservationHoldId).IsUnique();
        modelBuilder.Entity<WalletHold>().HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.WalletAccountId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<WalletHold>().HasOne<ReservationHold>().WithMany().HasForeignKey(x => x.ReservationHoldId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<WalletHold>().ToTable(table => table.HasCheckConstraint("CK_WalletHolds_Amount", "[AmountRial] > 0"));

        modelBuilder.Entity<FinancialAccount>().Property(x => x.AccountCode).HasMaxLength(80).IsRequired();
        modelBuilder.Entity<FinancialAccount>().Property(x => x.Name).HasMaxLength(160).IsRequired();
        modelBuilder.Entity<FinancialAccount>().HasIndex(x => x.AccountCode).IsUnique();
        modelBuilder.Entity<FinancialAccount>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<FinancialAccount>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<LedgerDocument>().Property(x => x.DocumentType).HasMaxLength(60).IsRequired();
        modelBuilder.Entity<LedgerDocument>().Property(x => x.CommercialReferenceType).HasMaxLength(80).IsRequired();
        modelBuilder.Entity<LedgerDocument>().HasIndex(x => new { x.DocumentType, x.CommercialReferenceType, x.CommercialReferenceId }).IsUnique();
        modelBuilder.Entity<LedgerDocument>().HasOne<LedgerDocument>().WithMany().HasForeignKey(x => x.CorrectsDocumentId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<LedgerLine>().HasIndex(x => new { x.LedgerDocumentId, x.FinancialAccountId, x.Side });
        modelBuilder.Entity<LedgerLine>().HasOne<LedgerDocument>().WithMany().HasForeignKey(x => x.LedgerDocumentId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<LedgerLine>().HasOne<FinancialAccount>().WithMany().HasForeignKey(x => x.FinancialAccountId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<LedgerLine>().ToTable(table => table.HasCheckConstraint("CK_LedgerLines_Amount", "[AmountRial] > 0"));

        modelBuilder.Entity<SettlementRequest>().Property(x => x.ReferenceId).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<SettlementRequest>().Property(x => x.ProviderTransferId).HasMaxLength(180);
        modelBuilder.Entity<SettlementRequest>().HasIndex(x => x.ReferenceId).IsUnique();
        modelBuilder.Entity<SettlementRequest>().HasIndex(x => x.LedgerDocumentId).IsUnique();
        modelBuilder.Entity<SettlementRequest>().HasIndex(x => x.ProviderTransferId).IsUnique().HasFilter("[ProviderTransferId] IS NOT NULL");
        modelBuilder.Entity<SettlementRequest>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<SettlementRequest>().HasOne<LedgerDocument>().WithMany().HasForeignKey(x => x.LedgerDocumentId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<SettlementRequest>().ToTable(table => table.HasCheckConstraint("CK_SettlementRequests_Amount", "[AmountRial] > 0"));
    }

    private static void ConfigureOperations(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Rating>().HasIndex(x => new { x.AttendanceRecordId, x.CustomerUserId }).IsUnique();
        modelBuilder.Entity<Rating>().Property(x => x.PublicComment).HasMaxLength(1200);
        modelBuilder.Entity<Rating>().HasOne<AttendanceRecord>().WithMany().HasForeignKey(x => x.AttendanceRecordId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Rating>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CustomerUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Rating>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Rating>().ToTable(table => table.HasCheckConstraint("CK_Ratings_Score", "[Score] BETWEEN 1 AND 5"));

        modelBuilder.Entity<RatingPrivateNote>().Property(x => x.Note).HasMaxLength(3000).IsRequired();
        modelBuilder.Entity<RatingPrivateNote>().HasOne<Rating>().WithMany().HasForeignKey(x => x.RatingId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<RatingPrivateNote>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<SupportTicket>().Property(x => x.Subject).HasMaxLength(240).IsRequired();
        modelBuilder.Entity<SupportTicket>().Property(x => x.Status).HasMaxLength(32).IsRequired();
        modelBuilder.Entity<SupportTicket>().HasIndex(x => new { x.CreatedByUserId, x.CreatedUtc });
        modelBuilder.Entity<SupportTicket>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<SupportTicket>().HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<SupportTicket>().HasOne<CafeOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<SupportMessage>().Property(x => x.Body).HasMaxLength(5000).IsRequired();
        modelBuilder.Entity<SupportMessage>().HasIndex(x => new { x.TicketId, x.CreatedUtc });
        modelBuilder.Entity<SupportMessage>().HasOne<SupportTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<SupportMessage>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.SenderUserId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Notification>().Property(x => x.Type).HasMaxLength(80).IsRequired();
        modelBuilder.Entity<Notification>().Property(x => x.Title).HasMaxLength(180).IsRequired();
        modelBuilder.Entity<Notification>().Property(x => x.Body).HasMaxLength(2000).IsRequired();
        modelBuilder.Entity<Notification>().HasIndex(x => new { x.RecipientUserId, x.ReadUtc, x.CreatedUtc });
        modelBuilder.Entity<Notification>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RecipientUserId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<SystemSetting>().Property(x => x.Key).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<SystemSetting>().Property(x => x.Value).HasMaxLength(4000).IsRequired();
        modelBuilder.Entity<SystemSetting>().Property(x => x.EnvironmentName).HasMaxLength(32).IsRequired();
        modelBuilder.Entity<SystemSetting>().HasIndex(x => new { x.EnvironmentName, x.Key }).IsUnique();
        modelBuilder.Entity<SystemSetting>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<AuditLog>().Property(x => x.Action).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<AuditLog>().Property(x => x.EntityType).HasMaxLength(120).IsRequired();
        modelBuilder.Entity<AuditLog>().Property(x => x.MetadataJson).HasMaxLength(4000);
        modelBuilder.Entity<AuditLog>().HasIndex(x => new { x.EntityType, x.EntityId, x.CreatedUtc });
        modelBuilder.Entity<AuditLog>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<OutboxMessage>().Property(x => x.MessageType).HasMaxLength(160).IsRequired();
        modelBuilder.Entity<OutboxMessage>().Property(x => x.IdempotencyKey).HasMaxLength(160).IsRequired();
        modelBuilder.Entity<OutboxMessage>().Property(x => x.PayloadJson).HasMaxLength(8000).IsRequired();
        modelBuilder.Entity<OutboxMessage>().HasIndex(x => x.IdempotencyKey).IsUnique();
        modelBuilder.Entity<OutboxMessage>().HasIndex(x => new { x.ProcessedUtc, x.CreatedUtc });
        modelBuilder.Entity<OutboxMessage>().ToTable(table => table.HasCheckConstraint("CK_OutboxMessages_Attempts", "[AttemptCount] >= 0"));
    }
}
