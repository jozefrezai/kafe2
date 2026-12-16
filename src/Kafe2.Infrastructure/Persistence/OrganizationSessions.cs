using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum OrganizationSignInOutcome { Invalid, Prohibited, Locked, Issued }
public sealed record OrganizationSignInResult(OrganizationSignInOutcome Outcome, string? Bearer = null, DateTimeOffset? ExpiresUtc = null);
public sealed record OrganizationSessionPrincipal(Guid UserId, DateTimeOffset ExpiresUtc)
{
    public const string AuthenticationScope = "organization-mfa";
}

/// <summary>Separate organization credentials and sessions; no customer OTP can mint an organization session.</summary>
public sealed class OrganizationSessions(KafeDbContext db, TimeProvider clock, IDataProtectionProvider protection,
    IPasswordHasher<KafeUser> passwordHasher)
{
    private sealed class Factor
    {
        public byte[] ProtectedSecret { get; set; } = [];
        public long LastCounter { get; set; }
        public int FailedCount { get; set; }
        public DateTimeOffset? LockedUntilUtc { get; set; }
    }

    // Intended only for trusted provisioning after authenticator pairing is confirmed.
    public static byte[] ProtectProvisionedSecret(IDataProtectionProvider provider, Guid user, byte[] secret)
    {
        if (user == Guid.Empty || secret is not { Length: >=20 and <=64 }) throw new ArgumentException("Invalid TOTP enrollment.");
        return provider.CreateProtector("KAFE2", "organization-totp", "v1", user.ToString("N")).Protect(secret);
    }

    public async Task<OrganizationSignInResult> SignInAsync(string normalizedUserName, string password, string otp, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(normalizedUserName) || normalizedUserName.Length > 256 || password is not { Length: >=1 and <=256 } ||
            otp is not { Length: 6 } || !otp.All(char.IsAsciiDigit))
            return new(OrganizationSignInOutcome.Invalid);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh organization sign-in context.");
        var uid = await db.Users.AsNoTracking().Where(u => u.NormalizedUserName == normalizedUserName)
            .Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
        if (uid is null) return new(OrganizationSignInOutcome.Prohibited);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", uid.Value, ct)) return new(OrganizationSignInOutcome.Prohibited);
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == uid, ct);
        var now = clock.GetUtcNow();
        if (user.NormalizedUserName != normalizedUserName || user.PasswordHash is not { Length: >0 } hash ||
            user.SecurityStamp is not { Length: >0 and <=450 } stamp || !user.TwoFactorEnabled || user.LockoutEnd > now ||
            !await Organizational(uid.Value, ct))
            return new(OrganizationSignInOutcome.Prohibited);
        var mfa = await db.Database.SqlQuery<Factor>($"""
            SELECT ProtectedSecret,LastCounter,FailedCount,LockedUntilUtc FROM dbo.OrganizationMfa WHERE UserId={uid.Value}
            """).SingleOrDefaultAsync(ct);
        if (mfa is null) return new(OrganizationSignInOutcome.Prohibited);
        if (mfa.LockedUntilUtc > now) return new(OrganizationSignInOutcome.Locked);

        long matching = -1;
        if (passwordHasher.VerifyHashedPassword(user, hash, password) != PasswordVerificationResult.Failed)
        {
            byte[] secret;
            try { secret = protection.CreateProtector("KAFE2", "organization-totp", "v1", uid.Value.ToString("N")).Unprotect(mfa.ProtectedSecret); }
            catch (CryptographicException) { return new(OrganizationSignInOutcome.Prohibited); }
            try { matching = VerifyCounter(secret, otp, now, mfa.LastCounter); }
            finally { CryptographicOperations.ZeroMemory(secret); }
        }
        if (matching < 0)
        {
            var attempts = (mfa.LockedUntilUtc.HasValue ? 0 : mfa.FailedCount) + 1;
            var locked = attempts >= 5 ? (DateTimeOffset?)now.AddMinutes(15) : null;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.OrganizationMfa SET FailedCount={attempts},LockedUntilUtc={locked} WHERE UserId={uid.Value}
                """, ct);
            await tx.CommitAsync(ct);
            return new(locked is not null ? OrganizationSignInOutcome.Locked : OrganizationSignInOutcome.Invalid);
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var digest = Digest(token);
        var expires = now.AddHours(8);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.OrganizationMfa SET LastCounter={matching},FailedCount=0,LockedUntilUtc=NULL WHERE UserId={uid.Value};
            INSERT dbo.OrganizationSessions (Id,UserId,TokenHash,SecurityStamp,IssuedUtc,ExpiresUtc)
            VALUES ({Guid.NewGuid()},{uid.Value},{digest},{stamp},{now},{expires});
            """, ct);
        await tx.CommitAsync(ct);
        return new(OrganizationSignInOutcome.Issued, token, expires);
    }

    public async Task<OrganizationSessionPrincipal?> AuthenticateAsync(string? bearer, CancellationToken ct = default)
    {
        if (!TokenShape(bearer)) return null;
        var hash = Digest(bearer!); var now = clock.GetUtcNow();
        var principal = await db.Database.SqlQuery<OrganizationSessionPrincipal>($"""
            SELECT s.UserId,s.ExpiresUtc FROM dbo.OrganizationSessions s JOIN dbo.AspNetUsers u ON u.Id=s.UserId
            JOIN dbo.OrganizationMfa m ON m.UserId=s.UserId
            WHERE s.TokenHash={hash} AND s.RevokedUtc IS NULL AND s.ExpiresUtc>{now} AND
              s.SecurityStamp=u.SecurityStamp AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
            """).SingleOrDefaultAsync(ct);
        return principal is not null && await Organizational(principal.UserId, ct) ? principal : null;
    }

    public async Task<bool> RevokeAsync(string? bearer, CancellationToken ct = default)
    {
        if (!TokenShape(bearer)) return false;
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.OrganizationSessions SET RevokedUtc={clock.GetUtcNow()} WHERE TokenHash={Digest(bearer!)} AND RevokedUtc IS NULL
            """, ct) == 1;
    }

    private async Task<bool> Organizational(Guid user, CancellationToken ct) =>
        await db.Set<IdentityUserRole<Guid>>().AnyAsync(r => r.UserId == user, ct) ||
        await db.Set<ScopedRoleAssignment>().AnyAsync(r => r.UserId == user, ct) ||
        await db.Businesses.AnyAsync(b => b.OwnerId == user || b.RecruitedById == user, ct);
    private static bool TokenShape(string? token) => token is { Length: 64 } && token.All(char.IsAsciiHexDigit);
    private static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Convert.FromHexString(token)));

    // RFC 6238, default 30-second step, six digits. Only one past step; never accept a generated value again.
    internal static long VerifyCounter(ReadOnlySpan<byte> key, string supplied, DateTimeOffset now, long last)
    {
        if (key.Length < 20) return -1;
        var current = now.ToUnixTimeSeconds() / 30;
        Span<byte> data = stackalloc byte[8];
        Span<byte> candidate = stackalloc byte[6];
        Span<byte> actual = stackalloc byte[6];
        for (var i = 0; i < actual.Length; i++) actual[i] = (byte)supplied[i];
        for (var counter = current; counter >= Math.Max(0, current - 1); counter--)
        {
            if (counter <= last) break;
            BinaryPrimitives.WriteInt64BigEndian(data, counter);
            var mac = HMACSHA1.HashData(key, data);
            var offset = mac[^1] & 15;
            var code = (BinaryPrimitives.ReadInt32BigEndian(mac.AsSpan(offset, 4)) & int.MaxValue) % 1_000_000;
            for (int i = 5; i >= 0; i--) { candidate[i] = (byte)('0' + code % 10); code /= 10; }
            if (CryptographicOperations.FixedTimeEquals(candidate, actual)) return counter;
        }
        return -1;
    }
}