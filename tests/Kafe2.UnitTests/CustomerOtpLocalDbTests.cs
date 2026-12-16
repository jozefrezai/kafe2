using System.Collections.Concurrent;
using System.Security.Cryptography;
using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CustomerOtpLocalDbTests
{
    private sealed class CaptureSender : ICustomerCodeSender
    {
        internal ConcurrentDictionary<Guid, string> Codes { get; } = new();
        public Task SendAsync(Guid deliveryId, string destination, string code, CancellationToken cancellationToken)
        {
            // No network implementation; all used destinations are fabricated test inputs.
            Codes.TryAdd(deliveryId, code);
            return Task.CompletedTask;
        }
    }
    private sealed class ExpectedFailureSender : ICustomerCodeSender
    {
        public Task SendAsync(Guid deliveryId, string destination, string code, CancellationToken cancellationToken) =>
            throw new HttpRequestException("synthetic sender failure");
    }

    [LocalDbFact]
    public async Task IssuanceIsRateLimitedAndConcurrentVerificationOnlyConsumesOnce()
    {
        const string number = "+15550100001";
        var key = RandomNumberGenerator.GetBytes(32);
        var sender = new CaptureSender();
        var now = Phase02SqlFixture.Noon;
        var clock = new Phase02SqlFixture.FixedClock(now);

        await using var first = Phase02SqlFixture.Context();
        await using var second = Phase02SqlFixture.Context();
        var issues = await Task.WhenAll(new CustomerOtpCodes(first, clock, sender, key).IssueAsync(number),
            new CustomerOtpCodes(second, clock, sender, key).IssueAsync(number));
        var id = Assert.Single(issues, i => i.Outcome == CustomerCodeSendOutcome.Sent).ChallengeId!.Value;
        Assert.Single(issues, i => i.Outcome == CustomerCodeSendOutcome.Throttled);
        Assert.Single(sender.Codes);

        var code = sender.Codes[id];
        await using var wrongNumber = Phase02SqlFixture.Context();
        Assert.Equal(CustomerCodeVerifyOutcome.Invalid, (await new CustomerOtpCodes(wrongNumber, clock, sender, key)
            .VerifyAsync(id, "+15550100002", code)).Outcome);

        await using var left = Phase02SqlFixture.Context();
        await using var right = Phase02SqlFixture.Context();
        var proofs = await Task.WhenAll(new CustomerOtpCodes(left, clock, sender, key).VerifyAsync(id, number, code),
            new CustomerOtpCodes(right, clock, sender, key).VerifyAsync(id, number, code));
        Assert.Equal(number, Assert.Single(proofs, p => p.Outcome == CustomerCodeVerifyOutcome.Verified).Mobile);
        Assert.Single(proofs, p => p.Outcome == CustomerCodeVerifyOutcome.Invalid);
    }

    [LocalDbFact]
    public async Task WrongCodesAreLimitedAndExactlyFiveMinutesIsExpired()
    {
        const string number = "+15550100003";
        const string other = "+15550100004";
        var key = RandomNumberGenerator.GetBytes(32);
        var sender = new CaptureSender();
        var now = Phase02SqlFixture.Noon;
        var clock = new Phase02SqlFixture.FixedClock(now);
        await using var first = Phase02SqlFixture.Context();
        var id = (await new CustomerOtpCodes(first, clock, sender, key).IssueAsync(number)).ChallengeId!.Value;
        var code = sender.Codes[id];
        var wrong = code == "000000" ? "111111" : "000000";
        for (var i = 0; i < 5; i++)
        {
            await using var db = Phase02SqlFixture.Context();
            var answer = await new CustomerOtpCodes(db, clock, sender, key).VerifyAsync(id, number, wrong);
            Assert.Equal(i == 4 ? CustomerCodeVerifyOutcome.Locked : CustomerCodeVerifyOutcome.Invalid, answer.Outcome);
        }
        await using var locked = Phase02SqlFixture.Context();
        Assert.Equal(CustomerCodeVerifyOutcome.Locked, (await new CustomerOtpCodes(locked, clock, sender, key)
            .VerifyAsync(id, number, code)).Outcome);

        await using var otherIssue = Phase02SqlFixture.Context();
        var otherId = (await new CustomerOtpCodes(otherIssue, clock, sender, key).IssueAsync(other)).ChallengeId!.Value;
        await using var expired = Phase02SqlFixture.Context();
        Assert.Equal(CustomerCodeVerifyOutcome.Expired, (await new CustomerOtpCodes(expired,
            new Phase02SqlFixture.FixedClock(now.AddMinutes(5)), sender, key)
            .VerifyAsync(otherId, other, sender.Codes[otherId])).Outcome);
    }

    [LocalDbFact]
    public async Task FailedDeliveryDoesNotReturnUsableChallenge()
    {
        await using var db = Phase02SqlFixture.Context();
        var sent = await new CustomerOtpCodes(db, new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon),
            new ExpectedFailureSender(), RandomNumberGenerator.GetBytes(32)).IssueAsync("+15550100005");
        Assert.Equal(CustomerCodeSendOutcome.DeliveryNotConfirmed, sent.Outcome);
        Assert.Null(sent.ChallengeId);
    }
}
