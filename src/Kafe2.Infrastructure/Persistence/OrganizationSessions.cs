using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum OrganizationPortalRole { Manager = 1, Marketer, Owner }
public enum OrganizationSignInOutcome { Invalid, Prohibited, Locked, Issued }
public sealed record OrganizationSignInResult(OrganizationSignInOutcome Outcome, string? Bearer = null, DateTimeOffset? ExpiresUtc = null)
{
    public OrganizationPortalRole? SinglePortal { get; init; }
}
public sealed record OrganizationSessionSummary(DateTimeOffset IssuedUtc, DateTimeOffset ExpiresUtc, bool IsCurrent);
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

    public Task<OrganizationSignInResult> SignInAsync(string normalizedUserName, string password, string otp, CancellationToken ct = default)
        => SignInCoreAsync(normalizedUserName, password, otp, null, ct);

    public Task<OrganizationSignInResult> SignInForPortalAsync(string normalizedUserName, string password, string otp,
        OrganizationPortalRole requiredRole, CancellationToken ct = default)
        => SignInCoreAsync(normalizedUserName, password, otp, requiredRole, ct);

    public async Task<OrganizationSessionPrincipal?> AuthenticateForPortalAsync(string? bearer,
        OrganizationPortalRole requiredRole, CancellationToken ct = default)
    {
        var principal = await AuthenticateAsync(bearer, ct);
        return principal is not null && await HasPortalAccessAsync(principal.UserId, requiredRole, ct) ? principal : null;
    }

    public Task<OrganizationSignInResult> SignInForSinglePortalAsync(string normalizedUserName, string password,
        string otp, CancellationToken ct = default)
        => SignInCoreAsync(normalizedUserName, password, otp, null, ct, singlePortal: true);

    private async Task<OrganizationSignInResult> SignInCoreAsync(string normalizedUserName, string password, string otp,
        OrganizationPortalRole? requiredRole, CancellationToken ct, bool singlePortal = false)
    {
        if (string.IsNullOrWhiteSpace(normalizedUserName) || normalizedUserName.Length > 256 || password is not { Length: >=1 and <=256 } ||
            otp is not { Length: 6 } || !otp.All(char.IsAsciiDigit))
            return new(OrganizationSignInOutcome.Invalid);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh organization sign-in context.");
        var uid = await db.Users.AsNoTracking().Where(u => u.NormalizedUserName == normalizedUserName)
            .Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
        if (uid is null) return new(OrganizationSignInOutcome.Prohibited);
        await using var tx = await db.Database.BeginTransactionAsync(singlePortal ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", uid.Value, ct)) return new(OrganizationSignInOutcome.Prohibited);
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == uid, ct);
        var now = clock.GetUtcNow();
        if (user.NormalizedUserName != normalizedUserName || user.PasswordHash is not { Length: >0 } hash ||
            user.SecurityStamp is not { Length: >0 and <=450 } stamp || !user.TwoFactorEnabled || user.LockoutEnd > now ||
            (!await Organizational(uid.Value, ct) || (requiredRole is { } role && !await HasPortalAccessAsync(uid.Value, role, ct))))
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

        OrganizationPortalRole? selected = null;
        if (singlePortal)
        {
            // Resolve only after both factors, before consuming the counter or issuing any session.
            foreach (var candidate in Enum.GetValues<OrganizationPortalRole>())
            {
                if (!await HasPortalAccessAsync(uid.Value, candidate, ct)) continue;
                if (selected.HasValue) return new(OrganizationSignInOutcome.Prohibited);
                selected = candidate;
            }
            if (!selected.HasValue) return new(OrganizationSignInOutcome.Prohibited);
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
        return new(OrganizationSignInOutcome.Issued, token, expires) { SinglePortal = selected };
    }

    // Provisioning is out-of-band. Match a password-independent, high-entropy backup code
    // and a fresh authenticator code before changing a protected organization account.
    public async Task<bool> RecoverPortalPasswordAsync(string normalizedUserName, string backupCode, string otp,
        string newPassword, OrganizationPortalRole role, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(normalizedUserName) || normalizedUserName.Length > 256 ||
            !TokenShape(backupCode) || otp is not { Length: 6 } || !otp.All(char.IsAsciiDigit) ||
            newPassword is not { Length: >=14 and <=128 } || string.IsNullOrWhiteSpace(newPassword))
            return false;
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh organization recovery context.");

        var uid = await db.Users.AsNoTracking().Where(u => u.NormalizedUserName == normalizedUserName)
            .Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
        if (uid is null) return false;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", uid.Value, ct)) return false;
        var user = await db.Users.SingleAsync(u => u.Id == uid.Value, ct);
        var now = clock.GetUtcNow();
        if (user.NormalizedUserName != normalizedUserName || !user.TwoFactorEnabled || user.LockoutEnd > now ||
            !await HasPortalAccessAsync(uid.Value, role, ct))
            return false;

        var backup = await db.Set<IdentityUserToken<Guid>>().SingleOrDefaultAsync(t => t.UserId == uid.Value &&
            t.LoginProvider == "KAFE2.Organization" && t.Name == "PasswordRecovery.v1", ct);
        if (!TokenShape(backup?.Value) ||
            !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(backup!.Value!), Convert.FromHexString(Digest(backupCode))))
            return false;
        var mfa = await db.Database.SqlQuery<Factor>($"""
            SELECT ProtectedSecret,LastCounter,FailedCount,LockedUntilUtc FROM dbo.OrganizationMfa WHERE UserId={uid.Value}
            """).SingleOrDefaultAsync(ct);
        if (mfa is null || mfa.LockedUntilUtc > now) return false;
        byte[] secret;
        try { secret = protection.CreateProtector("KAFE2", "organization-totp", "v1", uid.Value.ToString("N")).Unprotect(mfa.ProtectedSecret); }
        catch (CryptographicException) { return false; }
        long matching;
        try { matching = VerifyCounter(secret, otp, now, mfa.LastCounter); }
        finally { CryptographicOperations.ZeroMemory(secret); }
        if (matching < 0)
        {
            var attempts = (mfa.LockedUntilUtc.HasValue ? 0 : mfa.FailedCount) + 1;
            var locked = attempts >= 5 ? (DateTimeOffset?)now.AddMinutes(15) : null;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.OrganizationMfa SET FailedCount={attempts},LockedUntilUtc={locked} WHERE UserId={uid.Value}
                """, ct);
            await tx.CommitAsync(ct);
            return false;
        }
        if (user.PasswordHash is { Length: >0 } currentHash &&
            passwordHasher.VerifyHashedPassword(user, currentHash, newPassword) != PasswordVerificationResult.Failed)
            return false;

        user.PasswordHash = passwordHasher.HashPassword(user, newPassword);
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        db.Remove(backup!);
        db.Add(new AuditRecord
        {
            Id = Guid.NewGuid(), ActorId = uid.Value, CorrelationId = Guid.NewGuid(), TargetId = uid.Value,
            Action = "Organization.PasswordRecovered", TargetKind = "Account", RecordedUtc = now
        });
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.OrganizationMfa SET LastCounter={matching},FailedCount=0,LockedUntilUtc=NULL WHERE UserId={uid.Value};
            UPDATE dbo.OrganizationSessions SET RevokedUtc={now} WHERE UserId={uid.Value} AND RevokedUtc IS NULL;
            """, ct);
        await tx.CommitAsync(ct);
        return true;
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

    /// <summary>List only this authenticated account's active sessions; never disclose a token or a user ID.</summary>
    public async Task<IReadOnlyList<OrganizationSessionSummary>?> ListActiveAsync(string? currentBearer, CancellationToken ct = default)
    {
        if (await AuthenticateAsync(currentBearer, ct) is not { } principal) return null;
        var current = Digest(currentBearer!);
        var now = clock.GetUtcNow();
        return await db.Database.SqlQuery<OrganizationSessionSummary>($"""
            SELECT TOP (50) s.IssuedUtc,s.ExpiresUtc,CAST(CASE WHEN s.TokenHash={current} THEN 1 ELSE 0 END AS bit) AS IsCurrent
            FROM dbo.OrganizationSessions s JOIN dbo.AspNetUsers u ON u.Id=s.UserId
            WHERE s.UserId={principal.UserId} AND s.RevokedUtc IS NULL AND s.ExpiresUtc>{now}
              AND s.SecurityStamp=u.SecurityStamp AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
            ORDER BY CASE WHEN s.TokenHash={current} THEN 0 ELSE 1 END,s.IssuedUtc DESC,s.Id
            """).ToListAsync(ct);
    }

    // Revocation ends access without erasing the time of a successful sign-in.
    public async Task<DateTimeOffset?> LastSuccessfulLoginAsync(string? currentBearer, CancellationToken ct = default)
    {
        if (await AuthenticateAsync(currentBearer, ct) is not { } principal) return null;
        return await db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT MAX(IssuedUtc) AS [Value] FROM dbo.OrganizationSessions WHERE UserId={principal.UserId}
            """).SingleAsync(ct);
    }

    /// <summary>Revoke other sessions for the authenticated account, preserving the calling session.</summary>
    public async Task<int?> RevokeOthersAsync(string? currentBearer, CancellationToken ct = default)
    {
        if (await AuthenticateAsync(currentBearer, ct) is not { } principal) return null;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", principal.UserId, ct) ||
            (await AuthenticateAsync(currentBearer, ct))?.UserId != principal.UserId) return null;
        var now = clock.GetUtcNow();
        var current = Digest(currentBearer!);
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE s SET RevokedUtc={now}
            FROM dbo.OrganizationSessions s JOIN dbo.AspNetUsers u ON u.Id=s.UserId
            WHERE s.UserId={principal.UserId} AND s.TokenHash<>{current} AND s.RevokedUtc IS NULL AND s.ExpiresUtc>{now}
              AND s.SecurityStamp=u.SecurityStamp AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
              AND EXISTS (SELECT 1 FROM dbo.OrganizationSessions caller WHERE caller.UserId=s.UserId
                AND caller.TokenHash={current} AND caller.RevokedUtc IS NULL AND caller.ExpiresUtc>{now}
                AND caller.SecurityStamp=u.SecurityStamp)
            """, ct);
        await tx.CommitAsync(ct);
        return changed;
    }

    public async Task<bool> RevokeAsync(string? bearer, CancellationToken ct = default)
    {
        if (!TokenShape(bearer)) return false;
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.OrganizationSessions SET RevokedUtc={clock.GetUtcNow()} WHERE TokenHash={Digest(bearer!)} AND RevokedUtc IS NULL
            """, ct) == 1;
    }

    public async Task<IReadOnlyList<OrganizationPortalRole>?> ListPortalRolesAsync(string? currentBearer,
        OrganizationPortalRole currentRole, CancellationToken ct = default)
    {
        if (await AuthenticateForPortalAsync(currentBearer, currentRole, ct) is not { } principal) return null;
        var allowed = new List<OrganizationPortalRole>();
        foreach (var role in Enum.GetValues<OrganizationPortalRole>())
            if (role != currentRole && await HasPortalAccessAsync(principal.UserId, role, ct))
                allowed.Add(role);
        return allowed;
    }

    // Portal eligibility is not a grant to any branch; operation-specific authorization is still required.
    private Task<bool> HasPortalAccessAsync(Guid actor, OrganizationPortalRole role, CancellationToken ct)
    {
        if (role == OrganizationPortalRole.Owner)
            return (from branch in db.Branches
                    join business in db.Businesses on branch.BusinessId equals business.Id
                    where business.OwnerId == actor && branch.OwnerAcceptance == ReviewState.Accepted
                    select branch.Id).AnyAsync(ct);
        var permission = role switch
        {
            OrganizationPortalRole.Manager => "Branch.Admission",
            OrganizationPortalRole.Marketer => "Branch.RegisterMarketer",
            _ => null
        };
        if (permission is null) return Task.FromResult(false);
        return (from assignment in db.Set<ScopedRoleAssignment>()
                join grant in db.Set<RolePermission>() on assignment.RoleId equals grant.RoleId
                where assignment.UserId == actor && grant.PermissionKey == permission
                  && (assignment.BranchId == null || db.Branches.Any(b => b.Id == assignment.BranchId))
                  && (assignment.CityId == null || db.Cities.Any(c => c.Id == assignment.CityId))
                select assignment.Id).AnyAsync(ct);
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