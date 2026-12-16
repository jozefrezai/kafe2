namespace Kafe2.Domain.Trading;

public sealed class FavoriteBranch
{
    public Guid CustomerId { get; set; }
    public Guid BranchId { get; set; }
    public DateTimeOffset AddedUtc { get; set; }
}
public enum TicketState { Open = 1, Pending, Resolved, Closed }
public enum NotificationState { Pending = 1, Delivered, Failed, Cancelled }
public enum IntegrationKind { Payment = 1, Messaging, Map, Routing }
public enum JobState { Pending = 1, Leased, Completed, AttentionRequired }

public sealed class SupportTicket
{
    public Guid Id { get; set; }
    public Guid OpenedById { get; set; }
    public Guid? PurchaseId { get; set; }
    public string Subject { get; set; } = "";
    public string PrivateMessage { get; set; } = "";
    public TicketState State { get; set; }
    public DateTimeOffset OpenedUtc { get; set; }
}
public sealed class UserNotification
{
    public Guid Id { get; set; }
    public Guid RecipientId { get; set; }
    public string EventKey { get; set; } = "";
    public string TemplateKey { get; set; } = "";
    public NotificationState State { get; set; }
    public DateTimeOffset DueUtc { get; set; }
    public DateTimeOffset? DeliveredUtc { get; set; }
}
public sealed class IntegrationRevision
{
    public Guid Id { get; set; }
    public IntegrationKind Kind { get; set; }
    public string ProviderKey { get; set; } = "";
    public string EnvironmentName { get; set; } = "";
    public Guid? BranchId { get; set; }
    public Guid? CityId { get; set; }
    public int Revision { get; set; }
    public int Priority { get; set; }
    public string? SecretReference { get; set; }
    public string PublicSettingsJson { get; set; } = "{}";
    public DateTimeOffset EffectiveUtc { get; set; }
    public bool Enabled { get; set; }
    public DateTimeOffset? LiveVerifiedUtc { get; set; }
}
public sealed class AuditRecord
{
    public Guid Id { get; set; }
    public Guid? ActorId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid CorrelationId { get; set; }
    public string Action { get; set; } = "";
    public string TargetKind { get; set; } = "";
    public Guid TargetId { get; set; }
    public string? ReasonCode { get; set; }
    public DateTimeOffset RecordedUtc { get; set; }
}
public sealed class OutboxEvent
{
    public Guid Id { get; set; }
    public string EventKey { get; set; } = "";
    public string ContractName { get; set; } = "";
    public int ContractVersion { get; set; }
    public string PayloadJson { get; set; } = "{}";
    public DateTimeOffset OccurredUtc { get; set; }
    public DateTimeOffset? DispatchedUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
public sealed class InboxReceipt
{
    public string Consumer { get; set; } = "";
    public string EventKey { get; set; } = "";
    public DateTimeOffset ReceivedUtc { get; set; }
}
public sealed class ScheduledJob
{
    public Guid Id { get; set; }
    public string JobKey { get; set; } = "";
    public string Kind { get; set; } = "";
    public Guid TargetId { get; set; }
    public DateTimeOffset NextAttemptUtc { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTimeOffset? LeaseExpiresUtc { get; set; }
    public int Attempts { get; set; }
    public JobState State { get; set; }
    public byte[] Version { get; set; } = [];
}
