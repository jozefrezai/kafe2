using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum LocalAreaKind { District=1, Neighborhood=2, Zone=3 }
public enum VenueMediaKind { Photo=1, Video=2, Panorama=3 }
public enum VenueMediaReview { Pending=1, Approved=2, Rejected=3 }

public sealed class LocalArea
{
    public Guid Id { get; set; }
    public Guid CityId { get; set; }
    public Guid? ParentId { get; set; }
    public LocalAreaKind Kind { get; set; }
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string? BoundaryGeoJson { get; set; }
    public bool Enabled { get; set; }
}
public sealed class RegionalManagerScope
{
    public Guid ManagerId { get; set; }
    public Guid AreaId { get; set; }
    public DateTimeOffset GrantedUtc { get; set; }
    public DateTimeOffset? RevokedUtc { get; set; }
}
public sealed class BranchGeoProfile
{
    public Guid BranchId { get; set; }
    public Guid CityId { get; set; }
    public Guid? AreaId { get; set; }
    public string? ProfileSlug { get; set; }
    public string? PublicDescription { get; set; }
}
public sealed class VenueFacility
{
    public Guid Id { get; set; }
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
}
public sealed class BranchFacility
{
    public Guid BranchId { get; set; }
    public Guid FacilityId { get; set; }
    public string? PublicDetails { get; set; }
}
public sealed class BranchMediaAsset
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public VenueMediaKind Kind { get; set; }
    public VenueMediaReview Review { get; set; }
    public string StorageKey { get; set; } = "";
    public string? AlternativeText { get; set; }
    public int Position { get; set; }
    public int? DurationSeconds { get; set; }
    public Guid? ReviewedById { get; set; }
    public DateTimeOffset? ReviewedUtc { get; set; }
}
public sealed class OptionalVenueService
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
}
public sealed class OptionalServiceTerms
{
    public Guid Id { get; set; }
    public Guid ServiceId { get; set; }
    public int Revision { get; set; }
    public long PriceRial { get; set; }
    public int MinimumLeadMinutes { get; set; }
    public int CapacityPerWindow { get; set; }
    public DateTimeOffset EffectiveFromUtc { get; set; }
    public DateTimeOffset? EffectiveUntilUtc { get; set; }
}
public sealed class OptionalServiceSelection
{
    public Guid Id { get; set; }
    public Guid PurchaseId { get; set; }
    public Guid ServiceId { get; set; }
    public Guid TermsId { get; set; }
    public Guid CustomerId { get; set; }
    public Guid ConsentRequestId { get; set; }
    public int ConsentVersion { get; set; }
    public DateTimeOffset AcceptedUtc { get; set; }
    public DateTimeOffset StartsUtc { get; set; }
    public long UnitPriceRial { get; set; }
    public int Quantity { get; set; }
}
internal static class VenueExpansionSchema
{
    internal static void Map(ModelBuilder b)
    {
        b.Entity<LocalArea>(e=>
        {
            e.ToTable("LocalAreas",t=>t.HasCheckConstraint("CK_V2_Area_KindBoundary",
                "[Kind] BETWEEN 1 AND 3 AND ([ParentId] IS NULL OR [ParentId]<>[Id]) AND ([BoundaryGeoJson] IS NULL OR (LEN([BoundaryGeoJson])<=200000 AND ISJSON([BoundaryGeoJson])=1))"));
            e.HasKey(x=>x.Id);
            e.HasAlternateKey(x=>new{x.Id,x.CityId});
            e.Property(x=>x.Name).HasMaxLength(100).IsRequired();
            e.Property(x=>x.Slug).HasMaxLength(100).IsUnicode(false).IsRequired();
            e.HasIndex(x=>new{x.CityId,x.Slug}).IsUnique();
            e.HasOne<V1CityReference>().WithMany().HasForeignKey(x=>x.CityId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<LocalArea>().WithMany().HasForeignKey(x=>new{x.ParentId,x.CityId}).HasPrincipalKey(x=>new{x.Id,x.CityId}).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<RegionalManagerScope>(e=>
        {
            e.ToTable("RegionalManagerScopes",t=>t.HasCheckConstraint("CK_V2_RegionalGrant_Dates","[RevokedUtc] IS NULL OR [RevokedUtc]>=[GrantedUtc]"));
            e.HasKey(x=>new{x.ManagerId,x.AreaId});
            e.HasIndex(x=>x.AreaId);
            e.HasOne<LocalArea>().WithMany().HasForeignKey(x=>x.AreaId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.ManagerId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<BranchGeoProfile>(e=>
        {
            e.ToTable("BranchGeoProfiles");
            e.HasKey(x=>x.BranchId);
            e.Property(x=>x.ProfileSlug).HasMaxLength(110).IsUnicode(false);
            e.Property(x=>x.PublicDescription).HasMaxLength(3000);
            e.HasIndex(x=>new{x.CityId,x.ProfileSlug}).IsUnique().HasFilter("[ProfileSlug] IS NOT NULL");
            e.HasOne<V1BranchReference>().WithMany().HasForeignKey(x=>x.BranchId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CityReference>().WithMany().HasForeignKey(x=>x.CityId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<LocalArea>().WithMany().HasForeignKey(x=>new{x.AreaId,x.CityId}).HasPrincipalKey(x=>new{x.Id,x.CityId}).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<VenueFacility>(e=>
        {
            e.ToTable("VenueFacilities");
            e.HasKey(x=>x.Id);
            e.Property(x=>x.Key).HasMaxLength(64).IsUnicode(false).IsRequired();
            e.Property(x=>x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x=>x.Key).IsUnique();
        });
        b.Entity<BranchFacility>(e=>
        {
            e.ToTable("BranchFacilities");
            e.HasKey(x=>new{x.BranchId,x.FacilityId});
            e.Property(x=>x.PublicDetails).HasMaxLength(300);
            e.HasIndex(x=>new{x.FacilityId,x.BranchId});
            e.HasOne<V1BranchReference>().WithMany().HasForeignKey(x=>x.BranchId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<VenueFacility>().WithMany().HasForeignKey(x=>x.FacilityId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<BranchMediaAsset>(e=>
        {
            e.ToTable("BranchMediaAssets",t=>
            {
                t.HasCheckConstraint("CK_V2_BranchMedia_Type","[Position]>=0 AND (([Kind]=2 AND [DurationSeconds] IS NOT NULL AND [DurationSeconds] BETWEEN 1 AND 3600) OR ([Kind] IN(1,3) AND [DurationSeconds] IS NULL))");
                t.HasCheckConstraint("CK_V2_BranchMedia_Review","([Review]=1 AND [ReviewedById] IS NULL AND [ReviewedUtc] IS NULL) OR ([Review] IN(2,3) AND [ReviewedById] IS NOT NULL AND [ReviewedUtc] IS NOT NULL)");
            });
            e.HasKey(x=>x.Id);
            e.Property(x=>x.StorageKey).HasMaxLength(120).IsUnicode(false).IsRequired();
            e.Property(x=>x.AlternativeText).HasMaxLength(240);
            e.HasIndex(x=>x.StorageKey).IsUnique();
            e.HasIndex(x=>new{x.BranchId,x.Review,x.Position});
            e.HasOne<V1BranchReference>().WithMany().HasForeignKey(x=>x.BranchId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.ReviewedById).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<OptionalVenueService>(e=>
        {
            e.ToTable("OptionalVenueServices");
            e.HasKey(x=>x.Id);
            e.Property(x=>x.Code).HasMaxLength(60).IsUnicode(false).IsRequired();
            e.Property(x=>x.Name).HasMaxLength(150).IsRequired();
            e.HasIndex(x=>new{x.BranchId,x.Code}).IsUnique();
            e.HasOne<V1BranchReference>().WithMany().HasForeignKey(x=>x.BranchId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<OptionalServiceTerms>(e=>
        {
            e.ToTable("OptionalServiceTerms",t=>t.HasCheckConstraint("CK_V2_ServiceTerms_Cost",
                "[Revision]>0 AND [PriceRial]>=0 AND [MinimumLeadMinutes]>=0 AND [CapacityPerWindow]>0 AND ([EffectiveUntilUtc] IS NULL OR [EffectiveUntilUtc]>[EffectiveFromUtc])"));
            e.HasKey(x=>x.Id);
            e.HasAlternateKey(x=>new{x.Id,x.ServiceId});
            e.HasIndex(x=>new{x.ServiceId,x.Revision}).IsUnique();
            e.HasIndex(x=>x.ServiceId).IsUnique().HasFilter("[EffectiveUntilUtc] IS NULL").HasDatabaseName("UX_V2_ServiceTerms_Open");
            e.HasOne<OptionalVenueService>().WithMany().HasForeignKey(x=>x.ServiceId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<OptionalServiceSelection>(e=>
        {
            e.ToTable("OptionalServiceSelections",t=>t.HasCheckConstraint("CK_V2_ServiceSelection_Consent",
                "[ConsentVersion]>0 AND [UnitPriceRial]>=0 AND [Quantity]>0 AND [StartsUtc]>=[AcceptedUtc] AND [ConsentRequestId]<>'00000000-0000-0000-0000-000000000000'"));
            e.HasKey(x=>x.Id);
            e.HasIndex(x=>new{x.PurchaseId,x.ConsentRequestId,x.ServiceId}).IsUnique();
            e.HasIndex(x=>new{x.ServiceId,x.StartsUtc});
            e.HasOne<OptionalServiceTerms>().WithMany().HasForeignKey(x=>new{x.TermsId,x.ServiceId}).HasPrincipalKey(x=>new{x.Id,x.ServiceId}).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1PurchaseReference>().WithMany().HasForeignKey(x=>x.PurchaseId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.CustomerId).OnDelete(DeleteBehavior.NoAction);
        });
    }
}

