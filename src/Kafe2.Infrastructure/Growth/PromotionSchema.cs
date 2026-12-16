using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum AdvertisingBilling { Scheduled=1, Click=2, ImpressionsPerThousand=3, Purchase=4 }
public enum AdvertisingValidation { Pending=1, Valid=2, Invalid=3 }
public enum FestivalJoinState { Requested=1, Approved=2, Rejected=3, Withdrawn=4 }
public enum CouponReservationState { Held=1, Used=2, Released=3 }

internal sealed class V1CityReference { public Guid Id { get; set; } }
public sealed class AdvertisingPlacement
{
    public Guid Id { get; set; }
    public Guid CityId { get; set; }
    public string Code { get; set; } = "";
    public bool Enabled { get; set; }
}
public sealed class AdvertisingTariff
{
    public Guid Id { get; set; }
    public Guid PlacementId { get; set; }
    public AdvertisingBilling Billing { get; set; }
    public int Revision { get; set; }
    public long UnitPriceRial { get; set; }
    public int AttributionMinutes { get; set; }
    public DateTimeOffset EffectiveFromUtc { get; set; }
    public DateTimeOffset? EffectiveUntilUtc { get; set; }
}
public sealed class AdvertisingFlight
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public Guid TariffId { get; set; }
    public DateTimeOffset StartsUtc { get; set; }
    public DateTimeOffset EndsUtc { get; set; }
    public long BudgetRial { get; set; }
    public long SpentRial { get; set; }
    public bool Enabled { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
public sealed class AdvertisingEvent
{
    public Guid Id { get; set; }
    public Guid FlightId { get; set; }
    public Guid? PurchaseId { get; set; }
    public string EventKey { get; set; } = "";
    public AdvertisingValidation Validation { get; set; }
    public string? ValidationReason { get; set; }
    public long BillableRial { get; set; }
    public DateTimeOffset SeenUtc { get; set; }
}
public sealed class FestivalCampaign
{
    public Guid Id { get; set; }
    public Guid CityId { get; set; }
    public string Slug { get; set; } = "";
    public DateTimeOffset StartsUtc { get; set; }
    public DateTimeOffset EndsUtc { get; set; }
    public long MinimumOrderRial { get; set; }
    public int CommissionReductionBasisPoints { get; set; }
    public long BudgetRial { get; set; }
    public long UsedRial { get; set; }
    public bool Enabled { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
public sealed class FestivalMembership
{
    public Guid FestivalId { get; set; }
    public Guid BranchId { get; set; }
    public FestivalJoinState Status { get; set; }
    public DateTimeOffset RequestedUtc { get; set; }
    public DateTimeOffset? DecidedUtc { get; set; }
    public Guid? DecidedById { get; set; }
}
public sealed class CouponCampaign
{
    public Guid Id { get; set; }
    public Guid CityId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? FestivalId { get; set; }
    public string Code { get; set; } = "";
    public DateTimeOffset StartsUtc { get; set; }
    public DateTimeOffset EndsUtc { get; set; }
    public long? FixedDiscountRial { get; set; }
    public int? DiscountBasisPoints { get; set; }
    public int PlatformFundingBasisPoints { get; set; }
    public int BranchFundingBasisPoints { get; set; }
    public long MinimumOrderRial { get; set; }
    public int TotalLimit { get; set; }
    public int PerCustomerLimit { get; set; }
    public int ReservedCount { get; set; }
    public int UsedCount { get; set; }
    public long BudgetRial { get; set; }
    public long HeldBudgetRial { get; set; }
    public long SpentRial { get; set; }
    public bool Stackable { get; set; }
    public bool FirstPurchaseOnly { get; set; }
    public bool Enabled { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
public sealed class CouponReservation
{
    public Guid Id { get; set; }
    public Guid CouponId { get; set; }
    public Guid CustomerId { get; set; }
    public Guid? PurchaseId { get; set; }
    public Guid RequestId { get; set; }
    public CouponReservationState State { get; set; }
    public long DiscountRial { get; set; }
    public long PlatformFundingRial { get; set; }
    public long BranchFundingRial { get; set; }
    public DateTimeOffset HeldUtc { get; set; }
    public DateTimeOffset ExpiresUtc { get; set; }
    public DateTimeOffset? CompletedUtc { get; set; }
}
internal static class PromotionSchema
{
    internal static void Map(ModelBuilder b)
    {
        b.Entity<V1CityReference>().ToTable("Cities","dbo",table=>table.ExcludeFromMigrations());
        b.Entity<AdvertisingPlacement>(e=>
        {
            e.ToTable("AdvertisingPlacements");
            e.HasKey(x=>x.Id);
            e.Property(x=>x.Code).HasMaxLength(56).IsUnicode(false).IsRequired();
            e.HasIndex(x=>new{x.CityId,x.Code}).IsUnique();
            e.HasOne<V1CityReference>().WithMany().HasForeignKey(x=>x.CityId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<AdvertisingTariff>(e=>
        {
            e.ToTable("AdvertisingTariffs",t=>t.HasCheckConstraint("CK_V2_AdTariff_Terms",
                "[Revision]>0 AND [Billing] BETWEEN 1 AND 4 AND [UnitPriceRial]>0 AND [AttributionMinutes]>0 AND ([EffectiveUntilUtc] IS NULL OR [EffectiveUntilUtc]>[EffectiveFromUtc])"));
            e.HasKey(x=>x.Id);
            e.HasIndex(x=>new{x.PlacementId,x.Billing,x.Revision}).IsUnique();
            e.HasIndex(x=>new{x.PlacementId,x.Billing}).IsUnique().HasFilter("[EffectiveUntilUtc] IS NULL").HasDatabaseName("UX_V2_AdTariff_Open");
            e.HasOne<AdvertisingPlacement>().WithMany().HasForeignKey(x=>x.PlacementId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<AdvertisingFlight>(e=>
        {
            e.ToTable("AdvertisingFlights",t=>t.HasCheckConstraint("CK_V2_AdFlight_Budget",
                "[EndsUtc]>[StartsUtc] AND [BudgetRial]>0 AND [SpentRial]>=0 AND [SpentRial]<=[BudgetRial]"));
            e.HasKey(x=>x.Id);
            e.Property(x=>x.RowVersion).IsRowVersion();
            e.HasIndex(x=>new{x.BranchId,x.StartsUtc,x.EndsUtc});
            e.HasOne<V1BranchReference>().WithMany().HasForeignKey(x=>x.BranchId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<AdvertisingTariff>().WithMany().HasForeignKey(x=>x.TariffId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<AdvertisingEvent>(e=>
        {
            e.ToTable("AdvertisingEvents",t=>t.HasCheckConstraint("CK_V2_AdEvent_Validation",
                "[Validation] BETWEEN 1 AND 3 AND [BillableRial]>=0 AND ([Validation]=2 OR [BillableRial]=0) AND ([Validation]<>3 OR [ValidationReason] IS NOT NULL)"));
            e.HasKey(x=>x.Id);
            e.Property(x=>x.EventKey).HasMaxLength(130).IsUnicode(false).IsRequired();
            e.Property(x=>x.ValidationReason).HasMaxLength(120).IsUnicode(false);
            e.HasIndex(x=>new{x.FlightId,x.EventKey}).IsUnique();
            e.HasIndex(x=>new{x.FlightId,x.SeenUtc,x.Validation});
            e.HasOne<AdvertisingFlight>().WithMany().HasForeignKey(x=>x.FlightId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1PurchaseReference>().WithMany().HasForeignKey(x=>x.PurchaseId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<FestivalCampaign>(e=>
        {
            e.ToTable("FestivalCampaigns",t=>t.HasCheckConstraint("CK_V2_Festival_Terms",
                "[EndsUtc]>[StartsUtc] AND [MinimumOrderRial]>=0 AND [CommissionReductionBasisPoints] BETWEEN 0 AND 10000 AND [BudgetRial]>=0 AND [UsedRial]>=0 AND [UsedRial]<=[BudgetRial]"));
            e.HasKey(x=>x.Id);
            e.HasAlternateKey(x=>new{x.Id,x.CityId});
            e.Property(x=>x.Slug).HasMaxLength(100).IsUnicode(false).IsRequired();
            e.Property(x=>x.RowVersion).IsRowVersion();
            e.HasIndex(x=>new{x.CityId,x.Slug}).IsUnique();
            e.HasIndex(x=>new{x.CityId,x.StartsUtc,x.EndsUtc});
            e.HasOne<V1CityReference>().WithMany().HasForeignKey(x=>x.CityId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<FestivalMembership>(e=>
        {
            e.ToTable("FestivalMemberships",t=>t.HasCheckConstraint("CK_V2_FestivalMembership_Decision",
                "([Status]=1 AND [DecidedUtc] IS NULL AND [DecidedById] IS NULL) OR ([Status] BETWEEN 2 AND 4 AND [DecidedUtc] IS NOT NULL AND [DecidedById] IS NOT NULL AND [DecidedUtc]>=[RequestedUtc])"));
            e.HasKey(x=>new{x.FestivalId,x.BranchId});
            e.HasOne<FestivalCampaign>().WithMany().HasForeignKey(x=>x.FestivalId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1BranchReference>().WithMany().HasForeignKey(x=>x.BranchId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.DecidedById).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<CouponCampaign>(e=>
        {
            e.ToTable("CouponCampaigns",t=>
            {
                t.HasCheckConstraint("CK_V2_Coupon_Mode","([FixedDiscountRial] IS NOT NULL AND [FixedDiscountRial]>0 AND [DiscountBasisPoints] IS NULL) OR ([FixedDiscountRial] IS NULL AND [DiscountBasisPoints] IS NOT NULL AND [DiscountBasisPoints] BETWEEN 1 AND 10000)");
                t.HasCheckConstraint("CK_V2_Coupon_Capacity","[EndsUtc]>[StartsUtc] AND [MinimumOrderRial]>=0 AND [TotalLimit]>0 AND [PerCustomerLimit] BETWEEN 1 AND [TotalLimit] AND [ReservedCount]>=0 AND [UsedCount]>=0 AND CONVERT(bigint,[ReservedCount])+[UsedCount]<=[TotalLimit]");
                t.HasCheckConstraint("CK_V2_Coupon_Budget","[BudgetRial]>0 AND [HeldBudgetRial]>=0 AND [SpentRial]>=0 AND CONVERT(decimal(38,0),[HeldBudgetRial])+[SpentRial]<=[BudgetRial] AND [PlatformFundingBasisPoints] BETWEEN 0 AND 10000 AND [BranchFundingBasisPoints] BETWEEN 0 AND 10000 AND [PlatformFundingBasisPoints]+[BranchFundingBasisPoints]=10000");
            });
            e.HasKey(x=>x.Id);
            e.Property(x=>x.Code).HasMaxLength(32).IsUnicode(false).IsRequired();
            e.Property(x=>x.RowVersion).IsRowVersion();
            e.HasIndex(x=>new{x.CityId,x.Code}).IsUnique();
            e.HasIndex(x=>new{x.CityId,x.StartsUtc,x.EndsUtc});
            e.HasOne<FestivalCampaign>().WithMany().HasForeignKey(x=>new{x.FestivalId,x.CityId}).HasPrincipalKey(x=>new{x.Id,x.CityId}).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CityReference>().WithMany().HasForeignKey(x=>x.CityId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1BranchReference>().WithMany().HasForeignKey(x=>x.BranchId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<CouponReservation>(e=>
        {
            e.ToTable("CouponReservations",t=>
            {
                t.HasCheckConstraint("CK_V2_CouponReservation_Funding","[DiscountRial]>0 AND [PlatformFundingRial]>=0 AND [BranchFundingRial]>=0 AND CONVERT(decimal(38,0),[PlatformFundingRial])+[BranchFundingRial]=[DiscountRial]");
                t.HasCheckConstraint("CK_V2_CouponReservation_State",
                    "[ExpiresUtc]>[HeldUtc] AND (([State]=1 AND [CompletedUtc] IS NULL) OR ([State] IN(2,3) AND [CompletedUtc] IS NOT NULL AND [CompletedUtc]>=[HeldUtc])) AND ([State]<>2 OR [PurchaseId] IS NOT NULL)");
            });
            e.HasKey(x=>x.Id);
            e.HasIndex(x=>new{x.CouponId,x.RequestId}).IsUnique();
            e.HasIndex(x=>new{x.CouponId,x.PurchaseId}).IsUnique().HasFilter("[PurchaseId] IS NOT NULL AND [State] IN(1,2)");
            e.HasIndex(x=>new{x.CouponId,x.CustomerId,x.State,x.ExpiresUtc});
            e.HasOne<CouponCampaign>().WithMany().HasForeignKey(x=>x.CouponId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.CustomerId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1PurchaseReference>().WithMany().HasForeignKey(x=>x.PurchaseId).OnDelete(DeleteBehavior.NoAction);
        });
    }
}

