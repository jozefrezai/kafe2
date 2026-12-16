using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed class KafeUser : IdentityUser<Guid> { }

public sealed class KafeDbContext(DbContextOptions<KafeDbContext> options)
    : IdentityDbContext<KafeUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<City> Cities => Set<City>();
    public DbSet<Business> Businesses => Set<Business>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<SeatResource> SeatResources => Set<SeatResource>();
    public DbSet<Booking> Bookings => Set<Booking>();

    protected override void OnModelCreating(ModelBuilder m)
    {
        base.OnModelCreating(m);
        CatalogModel.Configure(m);
        OrderFinanceModel.Configure(m);
        OperationsModel.Configure(m);

        m.Entity<City>(b =>
        {
            b.ToTable("Cities");
            b.Property(x => x.Name).HasMaxLength(120);
            b.Property(x => x.TimeZoneId).HasMaxLength(100);
        });
        m.Entity<Business>(b =>
        {
            b.ToTable("Businesses", t => t.HasCheckConstraint("CK_Business_Type", "[Type] IN (1, 2)"));
            b.Property(x => x.PublicName).HasMaxLength(200);
            b.HasOne<KafeUser>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<KafeUser>().WithMany().HasForeignKey(x => x.RecruitedById).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<Branch>(b =>
        {
            b.ToTable("Branches", t =>
            {
                t.HasCheckConstraint("CK_Branch_Coordinates",
                    "([Latitude] IS NULL AND [Longitude] IS NULL) OR ([Latitude] IS NOT NULL AND [Longitude] IS NOT NULL AND [Latitude] BETWEEN -90 AND 90 AND [Longitude] BETWEEN -180 AND 180)");
                t.HasCheckConstraint("CK_Branch_Reviews", "[BusinessReview] BETWEEN 0 AND 3 AND [OwnerAcceptance] BETWEEN 0 AND 3 AND [MapReview] BETWEEN 0 AND 3");
                t.HasCheckConstraint("CK_Branch_ApprovedMap", "[MapReview] <> 1 OR [Latitude] IS NOT NULL");
            });
            b.Property(x => x.Name).HasMaxLength(160);
            b.Property(x => x.Address).HasMaxLength(600);
            b.Property(x => x.Latitude).HasPrecision(9, 6);
            b.Property(x => x.Longitude).HasPrecision(9, 6);
            b.HasOne<Business>().WithMany().HasForeignKey(x => x.BusinessId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<City>().WithMany().HasForeignKey(x => x.CityId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<BranchVerification>(b =>
        {
            b.ToTable("BranchVerifications");
            b.HasKey(x => x.BranchId);
            b.Property(x => x.OwnerLegalName).HasMaxLength(200);
            b.Property(x => x.PostalCode).HasMaxLength(16);
            b.Property(x => x.NationalIdCiphertext).HasMaxLength(512);
            b.Property(x => x.IbanCiphertext).HasMaxLength(512);
            b.Property(x => x.VenueImageKey).HasMaxLength(256);
            b.HasOne<Branch>().WithOne().HasForeignKey<BranchVerification>(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<Permission>(b =>
        {
            b.ToTable("Permissions");
            b.HasKey(x => x.Key);
            b.Property(x => x.Key).HasMaxLength(96);
        });
        m.Entity<RolePermission>(b =>
        {
            b.ToTable("RolePermissions");
            b.HasKey(x => new { x.RoleId, x.PermissionKey });
            b.HasOne<IdentityRole<Guid>>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Permission>().WithMany().HasForeignKey(x => x.PermissionKey).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<ScopedRoleAssignment>(b =>
        {
            b.ToTable("ScopedRoleAssignments", t => t.HasCheckConstraint("CK_RoleAssignment_Scope", "[BranchId] IS NULL OR [CityId] IS NULL"));
            b.HasIndex(x => new { x.UserId, x.RoleId }).IsUnique().HasFilter("[BranchId] IS NULL AND [CityId] IS NULL");
            b.HasIndex(x => new { x.UserId, x.RoleId, x.BranchId }).IsUnique().HasFilter("[BranchId] IS NOT NULL");
            b.HasIndex(x => new { x.UserId, x.RoleId, x.CityId }).IsUnique().HasFilter("[CityId] IS NOT NULL");
            b.HasOne<KafeUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<IdentityRole<Guid>>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<City>().WithMany().HasForeignKey(x => x.CityId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<SeatResource>(b =>
        {
            b.ToTable("SeatResources", t =>
            {
                t.HasCheckConstraint("CK_SeatResource_Capacity", "[Seats] > 0 AND [OnlineSeats] BETWEEN 0 AND [Seats]");
                t.HasCheckConstraint("CK_SeatResource_Policy", "[DefaultVisitMinutes] > 0 AND [CleanupMinutes] >= 0 AND [MinimumRial] >= 0 AND [MinimumKind] BETWEEN 0 AND 2 AND ([MinimumKind] <> 0 OR [MinimumRial] = 0)");
            });
            b.Property(x => x.Label).HasMaxLength(80);
            b.HasAlternateKey(x => new { x.BranchId, x.Id });
            b.HasIndex(x => new { x.BranchId, x.Label }).IsUnique();
            b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<OperatingHours>(b =>
        {
            b.ToTable("OperatingHours", t => t.HasCheckConstraint("CK_OperatingHours_Day", "[Weekday] BETWEEN 0 AND 6 AND [OpensAt] <> [ClosesAt]"));
            b.HasIndex(x => new { x.BranchId, x.Weekday, x.OpensAt }).IsUnique();
            b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<BranchClosure>(b =>
        {
            b.ToTable("BranchClosures", t => t.HasCheckConstraint("CK_BranchClosure_Window", "[StartsUtc] < [EndsUtc]"));
            b.HasIndex(x => new { x.BranchId, x.SeatResourceId, x.StartsUtc });
            b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<SeatResource>().WithMany().HasForeignKey(x => new { x.BranchId, x.SeatResourceId })
                .HasPrincipalKey(x => new { x.BranchId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<SeatOccupancy>(b =>
        {
            b.ToTable("SeatOccupancies", t => t.HasCheckConstraint("CK_SeatOccupancy_Window", "[StartsUtc] < [EndsUtc] AND [Kind] IN (1, 2)"));
            b.HasIndex(x => new { x.BranchId, x.SeatResourceId, x.StartsUtc, x.EndsUtc });
            b.HasOne<SeatResource>().WithMany().HasForeignKey(x => new { x.BranchId, x.SeatResourceId })
                .HasPrincipalKey(x => new { x.BranchId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<Booking>(b =>
        {
            b.ToTable("Bookings", t =>
            {
                t.HasCheckConstraint("CK_Booking_Window", "[StartsUtc] < [VisitEndsUtc] AND [VisitEndsUtc] <= [BlocksUntilUtc]");
                t.HasCheckConstraint("CK_Booking_PartyAndHold", "[PartySize] > 0 AND [State] BETWEEN 1 AND 7 AND ([State] <> 1 OR [HoldExpiresUtc] IS NOT NULL)");
            });
            b.HasIndex(x => new { x.BranchId, x.SeatResourceId, x.StartsUtc, x.BlocksUntilUtc });
            b.HasIndex(x => x.CustomerId).IsUnique().HasFilter("[State] = 1");
            b.HasOne<KafeUser>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<SeatResource>().WithMany().HasForeignKey(x => new { x.BranchId, x.SeatResourceId })
                .HasPrincipalKey(x => new { x.BranchId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.Version).IsRowVersion();
        });
        m.Entity<BookingExtension>(b =>
        {
            b.ToTable("BookingExtensions");
            b.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<KafeUser>().WithMany().HasForeignKey(x => x.DecidedById).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<BookingTransfer>(b =>
        {
            b.ToTable("BookingTransfers");
            b.Property(x => x.RecipientLookupHash).HasMaxLength(128);
            b.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<KafeUser>().WithMany().HasForeignKey(x => x.RequestedById).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<KafeUser>().WithMany().HasForeignKey(x => x.RecipientId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<EntryCredential>(b =>
        {
            b.ToTable("EntryCredentials", t => t.HasCheckConstraint("CK_EntryCredential_Kind", "[Kind] IN (1, 2)"));
            b.Property(x => x.SecretDigest).HasMaxLength(128);
            b.HasIndex(x => new { x.BookingId, x.Kind }).IsUnique().HasFilter("[InvalidatedUtc] IS NULL");
            b.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}



