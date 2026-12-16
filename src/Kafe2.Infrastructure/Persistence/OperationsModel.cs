using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

internal static class OperationsModel
{
    public static void Configure(ModelBuilder m)
    {
        m.Entity<FavoriteBranch>(b =>
        {
            b.ToTable("FavoriteBranches");
            b.HasKey(x => new { x.CustomerId, x.BranchId });
            b.HasOne<KafeUser>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<SupportTicket>(b =>
        {
            b.ToTable("SupportTickets", t => t.HasCheckConstraint("CK_SupportTicket_State", "[State] BETWEEN 1 AND 4"));
            b.Property(x => x.Subject).HasMaxLength(200);
            b.Property(x => x.PrivateMessage).HasMaxLength(4000);
            b.HasIndex(x => new { x.OpenedById, x.OpenedUtc });
            b.HasOne<KafeUser>().WithMany().HasForeignKey(x => x.OpenedById).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Purchase>().WithMany().HasForeignKey(x => x.PurchaseId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<UserNotification>(b =>
        {
            b.ToTable("UserNotifications", t => t.HasCheckConstraint("CK_UserNotification_State", "[State] BETWEEN 1 AND 4 AND ([State] <> 2 OR [DeliveredUtc] IS NOT NULL)"));
            b.Property(x => x.EventKey).HasMaxLength(160);
            b.Property(x => x.TemplateKey).HasMaxLength(96);
            b.HasIndex(x => new { x.RecipientId, x.EventKey, x.TemplateKey }).IsUnique();
            b.HasIndex(x => new { x.State, x.DueUtc });
            b.HasOne<KafeUser>().WithMany().HasForeignKey(x => x.RecipientId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<IntegrationRevision>(b =>
        {
            b.ToTable("IntegrationRevisions", t =>
            {
                t.HasCheckConstraint("CK_IntegrationRevision_ScopeAndType", "([BranchId] IS NULL OR [CityId] IS NULL) AND [Kind] BETWEEN 1 AND 4 AND [Revision] > 0 AND [Priority] >= 0 AND ISJSON([PublicSettingsJson]) = 1");
                t.HasCheckConstraint("CK_IntegrationRevision_LiveApproval", "[Enabled] = 0 OR [EnvironmentName] <> 'Live' OR [LiveVerifiedUtc] IS NOT NULL");
            });
            b.Property(x => x.ProviderKey).HasMaxLength(72);
            b.Property(x => x.EnvironmentName).HasMaxLength(32);
            b.Property(x => x.SecretReference).HasMaxLength(240);
            b.HasIndex(x => new { x.Kind, x.ProviderKey, x.EnvironmentName, x.Revision }).IsUnique().HasFilter("[BranchId] IS NULL AND [CityId] IS NULL");
            b.HasIndex(x => new { x.Kind, x.ProviderKey, x.EnvironmentName, x.BranchId, x.Revision }).IsUnique().HasFilter("[BranchId] IS NOT NULL");
            b.HasIndex(x => new { x.Kind, x.ProviderKey, x.EnvironmentName, x.CityId, x.Revision }).IsUnique().HasFilter("[CityId] IS NOT NULL");
            b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<City>().WithMany().HasForeignKey(x => x.CityId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<AuditRecord>(b =>
        {
            b.ToTable("AuditRecords");
            b.Property(x => x.Action).HasMaxLength(96);
            b.Property(x => x.TargetKind).HasMaxLength(96);
            b.Property(x => x.ReasonCode).HasMaxLength(96);
            b.HasIndex(x => x.CorrelationId);
            b.HasIndex(x => new { x.BranchId, x.RecordedUtc });
            b.HasOne<KafeUser>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<OutboxEvent>(b =>
        {
            b.ToTable("OutboxEvents", t => t.HasCheckConstraint("CK_OutboxEvent_Contract", "[ContractVersion] > 0 AND ISJSON([PayloadJson]) = 1"));
            b.Property(x => x.EventKey).HasMaxLength(160);
            b.Property(x => x.ContractName).HasMaxLength(120);
            b.Property(x => x.Version).IsRowVersion();
            b.HasIndex(x => x.EventKey).IsUnique();
            b.HasIndex(x => new { x.DispatchedUtc, x.OccurredUtc });
        });
        m.Entity<InboxReceipt>(b =>
        {
            b.ToTable("InboxReceipts");
            b.HasKey(x => new { x.Consumer, x.EventKey });
            b.Property(x => x.Consumer).HasMaxLength(96);
            b.Property(x => x.EventKey).HasMaxLength(160);
        });
        m.Entity<ScheduledJob>(b =>
        {
            b.ToTable("ScheduledJobs", t =>
            {
                t.HasCheckConstraint("CK_ScheduledJob_State", "[Attempts] >= 0 AND [State] BETWEEN 1 AND 4");
                t.HasCheckConstraint("CK_ScheduledJob_Lease", "([State] = 2 AND [LeaseToken] IS NOT NULL AND [LeaseExpiresUtc] IS NOT NULL) OR ([State] <> 2 AND [LeaseToken] IS NULL AND [LeaseExpiresUtc] IS NULL)");
            });
            b.Property(x => x.JobKey).HasMaxLength(160);
            b.Property(x => x.Kind).HasMaxLength(96);
            b.Property(x => x.Version).IsRowVersion();
            b.HasIndex(x => x.JobKey).IsUnique();
            b.HasIndex(x => new { x.State, x.NextAttemptUtc });
        });
    }
}
