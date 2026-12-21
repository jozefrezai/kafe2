using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum EngagementOutcome { Invalid, Missing, Forbidden, Saved, Removed, Replayed, ChangedRequest }
public sealed record PublicStarSummary(int Count, decimal? Average);
public sealed record OwnTicket(Guid Id, string Subject, string PrivateMessage, TicketState State, DateTimeOffset OpenedUtc);
public sealed record ManagerRating(Guid Id, int Stars, string? PrivateComment);

public sealed class CustomerEngagementWriter(KafeDbContext db, TimeProvider clock)
{
    public async Task<EngagementOutcome> SetFavoriteAsync(Guid customer, Guid branchId, bool add, CancellationToken ct = default)
    {
        if (customer == Guid.Empty || branchId == Guid.Empty) return EngagementOutcome.Invalid;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", customer, ct)) return EngagementOutcome.Forbidden;
        var favorites = db.Set<FavoriteBranch>();
        var row = await favorites.SingleOrDefaultAsync(f => f.CustomerId == customer && f.BranchId == branchId, ct);
        if (add)
        {
            if (await new PublicBranchReader(db).FindAsync(branchId, ct) is null) return EngagementOutcome.Missing;
            if (row is not null) return EngagementOutcome.Replayed;
            favorites.Add(new FavoriteBranch { BranchId = branchId, CustomerId = customer, AddedUtc = clock.GetUtcNow() });
        }
        else
        {
            if (row is null) return EngagementOutcome.Replayed;
            favorites.Remove(row);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return add ? EngagementOutcome.Saved : EngagementOutcome.Removed;
    }

    public Task<List<Guid>> ListFavoritesAsync(Guid customer, CancellationToken ct = default) =>
        (from f in db.Set<FavoriteBranch>().AsNoTracking() join b in db.Branches.AsNoTracking() on f.BranchId equals b.Id
         where f.CustomerId == customer && !b.IsSuspended && b.BusinessReview == ReviewState.Accepted && b.OwnerAcceptance == ReviewState.Accepted &&
             b.MapReview == ReviewState.Accepted && b.Latitude != null && b.Longitude != null
         orderby f.AddedUtc descending, f.BranchId select f.BranchId).Take(100).ToListAsync(ct);

    public async Task<EngagementOutcome> RateAsync(Guid customer, Guid visitId, int stars, string? privateComment, CancellationToken ct = default)
    {
        if (customer == Guid.Empty || visitId == Guid.Empty || stars is < 1 or > 5 || privateComment?.Length > 1200)
            return EngagementOutcome.Invalid;
        var clean = string.IsNullOrWhiteSpace(privateComment) ? null : privateComment.Trim();
        var id = await db.Set<Visit>().AsNoTracking().Where(v => v.Id == visitId).Select(v => (Guid?)v.BookingId).SingleOrDefaultAsync(ct);
        if (id is null) return EngagementOutcome.Missing;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Bookings", id.Value, ct)) return EngagementOutcome.Missing;
        var booking = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == id, ct);
        if (booking.CustomerId != customer || booking.State != BookingState.Arrived) return EngagementOutcome.Forbidden;
        var fromThisVisit = db.Set<VisitRating>();
        var previous = await fromThisVisit.AsNoTracking().SingleOrDefaultAsync(v => v.VisitId == visitId, ct);
        if (previous is not null) return previous.SubmittedById == customer && previous.Stars == stars && previous.ManagerOnlyComment == clean
            ? EngagementOutcome.Replayed : EngagementOutcome.ChangedRequest;
        fromThisVisit.Add(new VisitRating { Id = Guid.NewGuid(), VisitId = visitId, SubmittedById = customer,
            Stars = stars, ManagerOnlyComment = clean });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return EngagementOutcome.Saved;
    }

    public async Task<PublicStarSummary?> PublicStarsAsync(Guid branch, CancellationToken ct = default)
    {
        if (await new PublicBranchReader(db).FindAsync(branch, ct) is null) return null;
        return await (from rating in db.Set<VisitRating>().AsNoTracking()
            join visit in db.Set<Visit>().AsNoTracking() on rating.VisitId equals visit.Id
            join b in db.Bookings.AsNoTracking() on visit.BookingId equals b.Id
            where b.BranchId == branch group rating by b.BranchId into ratings
            select new PublicStarSummary(ratings.Count(), ratings.Average(r => (decimal)r.Stars))).SingleOrDefaultAsync(ct)
            ?? new PublicStarSummary(0, null);
    }

    public Task<IReadOnlyList<ManagerRating>?> ReviewCommentsAsync(Guid actor, Guid branch, CancellationToken ct = default) =>
        ReviewCommentsAsync(actor, branch, null, ct);

    public async Task<IReadOnlyList<ManagerRating>?> ReviewCommentsAsync(Guid actor, Guid branch, int? stars, CancellationToken ct)
    {
        if (stars is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(stars));
        if (actor == Guid.Empty || !await new BranchAccessReader(db).HasScopedPermissionAsync(actor, branch, "Ratings.Review", ct)) return null;
        return await (from rating in db.Set<VisitRating>().AsNoTracking()
            join visit in db.Set<Visit>().AsNoTracking() on rating.VisitId equals visit.Id
            join b in db.Bookings.AsNoTracking() on visit.BookingId equals b.Id
            where b.BranchId == branch && (!stars.HasValue || rating.Stars == stars.Value)
            orderby visit.ArrivedUtc descending, rating.Id
            select new ManagerRating(rating.Id, rating.Stars, rating.ManagerOnlyComment)).Take(100).ToListAsync(ct);
    }

    public async Task<EngagementOutcome> OpenTicketAsync(Guid customer, Guid requestId, Guid? purchaseId, string subject,
        string message, CancellationToken ct = default)
    {
        if (customer == Guid.Empty || requestId == Guid.Empty || purchaseId == Guid.Empty || string.IsNullOrWhiteSpace(subject) ||
            subject.Length > 120 || string.IsNullOrWhiteSpace(message) || message.Length > 1800) return EngagementOutcome.Invalid;
        var title = subject.Trim(); var body = message.Trim();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", customer, ct)) return EngagementOutcome.Forbidden;
        if (purchaseId is Guid purchase && !await db.Set<Purchase>().AnyAsync(p => p.Id == purchase && p.PayerId == customer, ct))
            return EngagementOutcome.Forbidden;
        var previous = await db.Set<SupportTicket>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == requestId, ct);
        if (previous is not null)
        {
            if (previous.OpenedById != customer) return EngagementOutcome.Forbidden;
            return previous.PurchaseId == purchaseId && previous.Subject == title && previous.PrivateMessage == body
                ? EngagementOutcome.Replayed : EngagementOutcome.ChangedRequest;
        }
        db.Add(new SupportTicket { Id = requestId, OpenedById = customer, PurchaseId = purchaseId, Subject = title,
            PrivateMessage = body, State = TicketState.Open, OpenedUtc = clock.GetUtcNow() });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        { return EngagementOutcome.ChangedRequest; }
        await tx.CommitAsync(ct);
        return EngagementOutcome.Saved;
    }

    public Task<List<OwnTicket>> ListOwnTicketsAsync(Guid customer, CancellationToken ct = default) =>
        db.Set<SupportTicket>().AsNoTracking().Where(t => t.OpenedById == customer).OrderByDescending(t => t.OpenedUtc)
            .ThenBy(t => t.Id).Select(t => new OwnTicket(t.Id, t.Subject, t.PrivateMessage, t.State, t.OpenedUtc)).Take(100).ToListAsync(ct);
}
