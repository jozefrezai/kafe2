namespace Kafe2.Application.Fulfillment;

public enum VisitStage { BeforeStart, Reserved, LateWarning, CapacityRequired, NoShow }
public enum InvoiceAction { Wait, Remind, AutoAccept, HoldForDispute, AlreadyFinal }
public sealed record VisitDeadlines(int ReservedMinutes = 15, int ReleaseMinutes = 30, int NoShowMinutes = 60);
public sealed record InvoiceDeadlines(int ReminderMinutes = 30, int AutoAcceptMinutes = 720);
public readonly record struct VisitDecision(VisitStage Stage, bool KeepTable, bool MayAcceptArrival);

public sealed class VisitAndInvoiceTiming(TimeProvider clock)
{
    public VisitDecision GetVisitDecision(DateTimeOffset start, VisitDeadlines policy, bool capacityAvailable,
        DateTimeOffset? approvedExtensionUntil = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.ReservedMinutes < 0 || policy.ReleaseMinutes <= policy.ReservedMinutes ||
            policy.NoShowMinutes <= policy.ReleaseMinutes)
            throw new ArgumentException("Visit deadlines must be strictly ordered.", nameof(policy));
        var now = clock.GetUtcNow();
        if (now < start) return new(VisitStage.BeforeStart, true, false);

        var release = start.AddMinutes(policy.ReleaseMinutes);
        var noShow = start.AddMinutes(policy.NoShowMinutes);
        if (approvedExtensionUntil is { } extension && extension > release)
        {
            release = extension;
            if (extension > noShow) noShow = extension;
        }
        if (now >= noShow) return new(VisitStage.NoShow, false, false);
        if (now >= release) return new(VisitStage.CapacityRequired, false, capacityAvailable);
        if (now >= start.AddMinutes(policy.ReservedMinutes)) return new(VisitStage.LateWarning, true, true);
        return new(VisitStage.Reserved, true, true);
    }

    public InvoiceAction DecideInvoice(DateTimeOffset issuedAt, InvoiceDeadlines policy,
        bool openDispute, bool finalized, bool reminderAlreadySent)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.ReminderMinutes < 0 || policy.AutoAcceptMinutes <= policy.ReminderMinutes)
            throw new ArgumentException("Invoice deadlines must be strictly ordered.", nameof(policy));
        if (openDispute) return InvoiceAction.HoldForDispute;
        if (finalized) return InvoiceAction.AlreadyFinal;
        var elapsed = clock.GetUtcNow() - issuedAt;
        if (elapsed >= TimeSpan.FromMinutes(policy.AutoAcceptMinutes)) return InvoiceAction.AutoAccept;
        if (elapsed >= TimeSpan.FromMinutes(policy.ReminderMinutes) && !reminderAlreadySent) return InvoiceAction.Remind;
        return InvoiceAction.Wait;
    }

    public static bool CanStartSettlement(DateTimeOffset? fundsReceivedUtc, DateTimeOffset? finalInvoiceUtc,
        bool openDispute, DateTimeOffset now) =>
        !openDispute && fundsReceivedUtc is { } funds && finalInvoiceUtc is { } invoice && now >= funds && now >= invoice;
}
