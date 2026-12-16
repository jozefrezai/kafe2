using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

internal static class CatalogModel
{
    public static void Configure(ModelBuilder m)
    {
        m.Entity<MenuCategory>(b =>
        {
            b.ToTable("MenuCategories");
            b.HasAlternateKey(x => new { x.BranchId, x.Id });
            b.Property(x => x.Name).HasMaxLength(120);
            b.HasIndex(x => new { x.BranchId, x.Name }).IsUnique();
            b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<MenuItem>(b =>
        {
            b.ToTable("MenuItems", t => t.HasCheckConstraint("CK_MenuItem_KindAndPrep", "[Kind] IN (1, 2, 3) AND [PreparationMinutes] >= 0"));
            b.HasAlternateKey(x => new { x.BranchId, x.Id });
            b.Property(x => x.Name).HasMaxLength(180);
            b.Property(x => x.Ingredients).HasMaxLength(1500);
            b.Property(x => x.PublicImageKey).HasMaxLength(256);
            b.HasOne<MenuCategory>().WithMany().HasForeignKey(x => new { x.BranchId, x.CategoryId })
                .HasPrincipalKey(x => new { x.BranchId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<MenuVariant>(b =>
        {
            b.ToTable("MenuVariants", t => t.HasCheckConstraint("CK_MenuVariant_Stock", "[StockOnHand] IS NULL OR [StockOnHand] >= 0"));
            b.Property(x => x.Version).IsRowVersion();
            b.Property(x => x.SizeName).HasMaxLength(80);
            b.HasAlternateKey(x => new { x.BranchId, x.Id });
            b.HasIndex(x => new { x.ItemId, x.SizeName }).IsUnique();
            b.HasOne<MenuItem>().WithMany().HasForeignKey(x => new { x.BranchId, x.ItemId })
                .HasPrincipalKey(x => new { x.BranchId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<MenuVariantPrice>(b =>
        {
            b.ToTable("MenuVariantPrices", t =>
            {
                t.HasCheckConstraint("CK_MenuVariantPrice_Window", "[EffectiveUntilUtc] IS NULL OR [EffectiveFromUtc] < [EffectiveUntilUtc]");
                t.HasCheckConstraint("CK_MenuVariantPrice_Rial", "[PriceRial] >= 0");
            });
            b.HasIndex(x => new { x.VariantId, x.EffectiveFromUtc }).IsUnique();
            b.HasIndex(x => x.VariantId).IsUnique().HasFilter("[EffectiveUntilUtc] IS NULL");
            b.HasOne<MenuVariant>().WithMany().HasForeignKey(x => x.VariantId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<MenuAddOn>(b =>
        {
            b.ToTable("MenuAddOns", t => t.HasCheckConstraint("CK_MenuAddOn_Rial", "[PriceRial] >= 0"));
            b.Property(x => x.Name).HasMaxLength(120);
            b.HasIndex(x => new { x.ItemId, x.Name }).IsUnique();
            b.HasOne<MenuItem>().WithMany().HasForeignKey(x => new { x.BranchId, x.ItemId })
                .HasPrincipalKey(x => new { x.BranchId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<MenuBundlePart>(b =>
        {
            b.ToTable("MenuBundleParts", t => t.HasCheckConstraint("CK_MenuBundlePart_Quantity", "[Quantity] > 0"));
            b.HasKey(x => new { x.BundleItemId, x.VariantId });
            b.HasOne<MenuItem>().WithMany().HasForeignKey(x => new { x.BranchId, x.BundleItemId })
                .HasPrincipalKey(x => new { x.BranchId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<MenuVariant>().WithMany().HasForeignKey(x => new { x.BranchId, x.VariantId })
                .HasPrincipalKey(x => new { x.BranchId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<MenuServingWindow>(b =>
        {
            b.ToTable("MenuServingWindows", t => t.HasCheckConstraint("CK_MenuServingWindow_LocalTime", "[Weekday] BETWEEN 0 AND 6 AND [FromLocal] <> [UntilLocal]"));
            b.HasIndex(x => new { x.ItemId, x.Weekday, x.FromLocal }).IsUnique();
            b.HasOne<MenuItem>().WithMany().HasForeignKey(x => new { x.BranchId, x.ItemId })
                .HasPrincipalKey(x => new { x.BranchId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<BranchOffer>(b =>
        {
            b.ToTable("BranchOffers", t =>
            {
                t.HasCheckConstraint("CK_BranchOffer_Window", "[FirstLocalDate] <= [LastLocalDate] AND [StartsAtLocal] <> [EndsAtLocal]");
                t.HasCheckConstraint("CK_BranchOffer_Rate", "[DiscountBasisPoints] BETWEEN 1 AND 10000 AND [QuotaPerWindow] > 0");
                t.HasCheckConstraint("CK_BranchOffer_Review", "[OwnerApproval] BETWEEN 0 AND 3 AND [ManagerApproval] BETWEEN 0 AND 3 AND ([ManagerApproval] <> 1 OR [OwnerApproval] = 1)");
            });
            b.Property(x => x.Version).IsRowVersion();
            b.HasIndex(x => new { x.BranchId, x.FirstLocalDate, x.LastLocalDate });
            b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<KafeUser>().WithMany().HasForeignKey(x => x.DraftedById).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<CommissionSchedule>(b =>
        {
            b.ToTable("CommissionSchedules", t => t.HasCheckConstraint("CK_CommissionSchedule_Revision", "[Revision] > 0 AND ([EffectiveUntilUtc] IS NULL OR [EffectiveFromUtc] < [EffectiveUntilUtc])"));
            b.HasIndex(x => new { x.BranchId, x.Revision }).IsUnique();
            b.HasIndex(x => new { x.BranchId, x.EffectiveFromUtc }).IsUnique();
            b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<CommissionTier>(b =>
        {
            b.ToTable("CommissionTiers", t => t.HasCheckConstraint("CK_CommissionTier_RateAndRange", "[RateBasisPoints] BETWEEN 0 AND 10000 AND [MinimumRialInclusive] >= 0 AND ([MaximumRialInclusive] IS NULL OR [MaximumRialInclusive] >= [MinimumRialInclusive])"));
            b.HasIndex(x => new { x.ScheduleId, x.MinimumRialInclusive }).IsUnique();
            b.HasIndex(x => x.ScheduleId).HasFilter("[MaximumRialInclusive] IS NULL").IsUnique();
            b.HasOne<CommissionSchedule>().WithMany().HasForeignKey(x => x.ScheduleId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
