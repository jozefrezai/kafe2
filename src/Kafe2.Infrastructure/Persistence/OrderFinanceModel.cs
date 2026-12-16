using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kafe2.Infrastructure.Persistence;

internal static class OrderFinanceModel
{
    private static void Link<T, TPrincipal, TKey>(EntityTypeBuilder<T> b,
        System.Linq.Expressions.Expression<Func<T, TKey>> key)
        where T : class where TPrincipal : class =>
        b.HasOne<TPrincipal>().WithMany().HasForeignKey(ToObject(key)).OnDelete(DeleteBehavior.Restrict);

    private static System.Linq.Expressions.Expression<Func<T, object?>> ToObject<T, TKey>(
        System.Linq.Expressions.Expression<Func<T, TKey>> key) =>
        System.Linq.Expressions.Expression.Lambda<Func<T, object?>>(
            System.Linq.Expressions.Expression.Convert(key.Body, typeof(object)), key.Parameters);

    public static void Configure(ModelBuilder m)
    {
        m.Entity<Booking>().HasAlternateKey(x => new { x.BranchId, x.Id });
        m.Entity<BranchOffer>().HasAlternateKey(x => new { x.BranchId, x.Id });
        m.Entity<CommissionSchedule>().HasAlternateKey(x => new { x.BranchId, x.Id });
        m.Entity<EntryCredential>().HasAlternateKey(x => new { x.BookingId, x.Id });
        m.Entity<Purchase>(b =>
        {
            b.ToTable("Purchases", t => t.HasCheckConstraint("CK_Purchase_Snapshot", "[Kind] IN (1, 2) AND [NominalRial] >= 0 AND [PayableRial] BETWEEN 0 AND [NominalRial] AND [DiscountBasisPoints] BETWEEN 0 AND 10000 AND ISJSON([PolicySnapshotJson]) = 1"));
            b.HasIndex(x => x.BookingId).IsUnique();
            b.HasOne<Booking>().WithMany().HasForeignKey(x => new { x.BranchId, x.BookingId }).HasPrincipalKey(x => new { x.BranchId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<BranchOffer>().WithMany().HasForeignKey(x => new { x.BranchId, x.OfferId }).HasPrincipalKey(x => new { x.BranchId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CommissionSchedule>().WithMany().HasForeignKey(x => new { x.BranchId, x.CommissionScheduleId }).HasPrincipalKey(x => new { x.BranchId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            Link<Purchase, KafeUser, Guid>(b, x => x.PayerId);
            b.Property(x => x.Version).IsRowVersion();
        });
        m.Entity<PurchaseLine>(b =>
        {
            b.ToTable("PurchaseLines", t => t.HasCheckConstraint("CK_PurchaseLine_Values", "[UnitRial] >= 0 AND [Quantity] > 0 AND ISJSON([OptionsSnapshotJson]) = 1"));
            b.Property(x => x.DescriptionSnapshot).HasMaxLength(240);
            Link<PurchaseLine, Purchase, Guid>(b, x => x.PurchaseId);
            Link<PurchaseLine, MenuVariant, Guid?>(b, x => x.MenuVariantId);
        });
        m.Entity<PurchasePayment>(b =>
        {
            b.ToTable("PurchasePayments", t => t.HasCheckConstraint("CK_Payment_Sources", "[TotalRial] >= 0 AND [NominalRial] >= [TotalRial] AND [WalletRial] BETWEEN 0 AND [TotalRial] AND [GatewayRial] = [TotalRial] - [WalletRial] AND [DiscountBasisPoints] BETWEEN 0 AND 10000 AND [State] BETWEEN 1 AND 6"));
            b.HasIndex(x => new { x.PurchaseId, x.RequestKey }).IsUnique();
            b.HasIndex(x => x.PurchaseId).HasFilter("[IsOnsiteIncrease] = 0").IsUnique();
            b.Property(x => x.Version).IsRowVersion();
            Link<PurchasePayment, Purchase, Guid>(b, x => x.PurchaseId);
            Link<PurchasePayment, KafeUser, Guid>(b, x => x.RequestedById);
        });
        m.Entity<GatewayAttempt>(b =>
        {
            b.ToTable("GatewayAttempts", t => t.HasCheckConstraint("CK_GatewayAttempt_Received", "[State] BETWEEN 1 AND 6 AND ([FundsReceivedUtc] IS NULL OR [FundsReceivedUtc] >= [StartedUtc])"));
            b.Property(x => x.ProviderCode).HasMaxLength(64);
            b.Property(x => x.RequestReference).HasMaxLength(160);
            b.Property(x => x.ProviderReference).HasMaxLength(160);
            b.HasIndex(x => new { x.ProviderCode, x.RequestReference }).IsUnique();
            b.HasIndex(x => new { x.ProviderCode, x.ProviderReference }).HasFilter("[ProviderReference] IS NOT NULL").IsUnique();
            Link<GatewayAttempt, PurchasePayment, Guid>(b, x => x.PaymentId);
        });
        m.Entity<Visit>(b =>
        {
            b.ToTable("Visits");
            b.HasIndex(x => x.BookingId).IsUnique();
            b.HasIndex(x => x.EntryCredentialId).IsUnique();
            b.HasOne<EntryCredential>().WithMany().HasForeignKey(x => new { x.BookingId, x.EntryCredentialId }).HasPrincipalKey(x => new { x.BookingId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<PurchaseInvoice>(b =>
        {
            b.ToTable("PurchaseInvoices", t => t.HasCheckConstraint("CK_Invoice_Values", "[Revision] > 0 AND [NominalRial] >= 0 AND [State] BETWEEN 1 AND 4 AND [AutoAcceptAtUtc] >= [IssuedUtc] AND ([FinalizedAtUtc] IS NULL OR [FinalizedAtUtc] >= [IssuedUtc])"));
            b.HasIndex(x => new { x.PurchaseId, x.Revision }).IsUnique();
            b.HasIndex(x => x.PurchaseId).IsUnique().HasFilter("[FinalizedAtUtc] IS NOT NULL");
            b.HasAlternateKey(x => new { x.PurchaseId, x.Id });
            b.Property(x => x.Version).IsRowVersion();
            Link<PurchaseInvoice, Purchase, Guid>(b, x => x.PurchaseId);
            Link<PurchaseInvoice, KafeUser, Guid>(b, x => x.IssuedById);
        });
        m.Entity<PurchaseCase>(b =>
        {
            b.ToTable("PurchaseCases", t => t.HasCheckConstraint("CK_PurchaseCase_Values", "[Kind] BETWEEN 1 AND 4 AND [State] BETWEEN 0 AND 3 AND ([Kind] <> 2 OR [InvoiceId] IS NOT NULL)"));
            b.Property(x => x.PrivateReason).HasMaxLength(1800);
            b.HasIndex(x => new { x.PurchaseId, x.Kind, x.State });
            Link<PurchaseCase, Purchase, Guid>(b, x => x.PurchaseId);
            Link<PurchaseCase, KafeUser, Guid>(b, x => x.RequestedById);
            Link<PurchaseCase, KafeUser, Guid?>(b, x => x.DecidedById);
            b.HasOne<PurchaseInvoice>().WithMany().HasForeignKey(x => new { x.PurchaseId, x.InvoiceId }).HasPrincipalKey(x => new { x.PurchaseId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<VisitRating>(b =>
        {
            b.ToTable("VisitRatings", t => t.HasCheckConstraint("CK_VisitRating_Stars", "[Stars] BETWEEN 1 AND 5"));
            b.Property(x => x.ManagerOnlyComment).HasMaxLength(1800);
            b.HasIndex(x => x.VisitId).IsUnique();
            Link<VisitRating, Visit, Guid>(b, x => x.VisitId);
            Link<VisitRating, KafeUser, Guid>(b, x => x.SubmittedById);
        });
        m.Entity<LedgerAccount>(b =>
        {
            b.ToTable("LedgerAccounts", t => t.HasCheckConstraint("CK_LedgerAccount_Scope", "([Kind] IN (3,4) AND [CustomerId] IS NOT NULL AND [BranchId] IS NULL) OR ([Kind] = 5 AND [BranchId] IS NOT NULL AND [CustomerId] IS NULL) OR ([Kind] IN (1,2,6,7,8) AND [CustomerId] IS NULL AND [BranchId] IS NULL)"));
            b.HasIndex(x => new { x.CustomerId, x.Kind }).IsUnique().HasFilter("[CustomerId] IS NOT NULL");
            b.HasIndex(x => new { x.BranchId, x.Kind }).IsUnique().HasFilter("[BranchId] IS NOT NULL");
            b.HasIndex(x => x.Kind).IsUnique().HasFilter("[CustomerId] IS NULL AND [BranchId] IS NULL");
            Link<LedgerAccount, KafeUser, Guid?>(b, x => x.CustomerId);
            Link<LedgerAccount, Branch, Guid?>(b, x => x.BranchId);
        });
        m.Entity<LedgerDocument>(b =>
        {
            b.ToTable("LedgerDocuments", t => t.HasCheckConstraint("CK_LedgerDocument_Adjustment", "[AdjustsDocumentId] IS NULL OR [AdjustsDocumentId] <> [Id]"));
            b.ToTable(t => t.UseSqlOutputClause(false));
            b.Property(x => x.EventKey).HasMaxLength(160);
            b.HasIndex(x => x.EventKey).IsUnique();
            Link<LedgerDocument, Purchase, Guid?>(b, x => x.PurchaseId);
            Link<LedgerDocument, LedgerDocument, Guid?>(b, x => x.AdjustsDocumentId);
        });
        m.Entity<LedgerEntry>(b =>
        {
            b.ToTable("LedgerEntries", t => t.HasCheckConstraint("CK_LedgerEntry_AmountSide", "[LineNumber] > 0 AND [Side] IN (1, 2) AND [AmountRial] > 0"));
            b.ToTable(t => t.UseSqlOutputClause(false));
            b.HasKey(x => new { x.DocumentId, x.LineNumber });
            Link<LedgerEntry, LedgerDocument, Guid>(b, x => x.DocumentId);
            Link<LedgerEntry, LedgerAccount, Guid>(b, x => x.AccountId);
        });
        m.Entity<WalletHold>(b =>
        {
            b.ToTable("WalletHolds", t => t.HasCheckConstraint("CK_WalletHold_Amount", "[AmountRial] > 0 AND ([ResolutionDocumentId] IS NULL OR [ReleasedUtc] IS NULL)"));
            b.HasIndex(x => x.PaymentId).IsUnique();
            b.HasIndex(x => new { x.WalletAccountId, x.ExpiresUtc }).HasFilter("[ResolutionDocumentId] IS NULL AND [ReleasedUtc] IS NULL");
            b.Property(x => x.Version).IsRowVersion();
            Link<WalletHold, PurchasePayment, Guid>(b, x => x.PaymentId);
            Link<WalletHold, LedgerAccount, Guid>(b, x => x.WalletAccountId);
            Link<WalletHold, LedgerDocument, Guid?>(b, x => x.ResolutionDocumentId);
        });
        m.Entity<PaymentRefund>(b =>
        {
            b.ToTable("PaymentRefunds", t => t.HasCheckConstraint("CK_PaymentRefund_Amount", "[Source] IN (1, 2) AND [AmountRial] > 0"));
            b.Property(x => x.EventKey).HasMaxLength(160);
            b.HasIndex(x => new { x.PaymentId, x.Source, x.EventKey }).IsUnique();
            Link<PaymentRefund, PurchasePayment, Guid>(b, x => x.PaymentId);
            Link<PaymentRefund, LedgerAccount, Guid>(b, x => x.BeneficiaryWalletId);
            Link<PaymentRefund, LedgerDocument, Guid>(b, x => x.DocumentId);
        });
        m.Entity<SettlementRequest>(b =>
        {
            b.ToTable("SettlementRequests", t => t.HasCheckConstraint("CK_Settlement_Values", "[State] BETWEEN 1 AND 5 AND [AmountRial] > 0 AND ([State] <> 4 OR [ConfirmedUtc] IS NOT NULL)"));
            b.Property(x => x.IdempotencyKey).HasMaxLength(160);
            b.Property(x => x.BankReference).HasMaxLength(160);
            b.HasIndex(x => x.ObligationDocumentId).IsUnique();
            b.HasIndex(x => x.IdempotencyKey).IsUnique();
            b.HasIndex(x => new { x.State, x.EligibleUtc });
            b.Property(x => x.Version).IsRowVersion();
            Link<SettlementRequest, Purchase, Guid>(b, x => x.PurchaseId);
            Link<SettlementRequest, LedgerDocument, Guid>(b, x => x.ObligationDocumentId);
        });
    }
}





