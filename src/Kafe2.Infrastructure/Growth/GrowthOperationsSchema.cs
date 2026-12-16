using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum GrowthChannel { Sms=1, Email=2, Inbox=3, Browser=4 }
public enum GrowthDeliveryState { Queued=1, Sent=2, Failed=3, Cancelled=4 }

public sealed class ChannelConsent
{
    public Guid CustomerId { get; set; }
    public GrowthChannel Channel { get; set; }
    public int PolicyRevision { get; set; }
    public DateTimeOffset GrantedUtc { get; set; }
    public DateTimeOffset? RevokedUtc { get; set; }
}
public sealed class CustomerGrowthPreferences
{
    public Guid CustomerId { get; set; }
    public Guid? SavedAreaId { get; set; }
    public int? RadiusMeters { get; set; }
    public TimeOnly? QuietFrom { get; set; }
    public TimeOnly? QuietUntil { get; set; }
    public string? TimeZoneId { get; set; }
    public int DailyNoticeLimit { get; set; }
}
public sealed class NoticeSubscription
{
    public Guid CustomerId { get; set; }
    public GrowthChannel Channel { get; set; }
    public string Topic { get; set; } = "";
    public bool Active { get; set; }
    public int MinGapMinutes { get; set; }
}
public sealed class GrowthMessageTemplate
{
    public Guid Id { get; set; }
    public GrowthChannel Channel { get; set; }
    public string TemplateKey { get; set; } = "";
    public int Revision { get; set; }
    public string BodyTemplate { get; set; } = "";
    public bool Published { get; set; }
}
public sealed class GrowthDelivery
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public Guid TemplateId { get; set; }
    public GrowthChannel Channel { get; set; }
    public string EventKey { get; set; } = "";
    public GrowthDeliveryState State { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset DueUtc { get; set; }
    public DateTimeOffset? SentUtc { get; set; }
    public long CostRial { get; set; }
    public string? ProviderReceiptDigest { get; set; }
}
public sealed class GrowthSupportThread
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public string Subject { get; set; } = "";
    public DateTimeOffset OpenedUtc { get; set; }
    public DateTimeOffset? ClosedUtc { get; set; }
}
public sealed class GrowthSupportMessage
{
    public Guid Id { get; set; }
    public Guid ThreadId { get; set; }
    public Guid AuthorId { get; set; }
    public byte[] ProtectedBody { get; set; } = [];
    public DateTimeOffset CreatedUtc { get; set; }
}
public sealed class GrowthSupportAttachment
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public string PrivateStorageKey { get; set; } = "";
    public string MediaType { get; set; } = "";
    public long SizeBytes { get; set; }
    public bool Approved { get; set; }
}
public sealed class GrowthSupportReview
{
    public Guid ThreadId { get; set; }
    public Guid CustomerId { get; set; }
    public int Stars { get; set; }
    public DateTimeOffset SubmittedUtc { get; set; }
}
public sealed class GrowthContentRevision
{
    public Guid Id { get; set; }
    public Guid? CityId { get; set; }
    public string ScopeKey { get; set; } = "";
    public string ContentKey { get; set; } = "";
    public int Revision { get; set; }
    public string PayloadJson { get; set; } = "";
    public bool IsTheme { get; set; }
    public bool Published { get; set; }
    public Guid SavedById { get; set; }
    public DateTimeOffset SavedUtc { get; set; }
}
public sealed class GrowthScheduledReport
{
    public Guid Id { get; set; }
    public Guid ManagerId { get; set; }
    public Guid? AreaId { get; set; }
    public string ReportKey { get; set; } = "";
    public string TimeZoneId { get; set; } = "";
    public string ScheduleRule { get; set; } = "";
    public GrowthChannel Channel { get; set; }
    public DateTimeOffset? NextRunUtc { get; set; }
    public bool Enabled { get; set; }
}
public sealed class GrowthRiskObservation
{
    public Guid Id { get; set; }
    public Guid? PurchaseId { get; set; }
    public Guid? BranchId { get; set; }
    public string SignalKey { get; set; } = "";
    public string RuleKey { get; set; } = "";
    public int Severity { get; set; }
    public DateTimeOffset RecordedUtc { get; set; }
    public Guid? ReviewedById { get; set; }
    public DateTimeOffset? ReviewedUtc { get; set; }
}
internal static class GrowthOperationsSchema
{
    internal static void Map(ModelBuilder b)
    {
        b.Entity<ChannelConsent>(e=>
        {
            e.ToTable("ChannelConsents",t=>t.HasCheckConstraint("CK_V2_Consent_Terms","[Channel] BETWEEN 1 AND 4 AND [PolicyRevision]>0 AND ([RevokedUtc] IS NULL OR [RevokedUtc]>=[GrantedUtc])"));
            e.HasKey(x=>new{x.CustomerId,x.Channel});
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.CustomerId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<CustomerGrowthPreferences>(e=>
        {
            e.ToTable("CustomerGrowthPreferences",t=>
            {
                t.HasCheckConstraint("CK_V2_GrowthPrefs_Quiet","([QuietFrom] IS NULL AND [QuietUntil] IS NULL) OR ([QuietFrom] IS NOT NULL AND [QuietUntil] IS NOT NULL AND [QuietFrom]<>[QuietUntil] AND [TimeZoneId] IS NOT NULL)");
                t.HasCheckConstraint("CK_V2_GrowthPrefs_Radius","([RadiusMeters] IS NULL OR ([SavedAreaId] IS NOT NULL AND [RadiusMeters] BETWEEN 100 AND 100000)) AND [DailyNoticeLimit] BETWEEN 0 AND 100");
            });
            e.HasKey(x=>x.CustomerId);
            e.Property(x=>x.TimeZoneId).HasMaxLength(80).IsUnicode(false);
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.CustomerId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<LocalArea>().WithMany().HasForeignKey(x=>x.SavedAreaId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<NoticeSubscription>(e=>
        {
            e.ToTable("NoticeSubscriptions",t=>t.HasCheckConstraint("CK_V2_Subscription_Frequency","[MinGapMinutes] BETWEEN 0 AND 525600 AND LEN([Topic])>0"));
            e.HasKey(x=>new{x.CustomerId,x.Channel,x.Topic});
            e.Property(x=>x.Topic).HasMaxLength(65).IsUnicode(false).IsRequired();
            e.HasOne<ChannelConsent>().WithMany().HasForeignKey(x=>new{x.CustomerId,x.Channel}).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<GrowthMessageTemplate>(e=>
        {
            e.ToTable("GrowthMessageTemplates",t=>t.HasCheckConstraint("CK_V2_MessageTemplate_Revision","[Revision]>0 AND [Channel] BETWEEN 1 AND 4 AND LEN([BodyTemplate])>0"));
            e.HasKey(x=>x.Id);
            e.HasAlternateKey(x=>new{x.Id,x.Channel});
            e.Property(x=>x.TemplateKey).HasMaxLength(80).IsUnicode(false).IsRequired();
            e.Property(x=>x.BodyTemplate).HasMaxLength(5000).IsRequired();
            e.HasIndex(x=>new{x.Channel,x.TemplateKey,x.Revision}).IsUnique();
            e.HasIndex(x=>new{x.Channel,x.TemplateKey}).IsUnique().HasFilter("[Published]=1").HasDatabaseName("UX_V2_MessageTemplate_Published");
        });
        b.Entity<GrowthDelivery>(e=>
        {
            e.ToTable("GrowthDeliveries",t=>t.HasCheckConstraint("CK_V2_Delivery_State",
                "[Attempts]>=0 AND [CostRial]>=0 AND (([State]=2 AND [SentUtc] IS NOT NULL) OR ([State] IN(1,3,4) AND [SentUtc] IS NULL AND [CostRial]=0))"));
            e.HasKey(x=>x.Id);
            e.Property(x=>x.EventKey).HasMaxLength(130).IsUnicode(false).IsRequired();
            e.Property(x=>x.ProviderReceiptDigest).HasMaxLength(64).IsUnicode(false);
            e.HasIndex(x=>new{x.CustomerId,x.Channel,x.EventKey}).IsUnique();
            e.HasIndex(x=>new{x.State,x.DueUtc});
            e.HasOne<ChannelConsent>().WithMany().HasForeignKey(x=>new{x.CustomerId,x.Channel}).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<GrowthMessageTemplate>().WithMany().HasForeignKey(x=>new{x.TemplateId,x.Channel}).HasPrincipalKey(x=>new{x.Id,x.Channel}).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<GrowthSupportThread>(e=>
        {
            e.ToTable("GrowthSupportThreads",t=>t.HasCheckConstraint("CK_V2_GrowthThread_Dates","[ClosedUtc] IS NULL OR [ClosedUtc]>=[OpenedUtc]"));
            e.HasKey(x=>x.Id);
            e.HasAlternateKey(x=>new{x.Id,x.CustomerId});
            e.Property(x=>x.Subject).HasMaxLength(150).IsRequired();
            e.HasIndex(x=>new{x.CustomerId,x.OpenedUtc});
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.CustomerId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<GrowthSupportMessage>(e=>
        {
            e.ToTable("GrowthSupportMessages",t=>t.HasCheckConstraint("CK_V2_GrowthMessage_Size","DATALENGTH([ProtectedBody]) BETWEEN 16 AND 24000"));
            e.HasKey(x=>x.Id);
            e.HasIndex(x=>new{x.ThreadId,x.CreatedUtc});
            e.HasOne<GrowthSupportThread>().WithMany().HasForeignKey(x=>x.ThreadId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.AuthorId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<GrowthSupportAttachment>(e=>
        {
            e.ToTable("GrowthSupportAttachments",t=>t.HasCheckConstraint("CK_V2_GrowthAttachment_Size","[SizeBytes] BETWEEN 1 AND 20000000"));
            e.HasKey(x=>x.Id);
            e.Property(x=>x.PrivateStorageKey).HasMaxLength(120).IsUnicode(false).IsRequired();
            e.Property(x=>x.MediaType).HasMaxLength(70).IsUnicode(false).IsRequired();
            e.HasIndex(x=>x.PrivateStorageKey).IsUnique();
            e.HasOne<GrowthSupportMessage>().WithMany().HasForeignKey(x=>x.MessageId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<GrowthSupportReview>(e=>
        {
            e.ToTable("GrowthSupportReviews",t=>t.HasCheckConstraint("CK_V2_GrowthReview_Range","[Stars] BETWEEN 1 AND 5"));
            e.HasKey(x=>x.ThreadId);
            e.HasOne<GrowthSupportThread>().WithMany().HasForeignKey(x=>new{x.ThreadId,x.CustomerId}).HasPrincipalKey(x=>new{x.Id,x.CustomerId}).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<GrowthContentRevision>(e=>
        {
            e.ToTable("GrowthContentRevisions",t=>t.HasCheckConstraint("CK_V2_GrowthContent_Payload",
                "[Revision]>0 AND ISJSON([PayloadJson])=1 AND LEN([PayloadJson])<=200000 AND (([CityId] IS NULL AND [ScopeKey]='global') OR ([CityId] IS NOT NULL AND LOWER(CONVERT(varchar(36),[CityId]))=[ScopeKey]))"));
            e.HasKey(x=>x.Id);
            e.Property(x=>x.ScopeKey).HasMaxLength(36).IsUnicode(false).IsRequired();
            e.Property(x=>x.ContentKey).HasMaxLength(90).IsUnicode(false).IsRequired();
            e.HasIndex(x=>new{x.ScopeKey,x.ContentKey,x.IsTheme,x.Revision}).IsUnique();
            e.HasIndex(x=>new{x.ScopeKey,x.ContentKey,x.IsTheme}).IsUnique().HasFilter("[Published]=1").HasDatabaseName("UX_V2_GrowthContent_Published");
            e.HasOne<V1CityReference>().WithMany().HasForeignKey(x=>x.CityId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.SavedById).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<GrowthScheduledReport>(e=>
        {
            e.ToTable("GrowthScheduledReports",t=>t.HasCheckConstraint("CK_V2_Report_Queued","[Channel] BETWEEN 1 AND 4 AND ([Enabled]=0 OR [NextRunUtc] IS NOT NULL)"));
            e.HasKey(x=>x.Id);
            e.Property(x=>x.ReportKey).HasMaxLength(70).IsUnicode(false).IsRequired();
            e.Property(x=>x.TimeZoneId).HasMaxLength(80).IsUnicode(false).IsRequired();
            e.Property(x=>x.ScheduleRule).HasMaxLength(240).IsUnicode(false).IsRequired();
            e.HasIndex(x=>new{x.Enabled,x.NextRunUtc});
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.ManagerId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<LocalArea>().WithMany().HasForeignKey(x=>x.AreaId).OnDelete(DeleteBehavior.NoAction);
        });
        b.Entity<GrowthRiskObservation>(e=>
        {
            e.ToTable("GrowthRiskObservations",t=>t.HasCheckConstraint("CK_V2_Risk_Review",
                "[Severity] BETWEEN 1 AND 5 AND ([PurchaseId] IS NOT NULL OR [BranchId] IS NOT NULL) AND (([ReviewedById] IS NULL AND [ReviewedUtc] IS NULL) OR ([ReviewedById] IS NOT NULL AND [ReviewedUtc] IS NOT NULL AND [ReviewedUtc]>=[RecordedUtc]))"));
            e.HasKey(x=>x.Id);
            e.Property(x=>x.SignalKey).HasMaxLength(100).IsUnicode(false).IsRequired();
            e.Property(x=>x.RuleKey).HasMaxLength(60).IsUnicode(false).IsRequired();
            e.HasIndex(x=>new{x.RuleKey,x.SignalKey}).IsUnique();
            e.HasIndex(x=>new{x.ReviewedUtc,x.RecordedUtc});
            e.HasOne<V1PurchaseReference>().WithMany().HasForeignKey(x=>x.PurchaseId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1BranchReference>().WithMany().HasForeignKey(x=>x.BranchId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<V1CustomerReference>().WithMany().HasForeignKey(x=>x.ReviewedById).OnDelete(DeleteBehavior.NoAction);
        });
    }
}

