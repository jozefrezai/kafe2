using System.Data;
using System.Security.Cryptography;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum CafeConsentOutcome { Issued, Unauthorized, Throttled, ExistingCustomerHistory }
public sealed record CafeConsentIssued(CafeConsentOutcome Outcome, string? Code = null, DateTimeOffset? ExpiresUtc = null)
{
    public override string ToString() => nameof(CafeConsentIssued);
}
public enum CafeRecruitmentOutcome { Invalid, Unauthorized, Forbidden, Unavailable, Changed, Created, Replayed }
public sealed record CafeRecruitmentResult(CafeRecruitmentOutcome Outcome, Guid? BranchId = null);

/// <summary>One-time owner consent for the existing verified owner registration workflow.</summary>
public sealed class CafeRegistrationConsentStore(KafeDbContext db, TimeProvider clock)
{
    private sealed record Consent(Guid Id, Guid OwnerId, DateTimeOffset ExpiresUtc,
        Guid? ClaimedById, Guid? BranchId, DateTimeOffset? RevokedUtc);

    internal static bool ValidToken(string? token) => token is { Length: 64 } && token.All(char.IsAsciiHexDigit);
    internal static byte[] Digest(string token) => SHA256.HashData(Convert.FromHexString(token));

    public async Task<CafeConsentIssued> IssueAsync(CustomerSessions sessions, string? customerBearer,
        CancellationToken ct = default)
    {
        if (!ValidToken(customerBearer)) return new(CafeConsentOutcome.Unauthorized);
        EnsureFresh();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (await sessions.AuthenticateAsync(customerBearer, ct) is not { } customer ||
            !await BookingAllocation.Lock(db, "AspNetUsers", customer.CustomerId, ct))
            return new(CafeConsentOutcome.Unauthorized);
        // Re-read under the same user lock; a recruitment that consumed the customer
        // account must not race with creation of another owner invitation.
        if (await sessions.AuthenticateAsync(customerBearer, ct) is null)
            return new(CafeConsentOutcome.Unauthorized);
        var owner = customer.CustomerId;
        if (await HasCustomerHistoryAsync(owner, ct)) return new(CafeConsentOutcome.ExistingCustomerHistory);
        var now = clock.GetUtcNow();
        if (await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.CafeRegistrationConsents WHERE OwnerId={owner} AND IssuedUtc>{now.AddMinutes(-1)}
            """).AnyAsync(x => x > 0, ct)) return new(CafeConsentOutcome.Throttled);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CafeRegistrationConsents SET RevokedUtc={now}
            WHERE OwnerId={owner} AND ClaimedById IS NULL AND RevokedUtc IS NULL
            """, ct);
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var digest = Digest(code);
        var id = Guid.NewGuid(); var expiry = now.AddMinutes(15);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CafeRegistrationConsents(Id,OwnerId,TokenDigest,IssuedUtc,ExpiresUtc)
            VALUES({id},{owner},{digest},{now},{expiry})
            """, ct);
        await tx.CommitAsync(ct);
        return new(CafeConsentOutcome.Issued, code, expiry);
    }

    public async Task<CafeRecruitmentResult> RegisterAsync(OrganizationSessions sessions, string? marketerBearer,
        string? consentCode, Guid city, string? name, string? address, decimal? latitude, decimal? longitude,
        CancellationToken ct = default)
    {
        if (!OrganizationSessions.IsPortalBearer(marketerBearer, OrganizationPortalRole.Marketer)) return new(CafeRecruitmentOutcome.Unauthorized);
        if (!ValidToken(consentCode) || city == Guid.Empty || string.IsNullOrWhiteSpace(name) || name.Length > 160 ||
            string.IsNullOrWhiteSpace(address) || address.Length > 600 ||
            name.Any(char.IsControl) || address.Any(char.IsControl) ||
            latitude is null or < -90 or > 90 || longitude is null or < -180 or > 180)
            return new(CafeRecruitmentOutcome.Invalid);
        EnsureFresh();
        var digest = Digest(consentCode!);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (await sessions.AuthenticateForPortalAsync(marketerBearer, OrganizationPortalRole.Marketer, ct) is not { } actor)
            return new(CafeRecruitmentOutcome.Unauthorized);

        var allowed = await (from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
            join g in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals g.RoleId
            join c in db.Cities.AsNoTracking() on city equals c.Id
            where a.UserId == actor.UserId && a.BranchId == null && (a.CityId == null || a.CityId == city)
                && c.Name != "بوشهر نمونه" && g.PermissionKey == "Branch.RegisterMarketer"
            select a.Id).AnyAsync(ct);
        if (!allowed) return new(CafeRecruitmentOutcome.Forbidden);

        // Match the issuance lock order: owner before the consent row.
        // This read is released before locking the owner, then the exact proof is re-read.
        var owner = await db.Database.SqlQuery<Guid>($"""
            SELECT OwnerId AS [Value] FROM dbo.CafeRegistrationConsents WITH(READCOMMITTEDLOCK) WHERE TokenDigest={digest}
            """).SingleOrDefaultAsync(ct);
        if (owner == Guid.Empty || owner == actor.UserId ||
            !await BookingAllocation.Lock(db, "AspNetUsers", owner, ct))
            return new(CafeRecruitmentOutcome.Unavailable);
        var consent = await db.Database.SqlQuery<Consent>($"""
            SELECT Id,OwnerId,ExpiresUtc,ClaimedById,BranchId,RevokedUtc
            FROM dbo.CafeRegistrationConsents WITH(UPDLOCK,HOLDLOCK) WHERE TokenDigest={digest}
            """).SingleOrDefaultAsync(ct);
        var now = clock.GetUtcNow();
        if (consent is null || consent.OwnerId != owner || consent.RevokedUtc is not null ||
            (consent.ClaimedById is null && consent.ExpiresUtc <= now) ||
            (consent.ClaimedById is Guid other && other != actor.UserId))
            return new(CafeRecruitmentOutcome.Unavailable);

        if (actor.ExpiresUtc <= now) return new(CafeRecruitmentOutcome.Unauthorized);
        if (consent.ClaimedById is null && (await HasCustomerHistoryAsync(owner, ct) ||
            await db.Businesses.AnyAsync(x => x.OwnerId == owner || x.RecruitedById == owner, ct) ||
            await db.Set<ScopedRoleAssignment>().AnyAsync(x => x.UserId == owner, ct) ||
            await db.Set<Microsoft.AspNetCore.Identity.IdentityUserRole<Guid>>().AnyAsync(x => x.UserId == owner, ct)))
            return new(CafeRecruitmentOutcome.Unavailable);
        var result = await new BranchRegistrationWriter(db, clock).RegisterInTransactionAsync(actor.UserId,
            new(consent.Id,consent.OwnerId,city,VenueType.Cafe,name,address,latitude,longitude),ct);
        if (result.Outcome == BranchRegistrationOutcome.Replayed && result.BranchId is Guid replay &&
            consent.ClaimedById == actor.UserId && consent.BranchId == replay)
            return new(CafeRecruitmentOutcome.Replayed,replay);
        if (result.Outcome == BranchRegistrationOutcome.ChangedRequest) return new(CafeRecruitmentOutcome.Changed);
        if (result.Outcome != BranchRegistrationOutcome.Created || result.BranchId is not Guid branch || consent.ClaimedById is not null)
            return new(CafeRecruitmentOutcome.Unavailable);
        var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CafeRegistrationConsents SET ClaimedById={actor.UserId},BranchId={branch},ClaimedUtc={now}
            WHERE Id={consent.Id} AND ClaimedById IS NULL AND RevokedUtc IS NULL
            """, ct);
        if (claimed != 1) return new(CafeRecruitmentOutcome.Unavailable);
        await tx.CommitAsync(ct);
        return new(CafeRecruitmentOutcome.Created,branch);
    }

    // A customer with purchases, wallet, bookings or support history must never
    // be silently converted into an organizational account.
    private async Task<bool> HasCustomerHistoryAsync(Guid owner, CancellationToken ct) =>
        await db.Bookings.AnyAsync(x => x.CustomerId == owner, ct) ||
        await db.Set<Purchase>().AnyAsync(x => x.PayerId == owner, ct) ||
        await db.Set<LedgerAccount>().AnyAsync(x => x.CustomerId == owner, ct) ||
        await db.Set<FavoriteBranch>().AnyAsync(x => x.CustomerId == owner, ct) ||
        await db.Set<SupportTicket>().AnyAsync(x => x.OpenedById == owner, ct);

    private void EnsureFresh()
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh consent writer context.");
    }
}
