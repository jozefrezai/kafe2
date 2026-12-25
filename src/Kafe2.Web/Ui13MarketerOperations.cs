using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;



namespace Kafe2.Web;

public static class Ui13MarketerOperations
{
    // Register only on the authenticated marketer group.
    public static void Map(RouteGroupBuilder marketer,bool pendingOwnerEnabled=false)
    {
        marketer.MapGet("/operations", ReadAsync);
        marketer.MapGet("/registration/cities", RegistrationCitiesAsync);
        // Never enable the staged writer before the full onboarding release gate.
        if (pendingOwnerEnabled)
            marketer.MapPost("/registration", RegisterCafeAsync);
        else
            marketer.MapPost("/registration", () => PortalAvailability.Unavailable());
    }

    private static async Task<IResult> RegisterCafeAsync(PendingCafeRegistrationRequest input,HttpContext http,
        OrganizationSessions sessions,KafeDbContext db,TimeProvider clock,CancellationToken ct)
    {
        if(http.Request.Query.Count!=0)return Results.BadRequest();
        var result=await new PendingCafeRegistrationWriter(db,clock).RegisterAsync(sessions,
            http.Request.Cookies[Ui13OrganizationPortal.MarketerCookie],input,ct);
        return result.Outcome switch
        {
            PendingCafeRegistrationOutcome.Created or PendingCafeRegistrationOutcome.Replayed when result.BranchId is Guid branch =>
                Results.Ok(new{branchId=branch,state="pending",replay=result.Outcome==PendingCafeRegistrationOutcome.Replayed}),
            PendingCafeRegistrationOutcome.Unauthorized=>Results.Unauthorized(),
            PendingCafeRegistrationOutcome.Forbidden=>Results.StatusCode(403),
            PendingCafeRegistrationOutcome.Conflict=>Results.Conflict(),
            _=>Results.BadRequest()
        };
    }

    // A branch-specific grant cannot recruit a new branch. Exclude demo cities and
    // return only the city choices this authenticated marketer may use.
    internal const string RegistrationPermission = "Branch.RegisterMarketer";
    internal sealed record RegistrationCity(Guid Id, string Name);

    // Role eligibility alone does not grant recruitment in every city. A branch-specific
    // grant is intentionally ineligible; SQL BIN2 alone still pads trailing spaces.
    internal static IQueryable<Guid?> RegistrationCityGrants(KafeDbContext db, Guid actor) =>
        from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
        join g in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals g.RoleId
        where actor != Guid.Empty && a.UserId == actor && a.BranchId == null &&
            EF.Functions.Collate(g.PermissionKey, "Latin1_General_100_BIN2") == RegistrationPermission &&
            EF.Functions.DataLength(g.PermissionKey) == RegistrationPermission.Length * 2 &&
            (a.CityId == null || db.Cities.Any(c => c.Id == a.CityId))
        select a.CityId;

    internal static IQueryable<RegistrationCity> RegistrationCityChoices(KafeDbContext db, Guid actor)
    {
        var grants = RegistrationCityGrants(db, actor);
        return db.Cities.AsNoTracking().Where(c => c.Name != "بوشهر نمونه" &&
            grants.Any(scope => scope == null || scope == c.Id)).OrderBy(c => c.Name).ThenBy(c => c.Id)
            .Select(c => new RegistrationCity(c.Id, c.Name)).Take(101);
    }

    private static async Task<IResult> RegistrationCitiesAsync(HttpContext http, OrganizationSessions sessions,
        KafeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (http.Request.Query.Count != 0) return Results.BadRequest();
        if (!http.Request.Cookies.TryGetValue(Ui13OrganizationPortal.MarketerCookie, out var bearer) ||
            !OrganizationSessions.IsPortalBearer(bearer, OrganizationPortalRole.Marketer)) return Results.Unauthorized();
        // Keep the existing read-only route, even while the registration writer is disabled.
        if (!db.Database.IsSqlServer() || System.Transactions.Transaction.Current is not null ||
            db.Database.CurrentTransaction is not null || db.Database.CreateExecutionStrategy().RetriesOnFailure ||
            db.Database.GetDbConnection().State != System.Data.ConnectionState.Closed || db.ChangeTracker.Entries().Any())
            return PortalAvailability.Unavailable();
        RegistrationCity[] cities;
        OrganizationSessionPrincipal actor;
        try
        {
            await using (var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct))
            {
                if (await sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Marketer, ct) is not { } current ||
                    !FreshRegistrationActor(current, clock)) return Results.Unauthorized();
                actor = current;
                if (!await RegistrationCityGrants(db, actor.UserId).AnyAsync(ct)) return Results.StatusCode(403);
                cities = await RegistrationCityChoices(db, actor.UserId).ToArrayAsync(ct);
                if (!SameRegistrationActor(actor, await sessions.AuthenticateForPortalAsync(bearer,
                    OrganizationPortalRole.Marketer, ct), clock)) return Results.Unauthorized();
                // Serializable protects the exact grant and city observations until rollback.
                await tx.RollbackAsync(ct);
            }
            if (!FreshRegistrationActor(actor, clock)) return Results.Unauthorized();
            return Results.Ok(new { cities = cities.Take(100), truncated = cities.Length > 100 });
        }
        catch (System.Data.Common.DbException) { return PortalAvailability.Unavailable(); }
        catch (InvalidOperationException) { return PortalAvailability.Unavailable(); }
    }

    internal static bool FreshRegistrationActor(OrganizationSessionPrincipal? actor, TimeProvider clock) =>
        actor is not null && actor.UserId != Guid.Empty && actor.ExpiresUtc > clock.GetUtcNow();
    internal static bool SameRegistrationActor(OrganizationSessionPrincipal prior, OrganizationSessionPrincipal? current,
        TimeProvider clock) => current == prior && FreshRegistrationActor(current, clock);

    private static async Task<IResult> ReadAsync(HttpContext http, OrganizationSessions sessions,
        KafeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
        var principal = await sessions.AuthenticateForPortalAsync(
            http.Request.Cookies[Ui13OrganizationPortal.MarketerCookie], OrganizationPortalRole.Marketer, ct);
        if (principal is null) return Results.Unauthorized();

        var untilUtc = clock.GetUtcNow();
        if (!MarketerInsightsRange.ReadDays(http.Request.Query, out var days) ||
            !MarketerInsightsRange.TryWindow(days, untilUtc, out var fromUtc))
            return Results.BadRequest();

        var actor = principal.UserId;
        var scope = new BranchAccessReader(db).ScopedBranchIds(actor, "Branch.RegisterMarketer");
        var delegated = from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
                        join permission in db.Set<RolePermission>() on assignment.RoleId equals permission.RoleId
                        where assignment.UserId == actor && assignment.BranchId != null &&
                            (permission.PermissionKey == "Offers.Draft" || permission.PermissionKey == "Commission.Configure")
                        select assignment.BranchId;
        // SQL Server equality pads trailing spaces even with a binary sort. Match both
        // the BIN2 label and its actual NVARCHAR byte length before attributing a registration.
        const string exact = "Latin1_General_100_BIN2";
        var registrations = db.Set<AuditRecord>().AsNoTracking().Where(r =>
            r.ActorId == actor &&
            EF.Functions.Collate(r.TargetKind, exact) == "Branch" && EF.Functions.DataLength(r.TargetKind) == 12 &&
            EF.Functions.Collate(r.Action, exact) == "BranchRegistered" && EF.Functions.DataLength(r.Action) == 32 &&
            r.BranchId == r.TargetId && r.RecordedUtc >= fromUtc && r.RecordedUtc < untilUtc);

        // The current role assignment has no reliable grant date. Never infer it from registration.
        var branches = from b in db.Branches.AsNoTracking()
                       join business in db.Businesses on b.BusinessId equals business.Id
                       where business.Type == VenueType.Cafe && scope.Contains(b.Id)
                       let own = business.RecruitedById == actor
                       where (own && registrations.Any(r => r.TargetId == b.Id)) ||
                             (!own && delegated.Contains(b.Id))
                       group b by new { own, b.BusinessReview, b.IsSuspended } into g
                       select new { g.Key.own, g.Key.BusinessReview, g.Key.IsSuspended, Count = g.LongCount() };
        var groups = await branches.ToListAsync(ct);
        object ByCurrentState(bool own)
        {
            var scoped = groups.Where(g => g.own == own).ToArray();
            long Count(ReviewState state) => scoped.Where(g => !g.IsSuspended && g.BusinessReview == state).Sum(g => g.Count);
            var pending = Count(ReviewState.Pending);
            var approved = Count(ReviewState.Accepted);
            var rejected = Count(ReviewState.Rejected);
            var needsChanges = Count(ReviewState.NeedsChanges);
            var suspended = scoped.Where(g => g.IsSuspended).Sum(g => g.Count);
            return new { pending, approved, rejected, needsChanges, suspended,
                unknown = scoped.Sum(g => g.Count) - pending - approved - rejected - needsChanges - suspended };
        }
        return Results.Ok(new
        {
            days, fromUtc, untilUtc,
            registrations = new
            {
                introducedCount = groups.Where(g => g.own).Sum(g => g.Count),
                currentlyApprovedCount = groups.Where(g => g.own && g.BusinessReview == ReviewState.Accepted)
                    .Sum(g => g.Count),
                byCaseState = ByCurrentState(own: true)
            },
            currentAssignments = new { assignedCount = groups.Where(g => !g.own).Sum(g => g.Count),
                byCaseState = ByCurrentState(own: false) },
            earnings = new { status = "unavailable" },
            settlement = new { status = "unavailable" }
        });
    }
}
