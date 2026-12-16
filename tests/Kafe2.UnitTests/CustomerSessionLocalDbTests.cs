using System.Security.Cryptography;
using Kafe2.Application.Auth;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CustomerSessionLocalDbTests
{
    private sealed class CaptureCode : ICustomerCodeSender
    {
        internal string Code { get; private set; } = "";
        public Task SendAsync(Guid deliveryId, string destination, string code, CancellationToken cancellationToken)
        {
            Code = code;
            return Task.CompletedTask;
        }
    }

    [LocalDbFact]
    public async Task VerifiedMobileGetsCustomerSessionThatExpiresAndCanBeRevoked()
    {
        var otpKey = RandomNumberGenerator.GetBytes(32);
        var idKey = RandomNumberGenerator.GetBytes(32);
        var sender = new CaptureCode();
        var time = Phase02SqlFixture.Noon;
        var clock = new Phase02SqlFixture.FixedClock(time);
        const string mobile = "+15550100006";

        await using var issue = Phase02SqlFixture.Context();
        var challenge = (await new CustomerOtpCodes(issue, clock, sender, otpKey).IssueAsync(mobile)).ChallengeId!.Value;

        await using var signIn = Phase02SqlFixture.Context();
        var sessions = new CustomerSessions(signIn, clock, new CustomerOtpCodes(signIn, clock, sender, otpKey), idKey);
        var token = await sessions.SignInAsync(challenge, mobile, sender.Code);
        Assert.Equal(CustomerSessionOutcome.Issued, token.Outcome);
        Assert.Equal(time.AddDays(7), token.ExpiresUtc);

        await using var read = Phase02SqlFixture.Context();
        var reader = new CustomerSessions(read, clock, new CustomerOtpCodes(read, clock, sender, otpKey), idKey);
        var valid = await reader.AuthenticateAsync(token.BearerToken);
        Assert.NotNull(valid);
        Assert.NotEqual(Guid.Empty, valid.CustomerId);
        Assert.Null(await reader.AuthenticateAsync(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))));
        await using var expired = Phase02SqlFixture.Context();
        var future = new Phase02SqlFixture.FixedClock(time.AddDays(7));
        Assert.Null(await new CustomerSessions(expired, future, new CustomerOtpCodes(expired, future, sender, otpKey), idKey)
            .AuthenticateAsync(token.BearerToken));
        Assert.True(await reader.RevokeAsync(token.BearerToken));
        Assert.False(await reader.RevokeAsync(token.BearerToken));
        Assert.Null(await reader.AuthenticateAsync(token.BearerToken));
    }

    [LocalDbFact]
    public async Task CustomerTokenDoesNotAuthenticateAnOrganizationalActor()
    {
        var otpKey = RandomNumberGenerator.GetBytes(32);
        var idKey = RandomNumberGenerator.GetBytes(32);
        var sender = new CaptureCode();
        var clock = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon);
        const string mobile = "+15550100007";

        await using var issue = Phase02SqlFixture.Context();
        var challenge = (await new CustomerOtpCodes(issue, clock, sender, otpKey).IssueAsync(mobile)).ChallengeId!.Value;
        await using var signed = Phase02SqlFixture.Context();
        var session = new CustomerSessions(signed, clock, new CustomerOtpCodes(signed, clock, sender, otpKey), idKey);
        var token = await session.SignInAsync(challenge, mobile, sender.Code);
        var actor = await session.AuthenticateAsync(token.BearerToken);
        Assert.NotNull(actor);

        await using var edit = Phase02SqlFixture.Context();
        var role = new IdentityRole<Guid> { Id = Guid.NewGuid() };
        edit.AddRange(role, new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = actor.CustomerId, RoleId = role.Id });
        await edit.SaveChangesAsync();
        Assert.Null(await session.AuthenticateAsync(token.BearerToken));
    }
}
