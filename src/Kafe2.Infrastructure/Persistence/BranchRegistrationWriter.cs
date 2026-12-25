using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum BranchRegistrationOutcome { Invalid, Missing, Forbidden, VerifiedOwnerRequired, Created, Replayed, ChangedRequest }
public sealed record BranchRegistrationRequest(Guid RequestId, Guid OwnerId, Guid CityId, VenueType Type,
    string Name, string Address, decimal? Latitude = null, decimal? Longitude = null);
public sealed record BranchRegistrationResult(BranchRegistrationOutcome Outcome, Guid? BranchId = null);

public sealed class BranchRegistrationWriter(KafeDbContext db, TimeProvider clock)
{
    public async Task<BranchRegistrationResult> RegisterAsync(Guid actor, BranchRegistrationRequest input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!Valid(actor, input)) return new(BranchRegistrationOutcome.Invalid);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh branch registration context.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var result = await RegisterInTransactionAsync(actor, input, ct);
        if (result.Outcome == BranchRegistrationOutcome.Created) await tx.CommitAsync(ct);
        return result;
    }

    private static bool Valid(Guid actor, BranchRegistrationRequest input) =>
        actor != Guid.Empty && input.OwnerId != Guid.Empty && input.CityId != Guid.Empty && input.RequestId != Guid.Empty &&
        Enum.IsDefined(input.Type) && !string.IsNullOrWhiteSpace(input.Name) && input.Name.Length <= 160 &&
        !string.IsNullOrWhiteSpace(input.Address) && input.Address.Length <= 600 &&
        input.Latitude.HasValue == input.Longitude.HasValue && input.Latitude is not (< -90 or > 90) &&
        input.Longitude is not (< -180 or > 180);

    // Used only by a trusted server workflow that commits the consent alongside the branch.
    internal async Task<BranchRegistrationResult> RegisterInTransactionAsync(Guid actor, BranchRegistrationRequest input,
        CancellationToken ct)
    {
        if (!Valid(actor, input)) return new(BranchRegistrationOutcome.Invalid);
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Branch registration requires an active transaction.");
        var lat = input.Latitude.HasValue ? Math.Round(input.Latitude.Value, 6, MidpointRounding.AwayFromZero) : (decimal?)null;
        var lon = input.Longitude.HasValue ? Math.Round(input.Longitude.Value, 6, MidpointRounding.AwayFromZero) : (decimal?)null;
        var name = input.Name.Trim(); var address = input.Address.Trim();
        if (!await BookingAllocation.Lock(db, "AspNetUsers", actor, ct)) return new(BranchRegistrationOutcome.Forbidden);
        var marketer = actor != input.OwnerId;
        if (marketer && !await (from a in db.Set<ScopedRoleAssignment>()
            join g in db.Set<RolePermission>() on a.RoleId equals g.RoleId
            where a.UserId == actor && a.BranchId == null && (a.CityId == null || a.CityId == input.CityId) &&
                g.PermissionKey == "Branch.RegisterMarketer" select a.Id).AnyAsync(ct))
            return new(BranchRegistrationOutcome.Forbidden);
        if (!await db.Users.AnyAsync(u => u.Id == input.OwnerId && u.PhoneNumberConfirmed && u.PhoneNumber != null, ct))
            return new(BranchRegistrationOutcome.VerifiedOwnerRequired);
        if (!await db.Cities.AnyAsync(c => c.Id == input.CityId, ct))
            return new(BranchRegistrationOutcome.Missing);
        var previous = await db.Set<AuditRecord>().AsNoTracking().Where(a => a.ActorId == actor && a.CorrelationId == input.RequestId &&
            a.Action == "BranchRegistered" && a.TargetKind == "Branch").Select(a => (Guid?)a.TargetId).SingleOrDefaultAsync(ct);
        if (previous is { } existing)
        {
            var match = await (from b in db.Branches join business in db.Businesses on b.BusinessId equals business.Id
                where b.Id == existing && business.OwnerId == input.OwnerId && b.CityId == input.CityId && business.Type == input.Type &&
                    b.Name == name && b.Address == address && b.Latitude == lat && b.Longitude == lon select b.Id).AnyAsync(ct);
            return match ? new(BranchRegistrationOutcome.Replayed, existing) : new(BranchRegistrationOutcome.ChangedRequest);
        }
        var ownerBusiness = new Business { Id = Guid.NewGuid(), OwnerId = input.OwnerId, Type = input.Type,
            RecruitedById = marketer ? actor : null, PublicName = name };
        var branch = new Branch { Id = Guid.NewGuid(), BusinessId = ownerBusiness.Id, CityId = input.CityId, Name = name,
            Address = address, Latitude = lat, Longitude = lon, BusinessReview = ReviewState.Pending, MapReview = ReviewState.Pending,
            OwnerAcceptance = marketer ? ReviewState.Pending : ReviewState.Accepted };
        db.AddRange(ownerBusiness, branch, new AuditRecord { Id = Guid.NewGuid(), ActorId = actor, BranchId = branch.Id,
            TargetId = branch.Id, CorrelationId = input.RequestId, TargetKind = "Branch", Action = "BranchRegistered",
            RecordedUtc = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        return new(BranchRegistrationOutcome.Created, branch.Id);
    }
}
