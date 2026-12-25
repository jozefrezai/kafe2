using System.Data;
using System.Security.Cryptography;
using System.Text;
using Kafe2.Application.Auth;
using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum EnrollmentOutcome { Invalid, Prohibited, AlreadyEnrolled, RateLimited, Begun, Verified, Expired, Changed }
public sealed record OrganizationEnrollmentResult(EnrollmentOutcome Outcome, Guid? RequestId = null, string? PairingKey = null);

/// <summary>Initial pairing only, never an MFA recovery or administrator password-reset path.</summary>
public sealed class OrganizationEnrollmentWriter(KafeDbContext db, TimeProvider clock, CustomerOtpCodes mobileProof,
    IDataProtectionProvider protection, IPasswordHasher<KafeUser> passwordHasher)
{
    private sealed class Pending
    {
        public Guid EnrollmentId { get; set; }
        public byte[] ProtectedSecret { get; set; } = [];
        public DateTimeOffset IssuedUtc { get; set; }
        public DateTimeOffset ExpiresUtc { get; set; }
        public DateTimeOffset? ConsumedUtc { get; set; }
        public int AttemptsRemaining { get; set; }
    }

    public async Task<OrganizationEnrollmentResult> BeginAsync(Guid user, Guid mobileChallenge, string phone, string mobileCode,
        CancellationToken ct = default)
    {
        if (user == Guid.Empty || mobileChallenge == Guid.Empty) return new(EnrollmentOutcome.Invalid);
        EnsureFresh();
        var proof = await mobileProof.VerifyAsync(mobileChallenge, phone, mobileCode, ct);
        if (proof.Outcome != CustomerCodeVerifyOutcome.Verified || proof.Mobile is null)
            return new(EnrollmentOutcome.Prohibited);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", user, ct)) return new(EnrollmentOutcome.Prohibited);
        var account = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user, ct);
        var now = clock.GetUtcNow();
        if (!account.PhoneNumberConfirmed || account.PhoneNumber != proof.Mobile || account.LockoutEnd > now ||
            !await Organizational(user, ct)) return new(EnrollmentOutcome.Prohibited);
        // A marketer-provisioned placeholder must finish the exact restricted
        // invitation + branch-bound phone proof flow, not this generic recovery path.
        if (await IsPendingInvitedOwner(user, ct)) return new(EnrollmentOutcome.Prohibited);
        if (await HasFactor(user, ct)) return new(EnrollmentOutcome.AlreadyEnrolled);
        var prior = await Read(user, ct);
        if (prior is not null && prior.ExpiresUtc > now)
            return new(EnrollmentOutcome.RateLimited); // Never reveal a pairing key twice.
        var request = Guid.NewGuid();
        var bytes = RandomNumberGenerator.GetBytes(20);
        try
        {
            var protectedKey = OrganizationSessions.ProtectProvisionedSecret(protection, user, bytes);
            if (prior is not null)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE dbo.OrganizationEnrollment WHERE UserId={user} AND ExpiresUtc<={now}
                    """, ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.OrganizationEnrollment (UserId,EnrollmentId,ProtectedSecret,IssuedUtc,ExpiresUtc,AttemptsRemaining)
                VALUES ({user},{request},{protectedKey},{now},{now.AddMinutes(10)},5)
                """, ct);
            await tx.CommitAsync(ct);
            return new(EnrollmentOutcome.Begun, request, Base32(bytes));
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public async Task<OrganizationEnrollmentResult> CompleteAsync(Guid user, Guid request, string login, string password, string otp,
        CancellationToken ct = default)
    {
        if (user == Guid.Empty || request == Guid.Empty || login is not {Length: >=3 and <=48} ||
            !login.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') ||
            password is not {Length: >=12 and <=128} || otp is not {Length: 6} || !otp.All(char.IsAsciiDigit))
            return new(EnrollmentOutcome.Invalid);
        EnsureFresh();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if(!await OrganizationUsernameNamespace.TryAcquireAsync(db,ct))return new(EnrollmentOutcome.Prohibited);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", user, ct)) return new(EnrollmentOutcome.Prohibited);
        var account = await db.Users.SingleAsync(u => u.Id == user, ct);
        var now = clock.GetUtcNow();
        if (!account.PhoneNumberConfirmed || account.LockoutEnd > now || !await Organizational(user, ct))
            return new(EnrollmentOutcome.Prohibited);
        // A marketer-provisioned placeholder must finish the exact restricted
        // invitation + branch-bound phone proof flow, not this generic recovery path.
        if (await IsPendingInvitedOwner(user, ct)) return new(EnrollmentOutcome.Prohibited);
        if (await HasFactor(user, ct)) return new(EnrollmentOutcome.AlreadyEnrolled);
        var pending = await Read(user, ct);
        if (pending is null || pending.EnrollmentId != request) return new(EnrollmentOutcome.Prohibited);
        if (pending.AttemptsRemaining == 0 || pending.ExpiresUtc <= now || pending.ConsumedUtc is not null)
            return new(EnrollmentOutcome.Expired);
        byte[] raw;
        try { raw = protection.CreateProtector("KAFE2","organization-totp","v1",user.ToString("N")).Unprotect(pending.ProtectedSecret); }
        catch (CryptographicException) { return new(EnrollmentOutcome.Prohibited); }
        long step;
        try { step = OrganizationSessions.VerifyCounter(raw, otp, now, -1); }
        finally { CryptographicOperations.ZeroMemory(raw); }
        if (step < 0)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.OrganizationEnrollment SET AttemptsRemaining=AttemptsRemaining-1
                WHERE UserId={user} AND EnrollmentId={request} AND AttemptsRemaining>0
                """, ct);
            await tx.CommitAsync(ct);
            return new(EnrollmentOutcome.Invalid);
        }

        var name = login.ToUpperInvariant();
        if (await OrganizationUsernameNamespace.IsTakenAsync(db,name,user,null,ct))
            return new(EnrollmentOutcome.Changed);
        account.UserName = login; account.NormalizedUserName = name;
        account.PasswordHash = passwordHasher.HashPassword(account, password); account.TwoFactorEnabled = true;
        account.SecurityStamp = Guid.NewGuid().ToString("N");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        { return new(EnrollmentOutcome.Changed); }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
              VALUES({user},{pending.ProtectedSecret},{step},0);
            UPDATE dbo.OrganizationEnrollment SET ConsumedUtc={now},AttemptsRemaining=0 WHERE UserId={user} AND EnrollmentId={request};
            """, ct);
        await tx.CommitAsync(ct);
        return new(EnrollmentOutcome.Verified, request);
    }

    private Task<Pending?> Read(Guid user, CancellationToken ct) => db.Database.SqlQuery<Pending>($"""
       SELECT EnrollmentId,ProtectedSecret,IssuedUtc,ExpiresUtc,AttemptsRemaining,ConsumedUtc
       FROM dbo.OrganizationEnrollment WHERE UserId={user}
       """).SingleOrDefaultAsync(ct);
    private Task<bool> HasFactor(Guid user, CancellationToken ct) => db.Database.SqlQuery<int>($"""
       SELECT COUNT(*) AS [Value] FROM dbo.OrganizationMfa WHERE UserId={user}
       """).AnyAsync(x => x > 0, ct);
    private Task<bool> IsPendingInvitedOwner(Guid user,CancellationToken ct) =>
        (from branch in db.Branches
         join business in db.Businesses on branch.BusinessId equals business.Id
         join audit in db.Set<AuditRecord>() on branch.Id equals audit.TargetId
         where business.OwnerId == user && branch.OwnerAcceptance == ReviewState.Pending &&
               audit.BranchId == branch.Id && audit.TargetKind == "Branch" &&
               audit.Action == "PendingOwnerRegistered" && audit.ActorId == business.RecruitedById
         select branch.Id).AnyAsync(ct);
    private async Task<bool> Organizational(Guid user, CancellationToken ct) =>
        await db.Set<IdentityUserRole<Guid>>().AnyAsync(r => r.UserId == user, ct) ||
        await db.Set<ScopedRoleAssignment>().AnyAsync(r => r.UserId == user, ct) ||
        await db.Businesses.AnyAsync(b => b.OwnerId == user || b.RecruitedById == user, ct);
    private void EnsureFresh()
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh organization enrollment context.");
    }
    private static string Base32(byte[] key)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var value = new StringBuilder(); int pending = 0, available = 0;
        foreach (var b in key)
        {
            pending = (pending << 8) | b; available += 8;
            while (available >= 5) { available -= 5; value.Append(alphabet[(pending >> available) & 31]); }
            pending &= (1 << available) - 1;
        }
        if (available > 0) value.Append(alphabet[(pending << (5 - available)) & 31]);
        return value.ToString();
    }
}