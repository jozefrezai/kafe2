using System.Buffers.Binary;
using System.Data;
using System.Diagnostics.CodeAnalysis;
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

    // Normal callers cannot enter the untyped legacy path, even if they are eligible for multiple roles.
    public static bool IsPortalBearer([NotNullWhen(true)] string? bearer, OrganizationPortalRole role) =>
        OrganizationPortalBearer.HasPortalShape(bearer, role);

    public static bool TryPortalBearerDigest(string? bearer, OrganizationPortalRole role, [NotNullWhen(true)] out string? digest) =>
        OrganizationPortalBearer.TryPortalDigest(bearer, role, out digest);

    // Normal transactional adapters must use the same scoped DbContext as session reads.
    internal bool UsesContext(KafeDbContext context) => ReferenceEquals(db, context);

    public Task<OrganizationSessionPrincipal?> AuthenticateForPortalAsync(string? bearer,
        OrganizationPortalRole requiredRole, CancellationToken ct = default) =>
        TryPortalBearerDigest(bearer, requiredRole, out var hash)
            ? AuthenticateByHashAsync(hash!, requiredRole, ct)
            : Task.FromResult<OrganizationSessionPrincipal?>(null);

    public Task<OrganizationSignInResult> SignInForSinglePortalAsync(string normalizedUserName, string password,
        string otp, CancellationToken ct = default)
        => SignInCoreAsync(normalizedUserName, password, otp, null, ct, singlePortal: true);

    private async Task<OrganizationSignInResult> SignInCoreAsync(string normalizedUserName, string password, string otp,
        OrganizationPortalRole? requiredRole, CancellationToken ct, bool singlePortal = false)
    {
        if (string.IsNullOrWhiteSpace(normalizedUserName) || normalizedUserName.Length > 256 || password is not { Length: >=1 and <=256 } ||
            otp is not { Length: 6 } || !otp.All(char.IsAsciiDigit) ||
            (requiredRole.HasValue && !Enum.IsDefined(requiredRole.Value)))
            return new(OrganizationSignInOutcome.Invalid);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh organization sign-in context.");
        var uid = await db.Users.AsNoTracking().Where(u => u.NormalizedUserName == normalizedUserName)
            .Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
        if (uid is null) return new(OrganizationSignInOutcome.Prohibited);
        // Preserve the actual role eligibility observation until a typed session is issued.
        await using var tx = await db.Database.BeginTransactionAsync(singlePortal || requiredRole.HasValue
            ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted, ct);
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

        var boundRole = selected ?? requiredRole;
        if (boundRole is { } portal && !await HasPortalAccessAsync(uid.Value, portal, ct))
            return new(OrganizationSignInOutcome.Prohibited);
        // Only the explicit legacy SignInAsync (sandbox/private profiles) receives a raw token.
        var token = boundRole is { } issuedRole
            ? OrganizationPortalBearer.Issue(issuedRole)
            : Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string digest;
        if (boundRole is { } digestRole)
        {
            if (!TryPortalBearerDigest(token, digestRole, out var typedHash))
                throw new InvalidOperationException("Invalid server-issued organization bearer.");
            digest = typedHash!;
        }
        else digest = Digest(token);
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
    /// <summary>Legacy raw-only authentication for isolated generic/sandbox profiles.</summary>
    public Task<OrganizationSessionPrincipal?> AuthenticateAsync(string? bearer, CancellationToken ct = default) =>
        TokenShape(bearer) ? AuthenticateByHashAsync(Digest(bearer!), null, ct)
            : Task.FromResult<OrganizationSessionPrincipal?>(null);

    // This private boundary receives a digest only from a strict role-typed or explicit legacy wrapper.
    private async Task<OrganizationSessionPrincipal?> AuthenticateByHashAsync(string hash,
        OrganizationPortalRole? role, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var principal = await db.Database.SqlQuery<OrganizationSessionPrincipal>($"""
            SELECT s.UserId,s.ExpiresUtc FROM dbo.OrganizationSessions s JOIN dbo.AspNetUsers u ON u.Id=s.UserId
            JOIN dbo.OrganizationMfa m ON m.UserId=s.UserId
            WHERE s.TokenHash={hash} AND s.RevokedUtc IS NULL AND s.ExpiresUtc>{now} AND
              s.SecurityStamp=u.SecurityStamp AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
            """).SingleOrDefaultAsync(ct);
        return principal is not null && await Organizational(principal.UserId, ct) &&
            (role is null || await HasPortalAccessAsync(principal.UserId, role.Value, ct)) &&
            principal.ExpiresUtc > clock.GetUtcNow() ? principal : null;
    }

    private async Task<bool> SameCurrentAsync(string hash, OrganizationPortalRole? role,
        OrganizationSessionPrincipal initial, CancellationToken ct) =>
        await AuthenticateByHashAsync(hash, role, ct) is { } latest && latest == initial &&
        initial.ExpiresUtc > clock.GetUtcNow();

    /// <summary>List the authenticated account's active sessions; exact caller marked, no tokens or IDs.</summary>
    public Task<IReadOnlyList<OrganizationSessionSummary>?> ListActiveAsync(string? currentBearer, CancellationToken ct = default) =>
        TokenShape(currentBearer) ? ListActiveByHashAsync(Digest(currentBearer!), null, ct)
            : Task.FromResult<IReadOnlyList<OrganizationSessionSummary>?>(null);

    /// <summary>Role-authenticated caller; list deliberately covers this same account across roles.</summary>
    public Task<IReadOnlyList<OrganizationSessionSummary>?> ListActiveForPortalAsync(string? currentBearer,
        OrganizationPortalRole role, CancellationToken ct = default) =>
        TryPortalBearerDigest(currentBearer, role, out var hash) ? ListActiveByHashAsync(hash!, role, ct)
            : Task.FromResult<IReadOnlyList<OrganizationSessionSummary>?>(null);

    private async Task<IReadOnlyList<OrganizationSessionSummary>?> ListActiveByHashAsync(string current,
        OrganizationPortalRole? role, CancellationToken ct)
    {
        if (await AuthenticateByHashAsync(current, role, ct) is not { } principal) return null;
        var now = clock.GetUtcNow();
        var rows = await db.Database.SqlQuery<OrganizationSessionSummary>($"""
            SELECT TOP (50) s.IssuedUtc,s.ExpiresUtc,CAST(CASE WHEN s.TokenHash={current} THEN 1 ELSE 0 END AS bit) AS IsCurrent
            FROM dbo.OrganizationSessions s JOIN dbo.AspNetUsers u ON u.Id=s.UserId
            WHERE s.UserId={principal.UserId} AND s.RevokedUtc IS NULL AND s.ExpiresUtc>{now}
              AND s.SecurityStamp=u.SecurityStamp AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
            ORDER BY CASE WHEN s.TokenHash={current} THEN 0 ELSE 1 END,s.IssuedUtc DESC,s.Id
            """).ToListAsync(ct);
        return rows.Count(s => s.IsCurrent) == 1 && await SameCurrentAsync(current, role, principal, ct) ? rows : null;
    }

    // Revocation ends access without erasing the time of a successful sign-in.
    public Task<DateTimeOffset?> LastSuccessfulLoginAsync(string? currentBearer, CancellationToken ct = default) =>
        TokenShape(currentBearer) ? LastSuccessfulLoginByHashAsync(Digest(currentBearer!), null, ct)
            : Task.FromResult<DateTimeOffset?>(null);

    public Task<DateTimeOffset?> LastSuccessfulLoginForPortalAsync(string? currentBearer,
        OrganizationPortalRole role, CancellationToken ct = default) =>
        TryPortalBearerDigest(currentBearer, role, out var hash) ? LastSuccessfulLoginByHashAsync(hash!, role, ct)
            : Task.FromResult<DateTimeOffset?>(null);

    private async Task<DateTimeOffset?> LastSuccessfulLoginByHashAsync(string current,
        OrganizationPortalRole? role, CancellationToken ct)
    {
        if (await AuthenticateByHashAsync(current, role, ct) is not { } principal) return null;
        var last = await db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT MAX(IssuedUtc) AS [Value] FROM dbo.OrganizationSessions WHERE UserId={principal.UserId}
            """).SingleAsync(ct);
        return await SameCurrentAsync(current, role, principal, ct) ? last : null;
    }

    /// <summary>Revoke other sessions for the authenticated account, preserving the exact caller.</summary>
    public Task<int?> RevokeOthersAsync(string? currentBearer, CancellationToken ct = default) =>
        TokenShape(currentBearer) ? RevokeOthersByHashAsync(Digest(currentBearer!), null, ct)
            : Task.FromResult<int?>(null);

    /// <summary>Account-wide revocation intentionally crosses roles, except the exact role-authenticated caller.</summary>
    public Task<int?> RevokeOthersForPortalAsync(string? currentBearer,
        OrganizationPortalRole role, CancellationToken ct = default) =>
        TryPortalBearerDigest(currentBearer, role, out var hash) ? RevokeOthersByHashAsync(hash!, role, ct)
            : Task.FromResult<int?>(null);

    // Trusted application-only window supplied after protected action evidence verification.
    // These are never HTTP-bound timestamps. No generic behavior changes.
    private sealed record InitialActionWindow(DateTimeOffset Issued,DateTimeOffset Expires,DateTimeOffset SessionExpires,DateTimeOffset LeaseExpires)
    {
        internal bool Fresh(DateTimeOffset now,DateTimeOffset? actualSessionExpiry=null)=>
            now.Offset==TimeSpan.Zero&&Issued.Offset==TimeSpan.Zero&&Expires.Offset==TimeSpan.Zero&&
            SessionExpires.Offset==TimeSpan.Zero&&LeaseExpires.Offset==TimeSpan.Zero&&
            Issued<=now&&now<Expires&&Expires<=SessionExpires&&Expires<=LeaseExpires&&
            Expires-Issued<=TimeSpan.FromMinutes(5)&&
            (!actualSessionExpiry.HasValue||actualSessionExpiry.Value==SessionExpires);
    }
    private bool FreshInitialContext()=>System.Transactions.Transaction.Current is null&&db.Database.CurrentTransaction is null&&
        !db.ChangeTracker.Entries().Any();

    public Task<int?> RevokeOthersForInitialPortalAsync(string? currentBearer,OrganizationPortalRole role,
        DateTimeOffset issuedUtc,DateTimeOffset proofExpiresUtc,DateTimeOffset observedSessionExpiryUtc,DateTimeOffset stageLeaseExpiryUtc,
        CancellationToken ct=default)
    {
        var window=new InitialActionWindow(issuedUtc,proofExpiresUtc,observedSessionExpiryUtc,stageLeaseExpiryUtc);
        return TryPortalBearerDigest(currentBearer,role,out var hash)&&window.Fresh(clock.GetUtcNow())&&FreshInitialContext()
            ? RevokeOthersByHashAsync(hash!,role,ct,window):Task.FromResult<int?>(null);
    }

    private async Task<int?> RevokeOthersByHashAsync(string current, OrganizationPortalRole? role, CancellationToken ct,InitialActionWindow? window=null)
    {
        if(window is not null&&!window.Fresh(clock.GetUtcNow()))return null;
        if (await AuthenticateByHashAsync(current, role, ct) is not { } principal) return null;
        if(window is not null&&!window.Fresh(clock.GetUtcNow(),principal.ExpiresUtc))return null;
        // Exact actor lock and a serializable role-grant observation before any typed mutation.
        await using var tx = await db.Database.BeginTransactionAsync(role.HasValue
            ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", principal.UserId, ct) ||
            !await SameCurrentAsync(current, role, principal, ct)) return null;
        var now = clock.GetUtcNow();
        if(window is not null&&!window.Fresh(now,principal.ExpiresUtc))return null;
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE s SET RevokedUtc={now}
            FROM dbo.OrganizationSessions s JOIN dbo.AspNetUsers u ON u.Id=s.UserId
            WHERE s.UserId={principal.UserId} AND s.TokenHash<>{current} AND s.RevokedUtc IS NULL AND s.ExpiresUtc>{now}
              AND s.SecurityStamp=u.SecurityStamp AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
              AND EXISTS (SELECT 1 FROM dbo.OrganizationSessions caller WHERE caller.UserId=s.UserId
                AND caller.TokenHash={current} AND caller.RevokedUtc IS NULL AND caller.ExpiresUtc>{now}
                AND caller.SecurityStamp=u.SecurityStamp)
            """, ct);
        if (!await SameCurrentAsync(current, role, principal, ct)) return null;
        if(window is not null&&!window.Fresh(clock.GetUtcNow(),principal.ExpiresUtc))return null;
        await tx.CommitAsync(ct);
        return changed;
    }

    public Task<bool> RevokeAsync(string? bearer, CancellationToken ct = default) =>
        TokenShape(bearer) ? RevokeByHashAsync(Digest(bearer!), ct) : Task.FromResult(false);

    // Signout/replacement revokes only the exact possessed token for this role, even if eligibility was removed.
    // Raw/other role tokens never reach SQL; endpoint may still delete its own cookie.
    public Task<bool> RevokeForPortalAsync(string? bearer, OrganizationPortalRole role, CancellationToken ct = default) =>
        TryPortalBearerDigest(bearer, role, out var hash) ? RevokeByHashAsync(hash!, ct) : Task.FromResult(false);

    // A valid prior observation is sufficient for signout of that exact typed session,
    // even if portal eligibility was removed. Not a generic auth/role grant.
    public Task<bool?> RevokeForInitialPortalAsync(string? bearer,OrganizationPortalRole role,
        DateTimeOffset issuedUtc,DateTimeOffset proofExpiresUtc,DateTimeOffset observedSessionExpiryUtc,DateTimeOffset stageLeaseExpiryUtc,
        CancellationToken ct=default)
    {
        var window=new InitialActionWindow(issuedUtc,proofExpiresUtc,observedSessionExpiryUtc,stageLeaseExpiryUtc);
        return TryPortalBearerDigest(bearer,role,out var hash)&&window.Fresh(clock.GetUtcNow())&&FreshInitialContext()
            ? RevokeInitialSessionByHashAsync(hash!,window,ct):Task.FromResult<bool?>(null);
    }
    private sealed class InitialSignoutRow
    {
        public DateTimeOffset ExpiresUtc{get;set;}
        public DateTimeOffset? RevokedUtc{get;set;}
    }
    private async Task<bool?> RevokeInitialSessionByHashAsync(string hash,InitialActionWindow window,CancellationToken ct)
    {
        if(!window.Fresh(clock.GetUtcNow()))return null;
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var row=await db.Database.SqlQuery<InitialSignoutRow>($"""
            SELECT ExpiresUtc,RevokedUtc FROM dbo.OrganizationSessions WITH(UPDLOCK,HOLDLOCK) WHERE TokenHash={hash}
            """).SingleOrDefaultAsync(ct);
        var now=clock.GetUtcNow();
        if(!window.Fresh(now,row?.ExpiresUtc))return null;
        if(row is null||row.RevokedUtc is not null)return false;
        var changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.OrganizationSessions SET RevokedUtc={now}
            WHERE TokenHash={hash} AND RevokedUtc IS NULL AND ExpiresUtc={window.SessionExpires}
            """,ct);
        if(changed!=1||!window.Fresh(clock.GetUtcNow(),row.ExpiresUtc))return null;
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task<bool> RevokeByHashAsync(string hash, CancellationToken ct) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.OrganizationSessions SET RevokedUtc={clock.GetUtcNow()} WHERE TokenHash={hash} AND RevokedUtc IS NULL
            """, ct) == 1;

    public async Task<IReadOnlyList<OrganizationPortalRole>?> ListPortalRolesAsync(string? currentBearer,
        OrganizationPortalRole currentRole, CancellationToken ct = default)
    {
        if (!TryPortalBearerDigest(currentBearer, currentRole, out var hash) ||
            await AuthenticateByHashAsync(hash!, currentRole, ct) is not { } principal) return null;
        var allowed = new List<OrganizationPortalRole>();
        foreach (var role in Enum.GetValues<OrganizationPortalRole>())
            if (role != currentRole && await HasPortalAccessAsync(principal.UserId, role, ct))
                allowed.Add(role);
        return await SameCurrentAsync(hash!, currentRole, principal, ct) ? allowed : null;
    }

    // Portal eligibility is not a grant to any branch; operation-specific authorization is still required.
    private Task<bool> HasPortalAccessAsync(Guid actor, OrganizationPortalRole role, CancellationToken ct)
        => PortalAccessCandidates(db,actor,role) is { } candidates ? candidates.AnyAsync(ct) : Task.FromResult(false);

    // PermissionKey is NVARCHAR(96). SQL equality even under BIN2 ignores trailing spaces;
    // exact Unicode bytes length and binary collation together prevent alias grants from
    // opening a portal. Keep this query on the grant table and require no new DB rights.
    internal static IQueryable<Guid>? PortalAccessCandidates(KafeDbContext db,Guid actor,OrganizationPortalRole role)
    {
        if (role == OrganizationPortalRole.Owner)
            return (from branch in db.Branches
                    join business in db.Businesses on branch.BusinessId equals business.Id
                    where business.OwnerId == actor && branch.OwnerAcceptance == ReviewState.Accepted
                    select branch.Id);
        var permission = role switch
        {
            OrganizationPortalRole.Manager => "Branch.Admission",
            OrganizationPortalRole.Marketer => "Branch.RegisterMarketer",
            _ => null
        };
        if (permission is null) return null;
        var permissionBytes=checked(permission.Length*2);
        return (from assignment in db.Set<ScopedRoleAssignment>()
                join grant in db.Set<RolePermission>() on assignment.RoleId equals grant.RoleId
                where assignment.UserId == actor &&
                  EF.Functions.Collate(grant.PermissionKey,"Latin1_General_100_BIN2")==permission &&
                  EF.Functions.DataLength(grant.PermissionKey)==permissionBytes
                  && (assignment.BranchId == null || db.Branches.Any(b => b.Id == assignment.BranchId))
                  && (assignment.CityId == null || db.Cities.Any(c => c.Id == assignment.CityId))
                select assignment.Id);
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