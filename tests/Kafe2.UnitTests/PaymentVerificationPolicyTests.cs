using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class PaymentVerificationPolicyTests
{
    private static PaymentExpectation Expected(PaymentState state = PaymentState.Verifying, string? known = null) =>
        new("test-bank", "request-1", "test-merchant", 500_000, GatewayMoneyUnit.Toman, state, known);
    private static VerifiedBankReply Received() =>
        new("test-bank", "request-1", "test-merchant", BankReplyKind.Received, new(50_000, GatewayMoneyUnit.Toman), "trace-1");

    [Fact]
    public void CallbackCannotConfirmWithoutServerInquiryAndIdentityMatch()
    {
        Assert.Equal(PaymentVerificationDecision.WaitForInquiry, PaymentVerificationPolicy.Decide(Expected(), null));
        Assert.Equal(PaymentVerificationDecision.Ignore, PaymentVerificationPolicy.Decide(Expected(), Received() with { MerchantAccount = "another-merchant" }));
        Assert.Equal(PaymentVerificationDecision.Ignore, PaymentVerificationPolicy.Decide(Expected(), Received() with { RequestReference = "request-2" }));
        Assert.Equal(PaymentVerificationDecision.Ignore, PaymentVerificationPolicy.Decide(Expected(), Received() with { ProviderCode = "another-bank" }));
    }
    [Fact]
    public void MatchingBankAmountAndUnitAreBothMandatory()
    {
        Assert.Equal(PaymentVerificationDecision.ConfirmOnce, PaymentVerificationPolicy.Decide(Expected(), Received()));
        Assert.Equal(PaymentVerificationDecision.ManualReview, PaymentVerificationPolicy.Decide(Expected(), Received() with { Amount = new(50_001, GatewayMoneyUnit.Toman) }));
        Assert.Equal(PaymentVerificationDecision.ManualReview, PaymentVerificationPolicy.Decide(Expected(), Received() with { Amount = new(500_000, GatewayMoneyUnit.Rial) }));
        Assert.Equal(PaymentVerificationDecision.ManualReview, PaymentVerificationPolicy.Decide(Expected(), Received() with { ProviderReference = null }));
    }
    [Fact]
    public void RepeatedOrConflictingBankResultCannotRecordFundsTwice()
    {
        var posted = Expected(PaymentState.Received, "trace-1");
        Assert.Equal(PaymentVerificationDecision.AlreadyConfirmed, PaymentVerificationPolicy.Decide(posted, Received()));
        Assert.Equal(PaymentVerificationDecision.ManualReview, PaymentVerificationPolicy.Decide(posted, Received() with { ProviderReference = "trace-conflict" }));
        Assert.Equal(PaymentVerificationDecision.ManualReview, PaymentVerificationPolicy.Decide(posted, Received() with { Kind = BankReplyKind.Declined }));
    }
    [Fact]
    public void OnlyDefinitiveDeclineCanReleaseAndLateCreditStillNeedsReconciliation()
    {
        Assert.Equal(PaymentVerificationDecision.WaitForInquiry, PaymentVerificationPolicy.Decide(Expected(), Received() with { Kind = BankReplyKind.Unknown }));
        Assert.Equal(PaymentVerificationDecision.DeclineAndRelease, PaymentVerificationPolicy.Decide(Expected(), Received() with { Kind = BankReplyKind.Declined }));
        Assert.Equal(PaymentVerificationDecision.ConfirmOnce, PaymentVerificationPolicy.Decide(Expected(PaymentState.Declined), Received()));
    }
}
