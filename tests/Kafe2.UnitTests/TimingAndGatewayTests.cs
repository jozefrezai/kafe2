using Kafe2.Application.Finance;
using Kafe2.Application.Fulfillment;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class TimingAndGatewayTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
    private static VisitAndInvoiceTiming At(int minutes) => new(new FixedClock(Start.AddMinutes(minutes)));

    [Theory]
    [InlineData(14, VisitStage.Reserved, true)]
    [InlineData(15, VisitStage.LateWarning, true)]
    [InlineData(29, VisitStage.LateWarning, true)]
    [InlineData(30, VisitStage.CapacityRequired, false)]
    [InlineData(59, VisitStage.CapacityRequired, false)]
    [InlineData(60, VisitStage.NoShow, false)]
    public void VisitBoundaries(int minutes, VisitStage stage, bool keep)
    {
        var answer = At(minutes).GetVisitDecision(Start, new(), false);
        Assert.Equal(stage, answer.Stage);
        Assert.Equal(keep, answer.KeepTable);
    }

    [Fact]
    public void ArrivalAfterReleaseRequiresCapacityAndAnApprovedExtensionPreservesTheSeat()
    {
        Assert.False(At(50).GetVisitDecision(Start, new(), false).MayAcceptArrival);
        Assert.True(At(50).GetVisitDecision(Start, new(), true).MayAcceptArrival);
        Assert.True(At(60).GetVisitDecision(Start, new(), false, Start.AddMinutes(75)).KeepTable);
        Assert.False(At(75).GetVisitDecision(Start, new(), false, Start.AddMinutes(75)).MayAcceptArrival);
    }

    [Theory]
    [InlineData(29, false, false, InvoiceAction.Wait)]
    [InlineData(30, false, false, InvoiceAction.Remind)]
    [InlineData(30, false, true, InvoiceAction.Wait)]
    [InlineData(719, false, true, InvoiceAction.Wait)]
    [InlineData(720, false, false, InvoiceAction.AutoAccept)]
    [InlineData(721, true, false, InvoiceAction.HoldForDispute)]
    public void InvoiceReminderAndDeadline(int minutes, bool dispute, bool reminded, InvoiceAction action) =>
        Assert.Equal(action, At(minutes).DecideInvoice(Start, new(), dispute, false, reminded));

    [Fact]
    public void SettlementNeedsBothConditionsAndAnUndisputedInvoice()
    {
        Assert.False(VisitAndInvoiceTiming.CanStartSettlement(Start, null, false, Start));
        Assert.False(VisitAndInvoiceTiming.CanStartSettlement(null, Start, false, Start));
        Assert.False(VisitAndInvoiceTiming.CanStartSettlement(Start, Start, true, Start));
        Assert.False(VisitAndInvoiceTiming.CanStartSettlement(Start, Start.AddMinutes(1), false, Start));
        Assert.True(VisitAndInvoiceTiming.CanStartSettlement(Start, Start, false, Start));
    }

    [Fact]
    public void GatewayChecksAmountAndExplicitUnitWithoutLossOrOverflow()
    {
        var exact = GatewayAmount.FromRials(1_500, GatewayMoneyUnit.Toman);
        Assert.Equal(150, exact.Value);
        Assert.True(exact.MatchesExactRial(1500, GatewayMoneyUnit.Toman));
        Assert.False(exact.MatchesExactRial(1500, GatewayMoneyUnit.Rial));
        Assert.False(exact.MatchesExactRial(1501, GatewayMoneyUnit.Toman));
        Assert.False(new GatewayAmount(long.MaxValue, GatewayMoneyUnit.Toman).MatchesExactRial(long.MaxValue, GatewayMoneyUnit.Toman));
        Assert.Throws<InvalidOperationException>(() => GatewayAmount.FromRials(1501, GatewayMoneyUnit.Toman));
    }
}
