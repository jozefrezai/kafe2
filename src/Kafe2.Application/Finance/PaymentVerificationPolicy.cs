using Kafe2.Domain.Trading;

namespace Kafe2.Application.Finance;

public enum BankReplyKind { Pending, Declined, Received, Unknown }
public enum PaymentVerificationDecision { Ignore, WaitForInquiry, DeclineAndRelease, ConfirmOnce, AlreadyConfirmed, ManualReview }

public sealed record PaymentExpectation(string ProviderCode, string RequestReference, string MerchantAccount,
    long GatewayRial, GatewayMoneyUnit GatewayUnit, PaymentState CurrentState, string? ConfirmedProviderReference);
public sealed record VerifiedBankReply(string ProviderCode, string RequestReference, string MerchantAccount,
    BankReplyKind Kind, GatewayAmount? Amount, string? ProviderReference);

public static class PaymentVerificationPolicy
{
    // This method consumes the result of an authenticated server-side inquiry, never callback parameters.
    // ConfirmOnce is an instruction to the transactional writer, not a persisted success on its own.
    public static PaymentVerificationDecision Decide(PaymentExpectation expected, VerifiedBankReply? inquiry)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (expected.GatewayRial <= 0 || string.IsNullOrWhiteSpace(expected.ProviderCode) ||
            string.IsNullOrWhiteSpace(expected.MerchantAccount) || string.IsNullOrWhiteSpace(expected.RequestReference))
            throw new ArgumentException("Invalid external payment expectation.", nameof(expected));
        if (inquiry is null) return PaymentVerificationDecision.WaitForInquiry;
        if (!StringComparer.Ordinal.Equals(inquiry.ProviderCode, expected.ProviderCode) ||
            !StringComparer.Ordinal.Equals(inquiry.RequestReference, expected.RequestReference) ||
            !StringComparer.Ordinal.Equals(inquiry.MerchantAccount, expected.MerchantAccount))
            return PaymentVerificationDecision.Ignore;

        if (inquiry.Kind == BankReplyKind.Received)
        {
            if (inquiry.Amount is not { } amount || !amount.MatchesExactRial(expected.GatewayRial, expected.GatewayUnit) ||
                string.IsNullOrWhiteSpace(inquiry.ProviderReference))
                return PaymentVerificationDecision.ManualReview;
            if (expected.CurrentState == PaymentState.Received)
                return StringComparer.Ordinal.Equals(inquiry.ProviderReference, expected.ConfirmedProviderReference)
                    ? PaymentVerificationDecision.AlreadyConfirmed
                    : PaymentVerificationDecision.ManualReview;
            if (expected.CurrentState == PaymentState.Reversed)
                return PaymentVerificationDecision.ManualReview;
            // Even a late confirmed bank result must be recorded and then reconciled with the booking.
            return PaymentVerificationDecision.ConfirmOnce;
        }
        if (expected.CurrentState is PaymentState.Received or PaymentState.Reversed)
            return PaymentVerificationDecision.ManualReview;
        return inquiry.Kind switch
        {
            BankReplyKind.Declined => PaymentVerificationDecision.DeclineAndRelease,
            BankReplyKind.Pending or BankReplyKind.Unknown => PaymentVerificationDecision.WaitForInquiry,
            _ => PaymentVerificationDecision.ManualReview
        };
    }
}
