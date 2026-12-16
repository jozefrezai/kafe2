using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum RewardProgramKind { GlobalClub=1, BranchClub=2, Birthday=3, Referral=4, Marketer=5 }
public enum RewardFundingSource { Platform=1, Branch=2 }
public enum PointMovementKind { Earn=1, Spend=2, Correction=3, Expire=4 }
public enum GiftMovementKind { Use=1, Expire=2, Restore=3, Revoke=4 }

public sealed class RewardProgram
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public RewardProgramKind Kind { get; set; }
    public Guid? BranchId { get; set; }
    public bool Enabled { get; set; }
}
public sealed class RewardPolicyVersion
{
    public Guid Id { get; set; }
    public Guid ProgramId { get; set; }
    public int Revision { get; set; }
    public RewardFundingSource FundingSource { get; set; }
    public long? FixedAwardRial { get; set; }
    public int? AwardBasisPoints { get; set; }
    public long MinimumOrderRial { get; set; }
    public long? MaximumAwardRial { get; set; }
    public int? GiftLifetimeDays { get; set; }
    public DateTimeOffset EffectiveFromUtc { get; set; }
    public DateTimeOffset? EffectiveUntilUtc { get; set; }
}
public sealed class RewardPointMovement
{
    public Guid Id { get; set; }
    public Guid ProgramId { get; set; }
    public Guid PolicyId { get; set; }
    public Guid BeneficiaryId { get; set; }
    public Guid? PurchaseId { get; set; }
    public Guid? CorrectsId { get; set; }
    public string EventKey { get; set; } = "";
    public PointMovementKind Kind { get; set; }
    public long Points { get; set; }
    public DateTimeOffset RecordedUtc { get; set; }
}
public sealed class GiftCredit
{
    public Guid Id { get; set; }
    public Guid ProgramId { get; set; }
    public Guid PolicyId { get; set; }
    public Guid BeneficiaryId { get; set; }
    public Guid? PurchaseId { get; set; }
    public string EventKey { get; set; } = "";
    public RewardFundingSource FundingSource { get; set; }
    public long IssuedRial { get; set; }
    public long AvailableRial { get; set; }
    public DateTimeOffset IssuedUtc { get; set; }
    public DateTimeOffset? ExpiresUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
public sealed class GiftCreditMovement
{
    public Guid Id { get; set; }
    public Guid CreditId { get; set; }
    public Guid? PurchaseId { get; set; }
    public Guid? ReversesId { get; set; }
    public string EventKey { get; set; } = "";
    public GiftMovementKind Kind { get; set; }
    public long AmountRial { get; set; }
    public DateTimeOffset RecordedUtc { get; set; }
}
internal sealed class V1BranchReference { public Guid Id { get; set; } }
internal sealed class V1CustomerReference { public Guid Id { get; set; } }
internal sealed class V1PurchaseReference { public Guid Id { get; set; } }
internal static class RewardSchema
{
    internal static void Map(ModelBuilder b)
    {

        b.Entity<V1BranchReference>(e=>e.ToTable("Branches","dbo",table=>table.ExcludeFromMigrations()));
        b.Entity<V1CustomerReference>(e=>e.ToTable("AspNetUsers","dbo",table=>table.ExcludeFromMigrations()));
        b.Entity<V1PurchaseReference>(e=>e.ToTable("Purchases","dbo",table=>table.ExcludeFromMigrations()));

        b.Entity<RewardProgram>(e=>
        {
            e.ToTable("RewardPrograms",t=>t.HasCheckConstraint("CK_V2_RewardProgram_Scope",
                "([Kind]=2 AND [BranchId] IS NOT NULL) OR ([Kind] IN(1,3,4,5) AND [BranchId] IS NULL)"));
            e.HasKey(x=>x.Id);
            e.Property(x=>x.Code).HasMaxLength(56).IsUnicode(false).IsRequired();
            e.HasIndex(x=>x.Code).IsUnique();
            e.HasIndex(x=>new{x.Kind,x.BranchId});
            e.HasOne<V1BranchReference>().WithMany().HasForeignKey(x=>x.BranchId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<RewardPolicyVersion>(e=>
        {
            e.ToTable("RewardPolicyVersions",t=>
            {
                t.HasCheckConstraint("CK_V2_RewardPolicy_Limits","[Revision]>0 AND [MinimumOrderRial]>=0 AND [FundingSource] IN(1,2) AND ([MaximumAwardRial] IS NULL OR [MaximumAwardRial]>0) AND ([GiftLifetimeDays] IS NULL OR [GiftLifetimeDays] BETWEEN 1 AND 3650)");
                t.HasCheckConstraint("CK_V2_RewardPolicy_Mode","([FixedAwardRial] IS NOT NULL AND [FixedAwardRial]>0 AND [AwardBasisPoints] IS NULL) OR ([FixedAwardRial] IS NULL AND [AwardBasisPoints] IS NOT NULL AND [AwardBasisPoints] BETWEEN 1 AND 10000)");
                t.HasCheckConstraint("CK_V2_RewardPolicy_Dates","[EffectiveUntilUtc] IS NULL OR [EffectiveUntilUtc]>[EffectiveFromUtc]");
            });
            e.HasKey(x=>x.Id);
            e.HasAlternateKey(x=>new{x.Id,x.ProgramId});
            e.HasOne<RewardProgram>().WithMany().HasForeignKey(x=>x.ProgramId).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x=>new{x.ProgramId,x.Revision}).IsUnique();
            e.HasIndex(x=>x.ProgramId).IsUnique().HasFilter("[EffectiveUntilUtc] IS NULL").HasDatabaseName("UX_V2_RewardPolicy_Open");
        });
        b.Entity<RewardPointMovement>(e=>
        {
            e.ToTable("RewardPointMovements",t=>t.HasCheckConstraint("CK_V2_Points_Sign",
                "([Kind]=1 AND [Points]>0 AND [CorrectsId] IS NULL) OR ([Kind] IN(2,4) AND [Points]<0 AND [CorrectsId] IS NULL) OR ([Kind]=3 AND [Points]<>0 AND [CorrectsId] IS NOT NULL)"));
            e.HasKey(x=>x.Id);
            e.Property(x=>x.EventKey).HasMaxLength(130).IsUnicode(false).IsRequired();
            e.HasIndex(x=>new{x.ProgramId,x.EventKey,x.BeneficiaryId}).IsUnique();
            e.HasIndex(x=>new{x.ProgramId,x.BeneficiaryId,x.RecordedUtc});
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.BeneficiaryId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1PurchaseReference>().WithMany().HasForeignKey(x=>x.PurchaseId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<RewardPolicyVersion>().WithMany().HasForeignKey(x=>new{x.PolicyId,x.ProgramId}).HasPrincipalKey(x=>new{x.Id,x.ProgramId}).OnDelete(DeleteBehavior.NoAction);
            e.HasAlternateKey(x=>new{x.Id,x.ProgramId,x.BeneficiaryId});
            e.HasOne<RewardPointMovement>().WithMany().HasForeignKey(x=>new{x.CorrectsId,x.ProgramId,x.BeneficiaryId}).HasPrincipalKey(x=>new{x.Id,x.ProgramId,x.BeneficiaryId}).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<GiftCredit>(e=>
        {
            e.ToTable("GiftCredits",t=>
            {
                t.HasCheckConstraint("CK_V2_Gift_Balance","[IssuedRial]>0 AND [AvailableRial]>=0 AND [AvailableRial]<=[IssuedRial] AND [FundingSource] IN(1,2)");
                t.HasCheckConstraint("CK_V2_Gift_Dates","[ExpiresUtc] IS NULL OR [ExpiresUtc]>[IssuedUtc]");
            });
            e.HasKey(x=>x.Id);
            e.Property(x=>x.EventKey).HasMaxLength(130).IsUnicode(false).IsRequired();
            e.Property(x=>x.RowVersion).IsRowVersion();
            e.HasIndex(x=>new{x.ProgramId,x.EventKey,x.BeneficiaryId}).IsUnique();
            e.HasIndex(x=>new{x.BeneficiaryId,x.ExpiresUtc});
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.BeneficiaryId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1PurchaseReference>().WithMany().HasForeignKey(x=>x.PurchaseId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<RewardPolicyVersion>().WithMany().HasForeignKey(x=>new{x.PolicyId,x.ProgramId}).HasPrincipalKey(x=>new{x.Id,x.ProgramId}).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<GiftCreditMovement>(e=>
        {
            e.ToTable("GiftCreditMovements",t=>t.HasCheckConstraint("CK_V2_GiftMovement_Source",
                "[AmountRial]>0 AND (([Kind]=1 AND [PurchaseId] IS NOT NULL AND [ReversesId] IS NULL) OR ([Kind]=2 AND [PurchaseId] IS NULL AND [ReversesId] IS NULL) OR ([Kind]=3 AND [ReversesId] IS NOT NULL) OR ([Kind]=4 AND [PurchaseId] IS NOT NULL AND [ReversesId] IS NULL))"));
            e.HasKey(x=>x.Id);
            e.HasAlternateKey(x=>new{x.Id,x.CreditId});
            e.Property(x=>x.EventKey).HasMaxLength(130).IsUnicode(false).IsRequired();
            e.HasIndex(x=>new{x.CreditId,x.EventKey}).IsUnique();
            e.HasIndex(x=>x.ReversesId).IsUnique().HasFilter("[ReversesId] IS NOT NULL");
            e.HasOne<V1PurchaseReference>().WithMany().HasForeignKey(x=>x.PurchaseId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<GiftCredit>().WithMany().HasForeignKey(x=>x.CreditId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<GiftCreditMovement>().WithMany().HasForeignKey(x=>new{x.ReversesId,x.CreditId})
                .HasPrincipalKey(x=>new{x.Id,x.CreditId}).OnDelete(DeleteBehavior.NoAction);
        });
    }
}

