using System.Data;
using System.Security.Cryptography;
using System.Text;
using Kafe2.Application.Auth;
using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public enum CustomerSessionOutcome { Issued, VerificationFailed, AccountUnavailable }
public sealed record CustomerSessionIssue(CustomerSessionOutcome Outcome, string? BearerToken, DateTimeOffset? ExpiresUtc);
public sealed record CustomerSessionSummary(DateTimeOffset IssuedUtc, DateTimeOffset ExpiresUtc, bool IsCurrent);
public sealed record CustomerSessionPrincipal(Guid CustomerId, DateTimeOffset ExpiresUtc)
{
    // Consumers must never promote this principal to an organization user, even if a role is assigned later.
    public const string AuthenticationScope = "customer";
}

/// <summary>Issues opaque customer-scope sessions only after a persisted, single-use mobile proof.</summary>
public sealed class CustomerSessions(KafeDbContext db, TimeProvider clock, CustomerOtpCodes otp, byte[] customerIdentityKey)
{
    public const string RegistrationAuditAction = "CustomerAccountCreated";
    public const string RegistrationAuditKind = "CustomerAccount";

    // The identity namespace key must be stable across deploys. Rotation requires an explicit identity migration.
    private readonly byte[] key = customerIdentityKey is { Length: >= 32 }
        ? customerIdentityKey.ToArray() : throw new ArgumentException("A protected customer identity namespace key is required.");

    public async Task<CustomerSessionIssue> SignInAsync(Guid challengeId, string mobile, string code,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh context for sign-in.");
        var proof = await otp.VerifyAsync(challengeId, mobile, code, cancellationToken);
        if (proof.Outcome != CustomerCodeVerifyOutcome.Verified || proof.Mobile is null)
            return new(CustomerSessionOutcome.VerificationFailed, null, null);

        var stable = Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("kafe2:customer:v1:" + proof.Mobile)));
        var normalizedName = "CUSTOMER:" + stable;
        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await LockIdentityAsync(stable, cancellationToken);
        var user = await db.Users.SingleOrDefaultAsync(x => x.NormalizedUserName == normalizedName, cancellationToken);
        if (user is not null && (user.LockoutEnd > now || !user.PhoneNumberConfirmed ||
            !StringComparer.Ordinal.Equals(user.PhoneNumber, proof.Mobile) ||
            await IsOrganizationalActorAsync(db,user.Id, cancellationToken)))
            return new(CustomerSessionOutcome.AccountUnavailable, null, null);
        if (user is null)
        {
            user = new KafeUser { Id = Guid.NewGuid(), UserName = normalizedName, NormalizedUserName = normalizedName,
                PhoneNumber = proof.Mobile, PhoneNumberConfirmed = true, LockoutEnabled = true,
                SecurityStamp = Guid.NewGuid().ToString("N"), ConcurrencyStamp = Guid.NewGuid().ToString("N") };
            db.Users.Add(user);
            // Capture only real, committed account creations. This is not a sign-in or a
            // branch event, and it has no phone number, credential, or provider metadata.
            db.Add(new AuditRecord
            {
                Id = Guid.NewGuid(), CorrelationId = Guid.NewGuid(), TargetId = user.Id,
                TargetKind = RegistrationAuditKind, Action = RegistrationAuditAction, RecordedUtc = now
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var hash = TokenHash(token);
        var expiry = now.AddDays(7);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT dbo.CustomerSessions(Id,UserId,TokenHash,IssuedUtc,ExpiresUtc) VALUES({Guid.NewGuid()},{user.Id},{hash},{now},{expiry});",
            cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new(CustomerSessionOutcome.Issued, token, expiry);
    }

    public Task<CustomerSessionPrincipal?> AuthenticateAsync(string? token, CancellationToken ct = default)
        => AuthenticateStoredAsync(db,clock,token,ct);

    public static async Task<CustomerSessionPrincipal?> AuthenticateStoredAsync(KafeDbContext db,TimeProvider clock,
        string? token,CancellationToken ct=default)
    {
        if (!IsToken(token)) return null;
        var hash = TokenHash(token!);
        var now = clock.GetUtcNow();
        var rows = await db.Database.SqlQuery<CustomerSessionPrincipal>($"""
            SELECT s.UserId AS CustomerId, s.ExpiresUtc
            FROM dbo.CustomerSessions AS s JOIN dbo.AspNetUsers AS u ON u.Id=s.UserId
            WHERE s.TokenHash={hash} AND s.RevokedUtc IS NULL AND s.ExpiresUtc>{now}
              AND u.PhoneNumberConfirmed=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
            """).ToListAsync(ct);
        var candidate = rows.SingleOrDefault();
        return candidate is not null && !await IsOrganizationalActorAsync(db,candidate.CustomerId, ct) ? candidate : null;
    }

    public async Task<IReadOnlyList<CustomerSessionSummary>?> ListActiveAsync(string? current, CancellationToken ct = default)
    {
        if (await AuthenticateAsync(current, ct) is not { } principal) return null;
        var digest=TokenHash(current!);
        var now=clock.GetUtcNow();
        return await db.Database.SqlQuery<CustomerSessionSummary>($"""
            SELECT TOP (50) s.IssuedUtc,s.ExpiresUtc,CAST(CASE WHEN s.TokenHash={digest} THEN 1 ELSE 0 END AS bit) AS IsCurrent
            FROM dbo.CustomerSessions s
            WHERE s.UserId={principal.CustomerId} AND s.RevokedUtc IS NULL AND s.ExpiresUtc>{now}
              AND EXISTS(SELECT 1 FROM dbo.CustomerSessions caller WHERE caller.UserId=s.UserId
                  AND caller.TokenHash={digest} AND caller.RevokedUtc IS NULL AND caller.ExpiresUtc>{now})
            ORDER BY CASE WHEN s.TokenHash={digest} THEN 0 ELSE 1 END,s.IssuedUtc DESC,s.Id
            """).ToListAsync(ct);
    }

    // Revocation ends access without erasing the time of a successful sign-in.
    public async Task<DateTimeOffset?> LastSuccessfulLoginAsync(string? current, CancellationToken ct = default)
    {
        if (await AuthenticateAsync(current, ct) is not { } principal) return null;
        return await db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT MAX(IssuedUtc) AS [Value] FROM dbo.CustomerSessions WHERE UserId={principal.CustomerId}
            """).SingleAsync(ct);
    }

    public async Task<int?> RevokeOthersAsync(string? current, CancellationToken ct = default)
    {
        if (await AuthenticateAsync(current, ct) is not { } principal) return null;
        var digest=TokenHash(current!);
        var now=clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", principal.CustomerId, ct) ||
            (await AuthenticateAsync(current, ct))?.CustomerId != principal.CustomerId) return null;
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE s SET RevokedUtc={now}
            FROM dbo.CustomerSessions s JOIN dbo.AspNetUsers u ON u.Id=s.UserId
            WHERE s.UserId={principal.CustomerId} AND s.TokenHash<>{digest} AND s.RevokedUtc IS NULL AND s.ExpiresUtc>{now}
                AND u.PhoneNumberConfirmed=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
                AND EXISTS(SELECT 1 FROM dbo.CustomerSessions caller WHERE caller.UserId=s.UserId
                    AND caller.TokenHash={digest} AND caller.RevokedUtc IS NULL AND caller.ExpiresUtc>{now});
            """, ct);
        await tx.CommitAsync(ct);
        return changed;
    }

    public Task<bool> RevokeAsync(string? token, CancellationToken ct = default)
        => RevokeStoredAsync(db,clock,token,ct);

    public static async Task<bool> RevokeStoredAsync(KafeDbContext db,TimeProvider clock,string? token,CancellationToken ct=default)
    {
        if (!IsToken(token)) return false;
        var hash = TokenHash(token!);
        return 1 == await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.CustomerSessions SET RevokedUtc={clock.GetUtcNow()} WHERE TokenHash={hash} AND RevokedUtc IS NULL;", ct);
    }

    private static bool IsToken(string? token) => token is { Length: 64 } && token.All(char.IsAsciiHexDigit);
    private static string TokenHash(string token) => Convert.ToHexString(SHA256.HashData(Convert.FromHexString(token)));

    private static async Task<bool> IsOrganizationalActorAsync(KafeDbContext db,Guid id,CancellationToken ct) =>
        await db.Set<IdentityUserRole<Guid>>().AnyAsync(x => x.UserId == id, ct) ||
        await db.Set<ScopedRoleAssignment>().AnyAsync(x => x.UserId == id, ct) ||
        await db.Businesses.AnyAsync(x => x.OwnerId == id || x.RecruitedById == id, ct);

    private async Task LockIdentityAsync(string nameHash, CancellationToken ct)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@name,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; SELECT @r;";
        var p = cmd.CreateParameter();
        p.ParameterName = "@name"; p.DbType = DbType.String; p.Value = "customer-identity:" + nameHash;
        cmd.Parameters.Add(p);
        if (await cmd.ExecuteScalarAsync(ct) is not int result || result < 0)
            throw new TimeoutException("Could not serialize verified-customer identity.");
    }
}
