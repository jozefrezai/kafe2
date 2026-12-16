using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum ReferralChannel { Code=1, Link=2, Qr=3 }
public enum MarketerAwardKind { FirstSale=1, CommissionShare=2, RecruitedCustomer=3 }

public sealed class ReferralCode
{
    public Guid Id { get; set; }
    public Guid ProgramId { get; set; }
    public Guid ReferrerId { get; set; }
    public string Code { get; set; } = "";
    public string LinkTokenDigest { get; set; } = "";
    public string? QrTokenDigest { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? ExpiresUtc { get; set; }
    public DateTimeOffset? RevokedUtc { get; set; }
}
public sealed class ReferralAttribution
{
    public Guid Id { get; set; }
    public Guid ProgramId { get; set; }
    public Guid CodeId { get; set; }
    public Guid ReferrerId { get; set; }
    public Guid RecipientId { get; set; }
    public ReferralChannel Channel { get; set; }
    public DateTimeOffset AttributedUtc { get; set; }
    public Guid? FirstQualifyingPurchaseId { get; set; }
    public DateTimeOffset? QualifiedUtc { get; set; }
}
public sealed class MarketerRewardPeriod
{
    public Guid Id { get; set; }
    public Guid ProgramId { get; set; }
    public Guid BranchId { get; set; }
    public Guid MarketerId { get; set; }
    public int Revision { get; set; }
    public long FirstSaleAwardRial { get; set; }
    public int CommissionShareBasisPoints { get; set; }
    public DateTimeOffset EffectiveFromUtc { get; set; }
    public DateTimeOffset EffectiveUntilUtc { get; set; }
}
public sealed class MarketerRewardEvent
{
    public Guid Id { get; set; }
    public Guid ProgramId { get; set; }
    public Guid PeriodId { get; set; }
    public Guid BeneficiaryId { get; set; }
    public Guid PurchaseId { get; set; }
    public string EventKey { get; set; } = "";
    public MarketerAwardKind AwardKind { get; set; }
    public long GrantedRial { get; set; }
    public DateTimeOffset RecordedUtc { get; set; }
}

internal static class ReferralSchema
{
    internal static void Map(ModelBuilder b)
    {
        b.Entity<ReferralCode>(e=>
        {
            e.ToTable("ReferralCodes",t=>
            {
                t.HasCheckConstraint("CK_V2_ReferralCode_Dates",
                    "([ExpiresUtc] IS NULL OR [ExpiresUtc]>[CreatedUtc]) AND ([RevokedUtc] IS NULL OR [RevokedUtc]>=[CreatedUtc])");
                t.HasCheckConstraint("CK_V2_ReferralCode_Secrets",
                    "LEN([Code]) BETWEEN 6 AND 32 AND LEN([LinkTokenDigest])=64 AND ([QrTokenDigest] IS NULL OR LEN([QrTokenDigest])=64)");
            });
            e.HasKey(x=>x.Id);
            e.HasAlternateKey(x=>new{x.Id,x.ProgramId,x.ReferrerId});
            e.Property(x=>x.Code).HasMaxLength(32).IsUnicode(false).IsRequired();
            e.Property(x=>x.LinkTokenDigest).HasMaxLength(64).IsUnicode(false).IsRequired();
            e.Property(x=>x.QrTokenDigest).HasMaxLength(64).IsUnicode(false);
            e.HasIndex(x=>x.Code).IsUnique();
            e.HasIndex(x=>x.LinkTokenDigest).IsUnique();
            e.HasIndex(x=>x.QrTokenDigest).IsUnique().HasFilter("[QrTokenDigest] IS NOT NULL");
            e.HasOne<RewardProgram>().WithMany().HasForeignKey(x=>x.ProgramId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.ReferrerId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<ReferralAttribution>(e=>
        {
            e.ToTable("ReferralAttributions",t=>
            {
                t.HasCheckConstraint("CK_V2_ReferralAttribution_People","[ReferrerId]<>[RecipientId] AND [Channel] BETWEEN 1 AND 3");
                t.HasCheckConstraint("CK_V2_ReferralAttribution_Qualified",
                    "([FirstQualifyingPurchaseId] IS NULL AND [QualifiedUtc] IS NULL) OR ([FirstQualifyingPurchaseId] IS NOT NULL AND [QualifiedUtc] IS NOT NULL AND [QualifiedUtc]>=[AttributedUtc])");
            });
            e.HasKey(x=>x.Id);
            e.HasIndex(x=>new{x.ProgramId,x.RecipientId}).IsUnique();
            e.HasIndex(x=>new{x.ProgramId,x.FirstQualifyingPurchaseId}).IsUnique().HasFilter("[FirstQualifyingPurchaseId] IS NOT NULL");
            e.HasIndex(x=>new{x.ReferrerId,x.AttributedUtc});
            e.HasOne<ReferralCode>().WithMany().HasForeignKey(x=>new{x.CodeId,x.ProgramId,x.ReferrerId})
                .HasPrincipalKey(x=>new{x.Id,x.ProgramId,x.ReferrerId}).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.RecipientId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1PurchaseReference>().WithMany().HasForeignKey(x=>x.FirstQualifyingPurchaseId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<MarketerRewardPeriod>(e=>
        {
            e.ToTable("MarketerRewardPeriods",t=>t.HasCheckConstraint("CK_V2_MarketerRewardPeriod_Terms",
                "[Revision]>0 AND [FirstSaleAwardRial]>=0 AND [CommissionShareBasisPoints] BETWEEN 0 AND 10000 AND [EffectiveUntilUtc]>[EffectiveFromUtc]"));
            e.HasKey(x=>x.Id);
            e.HasAlternateKey(x=>new{x.Id,x.ProgramId,x.MarketerId});
            e.HasIndex(x=>new{x.ProgramId,x.BranchId,x.MarketerId,x.Revision}).IsUnique();
            e.HasIndex(x=>new{x.BranchId,x.MarketerId,x.EffectiveFromUtc});
            e.HasOne<RewardProgram>().WithMany().HasForeignKey(x=>x.ProgramId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1BranchReference>().WithMany().HasForeignKey(x=>x.BranchId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.MarketerId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<MarketerRewardEvent>(e=>
        {
            e.ToTable("MarketerRewardEvents",t=>t.HasCheckConstraint("CK_V2_MarketerAward_Amount",
                "[AwardKind] BETWEEN 1 AND 3 AND [GrantedRial]>0 AND LEN([EventKey])>0"));
            e.HasKey(x=>x.Id);
            e.Property(x=>x.EventKey).HasMaxLength(130).IsUnicode(false).IsRequired();
            e.HasIndex(x=>new{x.ProgramId,x.EventKey,x.BeneficiaryId}).IsUnique();
            e.HasOne<MarketerRewardPeriod>().WithMany().HasForeignKey(x=>new{x.PeriodId,x.ProgramId,x.BeneficiaryId})
                .HasPrincipalKey(x=>new{x.Id,x.ProgramId,x.MarketerId}).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1PurchaseReference>().WithMany().HasForeignKey(x=>x.PurchaseId).OnDelete(DeleteBehavior.NoAction);
        });
    }
}

