using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Kafe2.Application.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

/// <summary>Rate-limited customer proof of mobile ownership. Session issuance and organization MFA are separate.</summary>
public sealed class CustomerOtpCodes(KafeDbContext db, TimeProvider clock, ICustomerCodeSender sender, byte[] protectedKey)
{
    private readonly byte[] key = protectedKey is { Length: >=32 }
        ? protectedKey.ToArray() : throw new ArgumentException("Supply an independent protected OTP key.");

    public Task<CustomerCodeIssue> IssueAsync(string mobile, CancellationToken ct = default) =>
        IssueCoreAsync(mobile,null,ct);

    // Caller must first verify the restricted invitation and its exact pending branch.
    // These proofs cannot be used by the customer sign-in or ordinary MFA flow.
    public Task<CustomerCodeIssue> IssueForOwnerEnrollmentAsync(Guid branch, string mobile, CancellationToken ct = default) =>
        branch == Guid.Empty ? Task.FromResult(new CustomerCodeIssue(CustomerCodeSendOutcome.Invalid,null)) :
            IssueCoreAsync(mobile,branch,ct);

    private async Task<CustomerCodeIssue> IssueCoreAsync(string mobile, Guid? ownerBranch, CancellationToken ct)
    {
        if (!IsE164(mobile)) return new(CustomerCodeSendOutcome.Invalid, null);
        EnsureFresh();
        var subject = Hash($"kafe2:otp:subject:v1:{mobile}");
        var id = Guid.NewGuid();
        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var proof = ProofHash(id,mobile,code,ownerBranch);
        var now = clock.GetUtcNow();

        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            var guard = await ScalarAsync("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@lockName, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000; SELECT @r;",
                ct, ("@lockName", "otp:" + subject, DbType.String));
            if (guard is not int r || r < 0) throw new TimeoutException("Could not serialize issuance for this destination.");
            var count = await ScalarAsync("SELECT COUNT(*) FROM dbo.CustomerOtpChallenges WHERE SubjectHash=@subject AND IssuedUtc>@cutoff;",
                ct, ("@subject", subject, DbType.String), ("@cutoff", now.AddHours(-1), DbType.DateTimeOffset));
            var recent = await ScalarAsync("SELECT TOP (1) Id FROM dbo.CustomerOtpChallenges WHERE SubjectHash=@subject AND IssuedUtc>@cutoff ORDER BY IssuedUtc DESC;",
                ct, ("@subject", subject, DbType.String), ("@cutoff", now.AddMinutes(-1), DbType.DateTimeOffset));
            if (count is not int sent) throw new InvalidOperationException("Missing issuance count.");
            if (sent >= 5 || recent is Guid) return new(CustomerCodeSendOutcome.Throttled, null);

            await NonQueryAsync("UPDATE dbo.CustomerOtpChallenges SET InvalidatedUtc=@now WHERE SubjectHash=@subject AND InvalidatedUtc IS NULL AND ConsumedUtc IS NULL;",
                ct, ("@now", now, DbType.DateTimeOffset), ("@subject", subject, DbType.String));
            await NonQueryAsync("INSERT dbo.CustomerOtpChallenges(Id,SubjectHash,ProofHash,IssuedUtc,ExpiresUtc,AttemptsRemaining) VALUES(@id,@subject,@proof,@now,@expiry,5);",
                ct, ("@id", id, DbType.Guid), ("@subject", subject, DbType.String), ("@proof", proof, DbType.String),
                ("@now", now, DbType.DateTimeOffset), ("@expiry", now.AddMinutes(5), DbType.DateTimeOffset));
            if (ownerBranch is Guid branch)
                await NonQueryAsync("INSERT dbo.OwnerEnrollmentOtpBindings(ChallengeId,BranchId) VALUES(@id,@branch);",
                    ct, ("@id", id, DbType.Guid), ("@branch", branch, DbType.Guid));
            await tx.CommitAsync(ct);
        }

        try { await sender.SendAsync(id, mobile, code, ct); }
        catch (Exception e) when (e is HttpRequestException or TimeoutException)
        {
            return new(CustomerCodeSendOutcome.DeliveryNotConfirmed, null);
        }
        var confirmation = await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.CustomerOtpChallenges SET DeliveredUtc={clock.GetUtcNow()} WHERE Id={id} AND InvalidatedUtc IS NULL", ct);
        return confirmation == 1 ? new(CustomerCodeSendOutcome.Sent, id) : new(CustomerCodeSendOutcome.DeliveryNotConfirmed, null);
    }

    public Task<VerifiedMobile> VerifyAsync(Guid id, string mobile, string code, CancellationToken ct = default) =>
        VerifyCoreAsync(id,mobile,code,null,ct);

    public Task<VerifiedMobile> VerifyForOwnerEnrollmentAsync(Guid branch, Guid id, string mobile, string code,
        CancellationToken ct = default) =>
        branch == Guid.Empty ? Task.FromResult(new VerifiedMobile(CustomerCodeVerifyOutcome.Invalid,null)) :
            VerifyCoreAsync(id,mobile,code,branch,ct);

    private async Task<VerifiedMobile> VerifyCoreAsync(Guid id, string mobile, string code, Guid? ownerBranch,
        CancellationToken ct)
    {
        if (id == Guid.Empty || !IsE164(mobile) || code is null ||
            code.Length != 6 || !code.All(c => c is >= '0' and <= '9'))
            return new(CustomerCodeVerifyOutcome.Invalid, null);
        EnsureFresh();
        var subject = Hash($"kafe2:otp:subject:v1:{mobile}");
        var testHash = ProofHash(id,mobile,code,ownerBranch);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        string stored;
        DateTimeOffset expires;
        int remaining;
        await using (var command = Prepare(
            "SELECT c.ProofHash,c.ExpiresUtc,c.AttemptsRemaining FROM dbo.CustomerOtpChallenges c WITH (UPDLOCK,HOLDLOCK) " +
            "WHERE c.Id=@id AND c.SubjectHash=@subject AND c.DeliveredUtc IS NOT NULL AND c.ConsumedUtc IS NULL AND c.InvalidatedUtc IS NULL " +
            "AND ((@branch IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.OwnerEnrollmentOtpBindings b WHERE b.ChallengeId=c.Id)) " +
            "OR (@branch IS NOT NULL AND EXISTS(SELECT 1 FROM dbo.OwnerEnrollmentOtpBindings b WHERE b.ChallengeId=c.Id AND b.BranchId=@branch)));",
            ("@id", id, DbType.Guid), ("@subject", subject, DbType.String),
            ("@branch", ownerBranch.HasValue ? (object)ownerBranch.Value : DBNull.Value, DbType.Guid)))
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return new(CustomerCodeVerifyOutcome.Invalid, null);
            stored = reader.GetString(0);
            expires = reader.GetFieldValue<DateTimeOffset>(1);
            remaining = reader.GetInt32(2);
        }
        var now = clock.GetUtcNow();
        if (now >= expires) return new(CustomerCodeVerifyOutcome.Expired, null);
        if (remaining <= 0) return new(CustomerCodeVerifyOutcome.Locked, null);

        var matched = CryptographicOperations.FixedTimeEquals(Convert.FromHexString(stored), Convert.FromHexString(testHash));
        if (matched)
            await NonQueryAsync("UPDATE dbo.CustomerOtpChallenges SET ConsumedUtc=@now, AttemptsRemaining=0 WHERE Id=@id;",
                ct, ("@now", now, DbType.DateTimeOffset), ("@id", id, DbType.Guid));
        else
            await NonQueryAsync("UPDATE dbo.CustomerOtpChallenges SET AttemptsRemaining=AttemptsRemaining-1 WHERE Id=@id;", ct,
                ("@id", id, DbType.Guid));
        await tx.CommitAsync(ct);
        return matched ? new(CustomerCodeVerifyOutcome.Verified, mobile) :
            new(remaining == 1 ? CustomerCodeVerifyOutcome.Locked : CustomerCodeVerifyOutcome.Invalid, null);
    }

    private void EnsureFresh()
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh database context for an OTP operation.");
    }

    private static bool IsE164(string mobile) => mobile is { Length: >=10 and <=16 } && mobile[0] == '+' &&
        mobile[1] is >= '1' and <= '9' && mobile.AsSpan(2).ToArray().All(c => c is >= '0' and <= '9');
    private string ProofHash(Guid id,string mobile,string code,Guid? ownerBranch) =>
        Hash(ownerBranch is Guid branch
            ? $"kafe2:otp:owner-enrollment:proof:v1:{branch:N}:{id:N}:{mobile}:{code}"
            : $"kafe2:otp:proof:v1:{id:N}:{mobile}:{code}");

    private string Hash(string domain) => Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(domain)));

    private DbCommand Prepare(string constantSql, params (string Name, object Value, DbType Type)[] args)
    {
        var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = constantSql;
        foreach (var (name, value, type) in args)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name; p.DbType = type; p.Value = value;
            cmd.Parameters.Add(p);
        }
        return cmd;
    }
    private async Task<object?> ScalarAsync(string sql, CancellationToken ct, params (string, object, DbType)[] args)
    {
        await using var cmd = Prepare(sql, args);
        return await cmd.ExecuteScalarAsync(ct);
    }
    private async Task NonQueryAsync(string sql, CancellationToken ct, params (string, object, DbType)[] args)
    {
        await using var cmd = Prepare(sql, args);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

