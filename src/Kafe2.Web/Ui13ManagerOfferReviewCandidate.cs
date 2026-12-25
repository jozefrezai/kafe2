using System.Data;
using System.Data.Common;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>UNARMED candidate for the exact normal manager queue. No route/DI registration or runtime switch.</summary>
internal static class Ui13ManagerOfferReviewCandidate
{
    internal static bool Accepted=>false;
    internal const string Permission="Offers.Review";
    private const string Exact="Latin1_General_100_BIN2";
    internal static readonly TimeZoneInfo Bushehr=TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
    internal sealed record CommandProof(string? ExpectedVersion,bool? Confirm);
    internal sealed record Snapshot(Guid Id,Guid BranchId,byte[] Version,DateOnly First,DateOnly Last,TimeOnly Starts,TimeOnly Ends,
        int Discount,ReviewState Owner,ReviewState Manager,DateTimeOffset? Stopped);
    internal sealed record QueueRow(Guid Id,Guid BranchId,byte[] Version,string BranchName,ReviewState BranchBusinessReview,bool BranchSuspended,
        int DiscountBasisPoints,DateOnly FirstLocalDate,DateOnly LastLocalDate,TimeOnly StartsAtLocal,TimeOnly EndsAtLocal,int QuotaPerWindow);
    internal static IQueryable<Guid> Scope(KafeDbContext db,Guid actor)=>
        (from branch in db.Branches.AsNoTracking()
         from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
         join g in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals g.RoleId
         where actor!=Guid.Empty&&a.UserId==actor&&EF.Functions.Collate(g.PermissionKey,Exact)==Permission&&
             EF.Functions.DataLength(g.PermissionKey)==Permission.Length*2&&
             ((a.BranchId==null&&a.CityId==null)||a.BranchId==branch.Id||a.CityId==branch.CityId)
         select branch.Id).Distinct();

    // Future read route must authenticate and materialize within a short read-only serializable lease,
    // verify every touched BranchId (including row101) and local expiry, then emit only the prior DTO.
    internal static IQueryable<QueueRow> Query(KafeDbContext db,Guid actor,bool approved,DateTimeOffset now)
    {
        var local=TimeZoneInfo.ConvertTime(now,Bushehr).DateTime;
        var today=DateOnly.FromDateTime(local);var yesterday=today>DateOnly.MinValue?today.AddDays(-1):today;
        var time=TimeOnly.FromDateTime(local);var review=approved?ReviewState.Accepted:ReviewState.Pending;
        var allowed=Scope(db,actor);
        return (from offer in db.Set<BranchOffer>().AsNoTracking()
                join branch in db.Branches.AsNoTracking() on offer.BranchId equals branch.Id
                where allowed.Contains(branch.Id)&&offer.StoppedUtc==null&&
                    (offer.LastLocalDate>=today||(approved&&offer.LastLocalDate==yesterday&&offer.StartsAtLocal>offer.EndsAtLocal&&time<offer.EndsAtLocal))&&
                    offer.OwnerApproval==ReviewState.Accepted&&offer.ManagerApproval==review
                orderby offer.LastLocalDate,offer.FirstLocalDate,branch.Name,offer.Id
                select new QueueRow(offer.Id,branch.Id,offer.Version,branch.Name,branch.BusinessReview,branch.IsSuspended,
                    offer.DiscountBasisPoints,offer.FirstLocalDate,offer.LastLocalDate,offer.StartsAtLocal,offer.EndsAtLocal,offer.QuotaPerWindow)).Take(101);
    }
    internal static Snapshot Capture(BranchOffer o)=>new(o.Id,o.BranchId,o.Version.ToArray(),o.FirstLocalDate,o.LastLocalDate,
        o.StartsAtLocal,o.EndsAtLocal,o.DiscountBasisPoints,o.OwnerApproval,o.ManagerApproval,o.StoppedUtc);
    internal static bool TryVersion(string? text,out byte[] version)
    {
        version=new byte[8];
        return text is {Length:12}&&Convert.TryFromBase64String(text,version,out var size)&&size==version.Length&&Convert.ToBase64String(version)==text;
    }
    internal static bool Fresh(OrganizationSessionPrincipal? actor,DateTimeOffset now)=>
        actor is not null&&actor.UserId!=Guid.Empty&&actor.ExpiresUtc>now;
    internal static bool SameFresh(OrganizationSessionPrincipal first,OrganizationSessionPrincipal? latest,DateTimeOffset now)=>
        Fresh(latest,now)&&latest!.UserId==first.UserId&&latest.ExpiresUtc==first.ExpiresUtc;

    // One immutable original snapshot, exact old rowversion. Re-evaluate the *same* original
    // policy immediately before COMMIT so midnight/window changes while waiting cannot approve stale offers.
    internal static OfferWriteOutcome Validate(Snapshot original,Guid offerId,byte[] expected,ManagerOfferCommand command,DateTimeOffset now,int? floor)
    {
        if(offerId==Guid.Empty||expected is not {Length:8}||!Enum.IsDefined(command))return OfferWriteOutcome.Invalid;
        if(original.Id!=offerId||original.BranchId==Guid.Empty||original.Version is not {Length:8}||
            !original.Version.AsSpan().SequenceEqual(expected)||original.Stopped is not null||
            original.Owner!=ReviewState.Accepted||original.Manager!=(command==ManagerOfferCommand.Stop?ReviewState.Accepted:ReviewState.Pending))
            return OfferWriteOutcome.Conflict;
        if(original.First>original.Last||original.Starts==original.Ends||
            (command==ManagerOfferCommand.Approve&&original.Starts>original.Ends&&original.Last==DateOnly.MaxValue))
            return OfferWriteOutcome.Invalid;
        var local=TimeZoneInfo.ConvertTime(now,Bushehr).DateTime;
        var today=DateOnly.FromDateTime(local);var time=TimeOnly.FromDateTime(local);
        var overnightTail=command==ManagerOfferCommand.Stop&&today>DateOnly.MinValue&&original.Last==today.AddDays(-1)&&
            original.Starts>original.Ends&&time<original.Ends;
        var finishedToday=command==ManagerOfferCommand.Approve&&original.Last==today&&original.Starts<original.Ends&&time>=original.Ends;
        if(finishedToday||(!overnightTail&&original.Last<today))return OfferWriteOutcome.Conflict;
        // Never introduce a business ceiling below 100%. The existing independent zero-due publication
        // interlock remains closed until actual normal checkout lifecycle acceptance.
        if(command==ManagerOfferCommand.Approve&&(floor is not int minimum||!PublicOfferPublicationPolicy.CanPublish(minimum,original.Discount)))
            return OfferWriteOutcome.Invalid;
        return OfferWriteOutcome.Updated;
    }

    private static bool CanBegin(KafeDbContext db)=>db.Database.IsSqlServer()&&System.Transactions.Transaction.Current is null&&
        db.Database.CurrentTransaction is null&&!db.Database.CreateExecutionStrategy().RetriesOnFailure&&
        db.Database.GetDbConnection().State==ConnectionState.Closed&&!db.ChangeTracker.Entries().Any();
    private static IResult Result(OfferWriteOutcome outcome,ManagerOfferCommand command)=>
        outcome switch
        {
            OfferWriteOutcome.Updated=>Results.Ok(new{status=command switch{ManagerOfferCommand.Approve=>"approved",ManagerOfferCommand.Stop=>"stopped",_=>"rejected"}}),
            OfferWriteOutcome.Invalid when command==ManagerOfferCommand.Approve=>Results.UnprocessableEntity(new{status="discount-not-currently-publishable"}),
            OfferWriteOutcome.Forbidden or OfferWriteOutcome.Missing=>Results.NotFound(),
            OfferWriteOutcome.Conflict=>Results.Conflict(new{status="stale-offer"}),
            _=>Results.BadRequest()
        };

    // Not mapped. No runtime config can arm. Do not retain both old and candidate normal mutation routes.
    internal static async Task<IResult> DecideUnarmedAsync(HttpContext http,OrganizationSessions sessions,KafeDbContext db,TimeProvider clock,
        string cookie,Guid offerId,CommandProof proof,ManagerOfferCommand command,CancellationToken ct)
    {
        if(!Accepted)return PortalAvailability.Unavailable();
        http.Response.Headers.CacheControl="private, no-store";
        if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
        if(!HttpMethods.IsPost(http.Request.Method))return Results.StatusCode(405);
        var origin=http.Request.Headers.Origin;
        if(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal))return Results.StatusCode(403);
        if(!http.Request.Cookies.TryGetValue(cookie,out var bearer)||!OrganizationSessions.IsPortalBearer(bearer, OrganizationPortalRole.Manager))return Results.Unauthorized();
        if(http.Request.Query.Count!=0||offerId==Guid.Empty||proof.Confirm is not true||!TryVersion(proof.ExpectedVersion,out var version)||!Enum.IsDefined(command))return Results.BadRequest();
        try
        {
            if(!CanBegin(db))return PortalAvailability.Unavailable();
            // The same scoped DbContext is injected into OrganizationSessions and this method.
            // Preserve rowversion and the global floor application lock; all commands get one serializable lease.
            await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            var actor=await sessions.AuthenticateForPortalAsync(bearer,OrganizationPortalRole.Manager,ct);
            if(!Fresh(actor,clock.GetUtcNow()))return Results.Unauthorized();
            int? floor=command==ManagerOfferCommand.Approve?
                (await new GlobalOfferFloorStore(db,clock).ReadForMutationAsync(ct)).MinimumBasisPoints:null;
            if(!Fresh(actor,clock.GetUtcNow()))return Results.Unauthorized();
            var allowed=Scope(db,actor!.UserId);
            var offer=await db.Set<BranchOffer>().SingleOrDefaultAsync(o=>o.Id==offerId&&allowed.Contains(o.BranchId),ct);
            if(offer is null)return Results.NotFound();
            var original=Capture(offer);
            var outcome=Validate(original,offerId,version,command,clock.GetUtcNow(),floor);
            if(outcome!=OfferWriteOutcome.Updated)return Result(outcome,command);
            if(!Fresh(actor,clock.GetUtcNow()))return Results.Unauthorized();
            // Explicit narrow mutation only, original EF BranchOffer.Version concurrency token retained.
            var changedAt=clock.GetUtcNow();
            if(command==ManagerOfferCommand.Stop)offer.StoppedUtc=changedAt;
            else offer.ManagerApproval=command==ManagerOfferCommand.Approve?ReviewState.Accepted:ReviewState.Rejected;
            db.Add(new AuditRecord
            {
                Id=Guid.NewGuid(),ActorId=actor.UserId,BranchId=offer.BranchId,CorrelationId=Guid.NewGuid(),TargetId=offer.Id,TargetKind="BranchOffer",
                Action=command switch{ManagerOfferCommand.Approve=>"OfferApproved",ManagerOfferCommand.Stop=>"OfferStopped",_=>"OfferRejected"},RecordedUtc=changedAt
            });
            await db.SaveChangesAsync(ct);
            var latest=await sessions.AuthenticateForPortalAsync(bearer,OrganizationPortalRole.Manager,ct);
            if(!SameFresh(actor,latest,clock.GetUtcNow()))return Results.Unauthorized();
            if(!await Scope(db,actor.UserId).AnyAsync(id=>id==original.BranchId,ct))return Results.NotFound();
            if(!Fresh(actor,clock.GetUtcNow()))return Results.Unauthorized();
            outcome=Validate(original,offerId,version,command,clock.GetUtcNow(),floor);
            if(outcome!=OfferWriteOutcome.Updated)return Result(outcome,command);
            if(!Fresh(actor,clock.GetUtcNow()))return Results.Unauthorized();
            await tx.CommitAsync(ct);
            return Result(OfferWriteOutcome.Updated,command); // no postcommit false denial
        }
        catch(DbUpdateConcurrencyException){return Results.Conflict(new{status="stale-offer"});}
        catch(SqlException e) when(e.Number==1205){return Results.Conflict(new{status="stale-offer"});}
        catch(DbUpdateException e) when(e.InnerException is SqlException{Number:1205}){return Results.Conflict(new{status="stale-offer"});}
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(DbUpdateException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
    }
}
