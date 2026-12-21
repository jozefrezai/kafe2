using System.Security.Cryptography;
using Kafe2.Application.Auth;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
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
    public async Task AccountCreationAuditIsCommittedOnceAndDoesNotTreatRepeatLoginAsRegistration()
    {
        var otpKey = RandomNumberGenerator.GetBytes(32);
        var identityKey = RandomNumberGenerator.GetBytes(32);
        var sender = new CaptureCode();
        var now = Phase02SqlFixture.Noon;
        const string mobile = "+15550100008";
        var firstClock = new Phase02SqlFixture.FixedClock(now);
        var laterClock = new Phase02SqlFixture.FixedClock(now.AddMinutes(2));
        await using var verify = Phase02SqlFixture.Context();

        await using var firstOtp = Phase02SqlFixture.Context();
        var firstChallenge = (await new CustomerOtpCodes(firstOtp, firstClock, sender, otpKey)
            .IssueAsync(mobile)).ChallengeId!.Value;
        await using var firstSignIn = Phase02SqlFixture.Context();
        var first = new CustomerSessions(firstSignIn, firstClock, new CustomerOtpCodes(firstSignIn, firstClock, sender, otpKey), identityKey);
        var firstCode = sender.Code;
        var issued = await first.SignInAsync(firstChallenge, mobile, firstCode);
        Assert.Equal(CustomerSessionOutcome.Issued, issued.Outcome);
        var principal = await first.AuthenticateAsync(issued.BearerToken);
        Assert.NotNull(principal);

        await using var replayDb = Phase02SqlFixture.Context();
        var replay = new CustomerSessions(replayDb, firstClock, new CustomerOtpCodes(replayDb, firstClock, sender, otpKey), identityKey);
        Assert.Equal(CustomerSessionOutcome.VerificationFailed, (await replay.SignInAsync(firstChallenge, mobile, firstCode)).Outcome);

        await using var againOtp = Phase02SqlFixture.Context();
        var againChallenge = (await new CustomerOtpCodes(againOtp, laterClock, sender, otpKey)
            .IssueAsync(mobile)).ChallengeId!.Value;
        await using var againDb = Phase02SqlFixture.Context();
        var again = new CustomerSessions(againDb, laterClock, new CustomerOtpCodes(againDb, laterClock, sender, otpKey), identityKey);
        var next = await again.SignInAsync(againChallenge, mobile, sender.Code);
        Assert.Equal(CustomerSessionOutcome.Issued, next.Outcome);
        Assert.Equal(principal.CustomerId, (await again.AuthenticateAsync(next.BearerToken))?.CustomerId);

        var audit = await verify.Set<AuditRecord>().SingleAsync(x => x.TargetId == principal.CustomerId &&
            x.Action == CustomerSessions.RegistrationAuditAction && x.TargetKind == CustomerSessions.RegistrationAuditKind);
        Assert.Equal(now, audit.RecordedUtc);
        Assert.Null(audit.ActorId);
        Assert.Null(audit.BranchId);
        Assert.Null(audit.ReasonCode);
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
