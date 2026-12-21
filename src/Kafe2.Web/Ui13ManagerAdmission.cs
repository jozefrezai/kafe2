using System.Text.Json.Serialization;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Manager-only adapter for the authoritative BranchAdmission workflow.</summary>
internal static class Ui13ManagerAdmission
{
    private const string AdmissionPermission = "Branch.Admission";
    private const int MaxQueue = 100;
    private const string OfferReviewPermission = "Offers.Review";
    private static readonly TimeZoneInfo BushehrTime = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record DecisionRequest(string? Decision, string? Reason, string? ExpectedState);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record SuspensionRequest(bool? Suspended, bool? ExpectedSuspended, string? Reason);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record OfferQueueCommandRequest(string? ExpectedVersion, bool? Confirm);

    internal static void Map(RouteGroupBuilder manager, string managerCookie)
    {
        Ui13ManagerRatings.Map(manager, managerCookie);
        Ui13ManagerNoShowRefunds.Map(manager, managerCookie);
        Ui13ManagerInvoiceDisputes.Map(manager, managerCookie);
        Ui13ManagerMapReadiness.Map(manager, managerCookie);
        var routes = manager.MapGroup("/admission");
        routes.AddEndpointFilter(async (call, next) =>
        {
            var http = call.HttpContext;
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            if (!HttpMethods.IsGet(http.Request.Method) &&
                !string.Equals(http.Request.Headers.Origin.ToString(), $"https://{http.Request.Host.Value}", StringComparison.Ordinal))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            return await next(call);
        });
        routes.MapGet("/access", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            if (await Authenticate(http, sessions, managerCookie, ct) is not { } actor) return Results.Unauthorized();
            return await new BranchAccessReader(db).ScopedBranchIds(actor.UserId, AdmissionPermission).AnyAsync(ct)
                ? Results.NoContent() : Results.StatusCode(StatusCodes.Status403Forbidden);
        });
        routes.MapGet("", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            if (await Authenticate(http, sessions, managerCookie, ct) is not { } actor) return Results.Unauthorized();
            var allowed = new BranchAccessReader(db).ScopedBranchIds(actor.UserId, AdmissionPermission);
            if (!await allowed.AnyAsync(ct)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var results = await db.Branches.AsNoTracking().Where(b => allowed.Contains(b.Id))
                .OrderBy(b => b.Name).ThenBy(b => b.Id)
                .Select(b => new { b.Id, b.Name, b.BusinessReview, b.OwnerAcceptance, b.MapReview, b.IsSuspended })
                .Take(MaxQueue + 1).ToListAsync(ct);
            return Results.Ok(new { branches = results.Take(MaxQueue), truncated = results.Count > MaxQueue });
        });
        routes.MapGet("/offers/access", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            if (await Authenticate(http, sessions, managerCookie, ct) is not { } actor) return Results.Unauthorized();
            return await new BranchAccessReader(db).ScopedBranchIds(actor.UserId, OfferReviewPermission).AnyAsync(ct)
                ? Results.NoContent() : Results.StatusCode(StatusCodes.Status403Forbidden);
        });
        routes.MapGet("/offers", (HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct)
            => ReadOffers(http, sessions, db, clock, managerCookie, approved: false, ct));
        routes.MapGet("/offers/approved", (HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct)
            => ReadOffers(http, sessions, db, clock, managerCookie, approved: true, ct));

        static async Task<IResult> ReadOffers(HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock,
            string managerCookie, bool approved, CancellationToken ct)
        {
            if (await Authenticate(http, sessions, managerCookie, ct) is not { } actor) return Results.Unauthorized();
            var allowed = new BranchAccessReader(db).ScopedBranchIds(actor.UserId, OfferReviewPermission);
            if (!await allowed.AnyAsync(ct)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), BushehrTime).DateTime;
            var today = DateOnly.FromDateTime(local);
            var yesterday = today > DateOnly.MinValue ? today.AddDays(-1) : today;
            var time = TimeOnly.FromDateTime(local);
            var review = approved ? ReviewState.Accepted : ReviewState.Pending;
            var results = await (from offer in db.Set<BranchOffer>().AsNoTracking()
                join branch in db.Branches.AsNoTracking() on offer.BranchId equals branch.Id
                where allowed.Contains(branch.Id) && offer.StoppedUtc == null
                      && (offer.LastLocalDate >= today || (approved && offer.LastLocalDate == yesterday &&
                          offer.StartsAtLocal > offer.EndsAtLocal && time < offer.EndsAtLocal))
                      && offer.OwnerApproval == ReviewState.Accepted && offer.ManagerApproval == review
                orderby offer.LastLocalDate, offer.FirstLocalDate, branch.Name, offer.Id
                select new { offer.Id, offer.Version, branchName = branch.Name, branchBusinessReview = branch.BusinessReview, branchSuspended = branch.IsSuspended,
                    offer.DiscountBasisPoints, offer.FirstLocalDate, offer.LastLocalDate,
                    offer.StartsAtLocal, offer.EndsAtLocal, offer.QuotaPerWindow })
                .Take(MaxQueue + 1).ToListAsync(ct);
            return Results.Ok(new { offers = results.Take(MaxQueue), truncated = results.Count > MaxQueue,
                minimumDiscountBasisPoints = new CheckoutPolicy().MinimumDiscountBasisPoints });
        }
        // The review transitions change offer eligibility, never existing financial records.
        routes.MapPost("/offers/{offerId:guid}/approve", (Guid offerId, OfferQueueCommandRequest proof,
            HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct)
            => DecideOffer(offerId, proof, http, sessions, db, clock, managerCookie, ManagerOfferCommand.Approve, ct));
        routes.MapPost("/offers/{offerId:guid}/reject", (Guid offerId, OfferQueueCommandRequest proof,
            HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct)
            => DecideOffer(offerId, proof, http, sessions, db, clock, managerCookie, ManagerOfferCommand.Reject, ct));
        routes.MapPost("/offers/{offerId:guid}/stop", (Guid offerId, OfferQueueCommandRequest proof,
            HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct)
            => DecideOffer(offerId, proof, http, sessions, db, clock, managerCookie, ManagerOfferCommand.Stop, ct));

        static async Task<IResult> DecideOffer(Guid offerId, OfferQueueCommandRequest proof, HttpContext http,
            OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, string managerCookie, ManagerOfferCommand command, CancellationToken ct)
        {
            if (await Authenticate(http, sessions, managerCookie, ct) is not { } actor) return Results.Unauthorized();
            if (offerId == Guid.Empty || proof.Confirm is not true || !TryOfferVersion(proof.ExpectedVersion, out var version))
                return Results.BadRequest();
            var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), BushehrTime).DateTime;
            var today = DateOnly.FromDateTime(local);
            var workflow = new OfferWorkflow(db, clock);
            var outcome = command switch
            {
                ManagerOfferCommand.Approve => await workflow.ApproveFromManagerQueueAsync(actor.UserId, offerId, version, today,
                    TimeOnly.FromDateTime(local), new CheckoutPolicy().MinimumDiscountBasisPoints, ct),
                ManagerOfferCommand.Stop => await workflow.StopFromManagerQueueAsync(actor.UserId, offerId, version, today, TimeOnly.FromDateTime(local), ct),
                _ => await workflow.RejectFromManagerQueueAsync(actor.UserId, offerId, version, today, ct)
            };
            return outcome switch
            {
                OfferWriteOutcome.Updated => Results.Ok(new { status = command switch
                    { ManagerOfferCommand.Approve => "approved", ManagerOfferCommand.Stop => "stopped", _ => "rejected" } }),
                OfferWriteOutcome.Invalid when command == ManagerOfferCommand.Approve =>
                    Results.UnprocessableEntity(new { status = "discount-not-currently-publishable" }),
                OfferWriteOutcome.Forbidden or OfferWriteOutcome.Missing => Results.NotFound(),
                OfferWriteOutcome.Conflict => Results.Conflict(new { status = "stale-offer" }),
                _ => Results.BadRequest()
            };
        }
        routes.MapGet("/{branchId:guid}", async (Guid branchId, HttpContext http, OrganizationSessions sessions, KafeDbContext db,
            CancellationToken ct) =>
        {
            if (await Authenticate(http, sessions, managerCookie, ct) is not { } actor) return Results.Unauthorized();
            var allowed = new BranchAccessReader(db).ScopedBranchIds(actor.UserId, AdmissionPermission);
            var branch = await db.Branches.AsNoTracking().Where(b => b.Id == branchId && allowed.Contains(b.Id))
                .Select(b => new { b.Id, b.Name, b.BusinessReview, b.OwnerAcceptance, b.MapReview, b.IsSuspended }).SingleOrDefaultAsync(ct);
            return branch is null ? Results.NotFound() : Results.Ok(branch);
        });
        routes.MapPost("/{branchId:guid}/suspension", async (Guid branchId, SuspensionRequest proof, HttpContext http,
            OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (await Authenticate(http, sessions, managerCookie, ct) is not { } actor) return Results.Unauthorized();
            if (proof.Suspended is not bool suspended || proof.ExpectedSuspended is not bool expected || proof.Reason is null)
                return Results.BadRequest();
            return (await new BranchAdmission(db, clock).SetSuspensionAsync(actor.UserId, branchId, suspended, expected, proof.Reason, ct)) switch
            {
                BranchDecisionOutcome.Changed => Results.Ok(new { status = "changed" }),
                BranchDecisionOutcome.Unchanged => Results.Ok(new { status = "unchanged" }),
                BranchDecisionOutcome.Forbidden or BranchDecisionOutcome.Missing => Results.NotFound(),
                BranchDecisionOutcome.PrerequisiteMissing => Results.Conflict(new { status = "prerequisite-missing" }),
                _ => Results.BadRequest()
            };
        });
        routes.MapPost("/{branchId:guid}/decision", async (Guid branchId, DecisionRequest proof, HttpContext http,
            OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (await Authenticate(http, sessions, managerCookie, ct) is not { } actor) return Results.Unauthorized();
            if (branchId == Guid.Empty || !TryDecision(proof, out var decision, out var expected))
                return Results.BadRequest();

            var service = new BranchAdmission(db, clock);
            var result = await service.DecideBusinessAsync(actor.UserId, branchId, decision, expected, proof.Reason!, ct);
            return result switch
            {
                BranchDecisionOutcome.Changed => Results.Ok(new { status = "changed" }),
                BranchDecisionOutcome.Unchanged => Results.Ok(new { status = "unchanged" }),
                BranchDecisionOutcome.Forbidden or BranchDecisionOutcome.Missing => Results.NotFound(),
                BranchDecisionOutcome.PrerequisiteMissing => Results.Conflict(new { status = "prerequisite-missing" }),
                BranchDecisionOutcome.Stale => Results.Conflict(new { status = "stale-review" }),
                _ => Results.BadRequest()
            };
        });
    }

    private static bool TryOfferVersion(string? text, out byte[] version)
    {
        version = new byte[8];
        return text is { Length: 12 } && Convert.TryFromBase64String(text, version, out var size) &&
            size == version.Length && Convert.ToBase64String(version) == text;
    }

    private static Task<OrganizationSessionPrincipal?> Authenticate(HttpContext http, OrganizationSessions sessions,
        string cookie, CancellationToken ct) =>
        sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Manager, ct);

    private static bool TryDecision(DecisionRequest proof, out BranchDecisionKind decision, out ReviewState expected)
    {
        decision = proof.Decision switch
        {
            "approve" when proof.Reason == "requirements-verified" => BranchDecisionKind.ApproveBusiness,
            "reject" when proof.Reason is "location" or "owner-verification" or "existing-evidence" or "business-information" => BranchDecisionKind.RejectBusiness,
            "request-corrections" when proof.Reason is "location" or "owner-verification" or "existing-evidence" or "business-information" => BranchDecisionKind.RequestCorrections,
            _ => 0
        };
        expected = proof.ExpectedState switch
        {
            "pending" => ReviewState.Pending,
            "accepted" => ReviewState.Accepted,
            "rejected" => ReviewState.Rejected,
            "needs-changes" => ReviewState.NeedsChanges,
            _ => (ReviewState)byte.MaxValue
        };
        return decision != 0 && Enum.IsDefined(expected);
    }
}
