namespace Kafe2.Domain.Trading;

public enum PurchaseKind { PrepaidCredit = 1, Preorder = 2 }
public enum PaymentState { Created = 1, Verifying, Received, Declined, Uncertain, Reversed }
public enum FundingSource { Wallet = 1, Gateway = 2 }
public enum LedgerAccountKind { GatewayClearing = 1, Bank, CustomerWallet, WalletReservation, BranchPayable, PlatformRevenue, RefundExpense, OrderPrepayment }
public enum EntrySide { Debit = 1, Credit = 2 }
public enum InvoiceState { Issued = 1, Accepted, Disputed, Superseded }
public enum CaseKind { Cancellation = 1, Dispute, Refund, NoShowRefund }
public enum SettlementState { Queued = 1, Sent, Unknown, Paid, Failed }

public sealed class Purchase
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid PayerId { get; set; }
    public Guid BranchId { get; set; }
    public Guid OfferId { get; set; }
    public Guid CommissionScheduleId { get; set; }
    public PurchaseKind Kind { get; set; }
    public long NominalRial { get; set; }
    public long PayableRial { get; set; }
    public int DiscountBasisPoints { get; set; }
    public string PolicySnapshotJson { get; set; } = "{}";
    public DateTimeOffset PurchasedUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
public sealed class PurchaseLine
{
    public Guid Id { get; set; }
    public Guid PurchaseId { get; set; }
    public Guid? MenuVariantId { get; set; }
    public string DescriptionSnapshot { get; set; } = "";
    public long UnitRial { get; set; }
    public int Quantity { get; set; }
    public string OptionsSnapshotJson { get; set; } = "{}";
}
public sealed class PurchasePayment
{
    public Guid Id { get; set; }
    public Guid PurchaseId { get; set; }
    public Guid RequestedById { get; set; }
    public Guid RequestKey { get; set; }
    public bool IsOnsiteIncrease { get; set; }
    public long NominalRial { get; set; }
    public int DiscountBasisPoints { get; set; }
    public long TotalRial { get; set; }
    public long WalletRial { get; set; }
    public long GatewayRial { get; set; }
    public PaymentState State { get; set; }
    public byte[] Version { get; set; } = [];
}
public sealed class GatewayAttempt
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public string ProviderCode { get; set; } = "";
    public string RequestReference { get; set; } = "";
    public string? ProviderReference { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? FundsReceivedUtc { get; set; }
    public PaymentState State { get; set; }
}
public sealed class Visit
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid EntryCredentialId { get; set; }
    public DateTimeOffset ArrivedUtc { get; set; }
}
public sealed class PurchaseInvoice
{
    public Guid Id { get; set; }
    public Guid PurchaseId { get; set; }
    public int Revision { get; set; }
    public Guid IssuedById { get; set; }
    public long NominalRial { get; set; }
    public InvoiceState State { get; set; }
    public DateTimeOffset IssuedUtc { get; set; }
    public DateTimeOffset AutoAcceptAtUtc { get; set; }
    public DateTimeOffset? FinalizedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
public sealed class PurchaseCase
{
    public Guid Id { get; set; }
    public Guid PurchaseId { get; set; }
    public Guid? InvoiceId { get; set; }
    public Guid RequestedById { get; set; }
    public Guid? DecidedById { get; set; }
    public CaseKind Kind { get; set; }
    public ReviewState State { get; set; }
    public string PrivateReason { get; set; } = "";
    public DateTimeOffset OpenedUtc { get; set; }
    public DateTimeOffset? ResolvedUtc { get; set; }
}
public sealed class VisitRating
{
    public Guid Id { get; set; }
    public Guid VisitId { get; set; }
    public Guid SubmittedById { get; set; }
    public int Stars { get; set; }
    public string? ManagerOnlyComment { get; set; }
}
public sealed class LedgerAccount
{
    public Guid Id { get; set; }
    public LedgerAccountKind Kind { get; set; }
    public Guid? CustomerId { get; set; }
    public Guid? BranchId { get; set; }
}
public sealed class LedgerDocument
{
    public Guid Id { get; set; }
    public Guid? PurchaseId { get; set; }
    public Guid? AdjustsDocumentId { get; set; }
    public string EventKey { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
}
public sealed class LedgerEntry
{
    public Guid DocumentId { get; set; }
    public int LineNumber { get; set; }
    public Guid AccountId { get; set; }
    public EntrySide Side { get; set; }
    public long AmountRial { get; set; }
}
public sealed class WalletHold
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public Guid WalletAccountId { get; set; }
    public long AmountRial { get; set; }
    public DateTimeOffset ExpiresUtc { get; set; }
    public Guid? ResolutionDocumentId { get; set; }
    public DateTimeOffset? ReleasedUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
public sealed class PaymentRefund
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public Guid BeneficiaryWalletId { get; set; }
    public Guid DocumentId { get; set; }
    public string EventKey { get; set; } = "";
    public FundingSource Source { get; set; }
    public long AmountRial { get; set; }
}
public sealed class SettlementRequest
{
    public Guid Id { get; set; }
    public Guid PurchaseId { get; set; }
    public Guid ObligationDocumentId { get; set; }
    public long AmountRial { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public string? BankReference { get; set; }
    public SettlementState State { get; set; }
    public DateTimeOffset EligibleUtc { get; set; }
    public DateTimeOffset? SentUtc { get; set; }
    public DateTimeOffset? ConfirmedUtc { get; set; }
    public byte[] Version { get; set; } = [];
}


