namespace Kafe2.Application.Auth;

/// <summary>Implement only with an authorized provider. Tests use fabricated destinations.</summary>
public interface ICustomerCodeSender
{
    Task SendAsync(Guid deliveryId, string destination, string code, CancellationToken cancellationToken);
}

public enum CustomerCodeSendOutcome { Sent, Throttled, DeliveryNotConfirmed, Invalid }
public enum CustomerCodeVerifyOutcome { Verified, Invalid, Expired, Locked }
public readonly record struct CustomerCodeIssue(CustomerCodeSendOutcome Outcome, Guid? ChallengeId);
public readonly record struct VerifiedMobile(CustomerCodeVerifyOutcome Outcome, string? Mobile);
