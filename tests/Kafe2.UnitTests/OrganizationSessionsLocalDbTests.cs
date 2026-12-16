using System.Text;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class OrganizationSessionsLocalDbTests
{
    [LocalDbFact]
    public async Task StaffRequiresPasswordAndOneUseTotpAndRemovingRoleInvalidatesSession()
    {
        var clock = new Phase02SqlFixture.FixedClock(DateTimeOffset.FromUnixTimeSeconds(59)); // RFC 6238 public test vector
        var crypto = new EphemeralDataProtectionProvider();
        var hasher = new PasswordHasher<KafeUser>();
        var u = new KafeUser { Id = Guid.NewGuid(), NormalizedUserName = "SYNTHETIC-STAFF-MFA", UserName = "synthetic-staff-mfa",
            TwoFactorEnabled = true, SecurityStamp = "synthetic-security-stamp" };
        const string pass = "Only-for-local-MFA-test";
        u.PasswordHash = hasher.HashPassword(u, pass);
        var role = new IdentityRole<Guid> { Id = Guid.NewGuid() };
        var grant = new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = u.Id, RoleId = role.Id };
        await using var seed = Phase02SqlFixture.Context();
        seed.AddRange(u, role, grant);
        await seed.SaveChangesAsync();
        var secret = OrganizationSessions.ProtectProvisionedSecret(crypto, u.Id, Encoding.ASCII.GetBytes("12345678901234567890"));
        await seed.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
            VALUES ({u.Id},{secret},-1,0)
            """);
        await using var bad = Phase02SqlFixture.Context();
        Assert.Equal(OrganizationSignInOutcome.Invalid, (await new OrganizationSessions(bad, clock, crypto, hasher)
            .SignInAsync(u.NormalizedUserName!, "wrong-password", "287082")).Outcome);
        await using var left = Phase02SqlFixture.Context();
        await using var right = Phase02SqlFixture.Context();
        var both = await Task.WhenAll(new OrganizationSessions(left, clock, crypto, hasher).SignInAsync(u.NormalizedUserName!, pass, "287082"),
            new OrganizationSessions(right, clock, crypto, hasher).SignInAsync(u.NormalizedUserName!, pass, "287082"));
        var issued = Assert.Single(both, s => s.Outcome == OrganizationSignInOutcome.Issued);
        Assert.Single(both, s => s.Outcome == OrganizationSignInOutcome.Invalid);
        await using var auth = Phase02SqlFixture.Context();
        Assert.Equal(u.Id, (await new OrganizationSessions(auth, clock, crypto, hasher).AuthenticateAsync(issued.Bearer))!.UserId);
        seed.Remove(grant);
        await seed.SaveChangesAsync();
        await using var revoked = Phase02SqlFixture.Context();
        Assert.Null(await new OrganizationSessions(revoked, clock, crypto, hasher).AuthenticateAsync(issued.Bearer));
        Assert.True(await new OrganizationSessions(revoked, clock, crypto, hasher).RevokeAsync(issued.Bearer));
    }


    [LocalDbFact]
    public async Task InitialOrganizationPairingUsesSingleUseMobileProofAndDoesNotResetExistingFactor()
    {
        const string phone = "+15550109048";
        const string password = "Synthetic-organization-pairing";
        var first = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon);
        var next = new Phase02SqlFixture.FixedClock(first.GetUtcNow().AddSeconds(30));
        var protector = new EphemeralDataProtectionProvider();
        var hasher = new PasswordHasher<KafeUser>();
        var draft = new KafeUser { Id = Guid.NewGuid(), PhoneNumber = phone, PhoneNumberConfirmed = true };
        var role = new IdentityRole<Guid> { Id = Guid.NewGuid() };
        await using var seed = Phase02SqlFixture.Context();
        seed.AddRange(draft, role, new ScopedRoleAssignment { Id = Guid.NewGuid(), RoleId = role.Id, UserId = draft.Id });
        await seed.SaveChangesAsync();
        var sender = new CaptureSender();
        var key = Enumerable.Repeat((byte)44, 32).ToArray();
        await using var proofDb = Phase02SqlFixture.Context();
        var proof = new CustomerOtpCodes(proofDb, first, sender, key);
        var issued = await proof.IssueAsync(phone);
        Assert.Equal(Kafe2.Application.Auth.CustomerCodeSendOutcome.Sent, issued.Outcome);
        await using var initialize = Phase02SqlFixture.Context();
        var begin = await new OrganizationEnrollmentWriter(initialize, first,
            new CustomerOtpCodes(initialize, first, sender, key), protector, hasher)
            .BeginAsync(draft.Id, issued.ChallengeId!.Value, phone, sender.Code!);
        Assert.Equal(EnrollmentOutcome.Begun, begin.Outcome);
        Assert.Equal(32, begin.PairingKey!.Length);
        await using var repeated = Phase02SqlFixture.Context();
        var repeat = await new OrganizationEnrollmentWriter(repeated, first,
            new CustomerOtpCodes(repeated, first, sender, key), protector, hasher)
            .BeginAsync(draft.Id, issued.ChallengeId.Value, phone, sender.Code!);
        Assert.Equal(EnrollmentOutcome.Prohibited, repeat.Outcome);
        Assert.Null(repeat.PairingKey);
        var code = AuthenticatorCode(begin.PairingKey, first.GetUtcNow());
        await using var complete = Phase02SqlFixture.Context();
        var accepted = await new OrganizationEnrollmentWriter(complete, first,
            new CustomerOtpCodes(complete, first, sender, key), protector, hasher)
            .CompleteAsync(draft.Id, begin.RequestId!.Value, "synthetic-pair", password, code);
        Assert.Equal(EnrollmentOutcome.Verified, accepted.Outcome);
        Assert.Null(accepted.PairingKey);
        await using var reuse = Phase02SqlFixture.Context();
        Assert.Equal(OrganizationSignInOutcome.Invalid, (await new OrganizationSessions(reuse, first, protector, hasher)
            .SignInAsync("SYNTHETIC-PAIR", password, code)).Outcome);
        await using var login = Phase02SqlFixture.Context();
        Assert.Equal(OrganizationSignInOutcome.Issued, (await new OrganizationSessions(login, next, protector, hasher)
            .SignInAsync("SYNTHETIC-PAIR", password, AuthenticatorCode(begin.PairingKey, next.GetUtcNow()))).Outcome);
    }

    private sealed class CaptureSender : Kafe2.Application.Auth.ICustomerCodeSender
    {
        public string? Code { get; private set; }
        public Task SendAsync(Guid deliveryId, string destination, string code, CancellationToken cancellationToken)
        { Code=code; return Task.CompletedTask; }
    }

    private static string AuthenticatorCode(string base32, DateTimeOffset now)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int bits = 0, index = 0;
        foreach (var ch in base32)
        {
            bits = bits << 5 | alphabet.IndexOf(ch); index += 5;
            if (index >= 8) { index -= 8; bytes.Add((byte)(bits >> index)); bits &= (1 << index) - 1; }
        }
        var time = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(time, now.ToUnixTimeSeconds() / 30);
        var mac = System.Security.Cryptography.HMACSHA1.HashData(bytes.ToArray(), time);
        return ((System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(mac.AsSpan(mac[^1] & 15, 4)) & int.MaxValue) % 1_000_000)
            .ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }
}
