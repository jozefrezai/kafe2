using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum PendingCafeRegistrationOutcome { Invalid, Unauthorized, Forbidden, Conflict, Created, Replayed }
public sealed record PendingCafeRegistrationResult(PendingCafeRegistrationOutcome Outcome, Guid? BranchId=null);
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record PendingCafeRegistrationRequest(Guid RequestId, Guid CityId, string? Name, string? Address,
    decimal? Latitude, decimal? Longitude, string? OwnerLogin, string? OwnerPassword)
{
    public override string ToString() => nameof(PendingCafeRegistrationRequest);
}

/// <summary>Creates a non-authenticating provisional owner and a restricted invitation in one transaction.
/// Does not verify a phone, create a customer account, grant a role, create an organization session, or publish.
/// Keep behind the pending-enrollment acceptance gate until the independent owner proves and binds identity.</summary>
public sealed class PendingCafeRegistrationWriter(KafeDbContext db, TimeProvider clock)
{
    private sealed record Prior(Guid BranchId, Guid OwnerId, Guid CityId, string Name, string Address,
        decimal? Latitude, decimal? Longitude, string NormalizedLogin, string PasswordVerifier, int OwnerAcceptance)
    {
        public override string ToString() => nameof(Prior);
    }
    private static readonly PasswordHasher<KafeUser> Hasher = new();
    private static readonly KafeUser Subject = new();

    public async Task<PendingCafeRegistrationResult> RegisterAsync(OrganizationSessions sessions, string? bearer,
        PendingCafeRegistrationRequest request, CancellationToken ct=default)
    {
        if (bearer is not {Length:64} || !bearer.All(char.IsAsciiHexDigit))
            return new(PendingCafeRegistrationOutcome.Unauthorized);
        var login = CafeOwnerEnrollmentCredentials.NormalizeLogin(request.OwnerLogin);
        if (request.RequestId == Guid.Empty || request.CityId == Guid.Empty || login is null ||
            !CafeOwnerEnrollmentCredentials.ValidSecret(request.OwnerPassword) ||
            string.IsNullOrWhiteSpace(request.Name) || request.Name.Length>160 || request.Name.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(request.Address) || request.Address.Length>600 || request.Address.Any(char.IsControl) ||
            request.Latitude is null or < -90 or > 90 || request.Longitude is null or < -180 or > 180)
            return new(PendingCafeRegistrationOutcome.Invalid);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh pending cafe registration context.");
        var name=request.Name.Trim();var address=request.Address.Trim();
        var lat=Math.Round(request.Latitude.Value,6,MidpointRounding.AwayFromZero);
        var lon=Math.Round(request.Longitude.Value,6,MidpointRounding.AwayFromZero);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        if(await sessions.AuthenticateForPortalAsync(bearer,OrganizationPortalRole.Marketer,ct) is not {} actor ||
            !await BookingAllocation.Lock(db,"AspNetUsers",actor.UserId,ct) ||
            await sessions.AuthenticateForPortalAsync(bearer,OrganizationPortalRole.Marketer,ct) is not {} confirmed ||
            confirmed.UserId!=actor.UserId)
            return new(PendingCafeRegistrationOutcome.Unauthorized);
        var allowed=await (from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
            join p in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals p.RoleId
            join c in db.Cities.AsNoTracking() on request.CityId equals c.Id
            where a.UserId==actor.UserId && a.BranchId==null && (a.CityId==null||a.CityId==request.CityId)
                && p.PermissionKey=="Branch.RegisterMarketer" && c.Name!="بوشهر نمونه"
            select a.Id).AnyAsync(ct);
        if(!allowed)return new(PendingCafeRegistrationOutcome.Forbidden);
        var previous=await db.Database.SqlQuery<Prior>($"""
            SELECT b.Id BranchId,z.OwnerId,b.CityId,b.Name,b.Address,b.Latitude,b.Longitude,
                   e.NormalizedLogin,e.PasswordVerifier,b.OwnerAcceptance
            FROM dbo.AuditRecords a
            JOIN dbo.Branches b ON b.Id=a.TargetId
            JOIN dbo.Businesses z ON z.Id=b.BusinessId
            JOIN dbo.CafeOwnerEnrollmentDrafts e ON e.BranchId=b.Id
            WHERE a.ActorId={actor.UserId} AND a.CorrelationId={request.RequestId}
              AND a.Action='PendingOwnerRegistered' AND a.TargetKind='Branch'
              AND z.RecruitedById={actor.UserId} AND e.IssuedById={actor.UserId}
            """).SingleOrDefaultAsync(ct);
        if(previous is not null)
        {
            var same=previous.CityId==request.CityId&&previous.Name==name&&previous.Address==address&&
                previous.Latitude==lat&&previous.Longitude==lon&&previous.NormalizedLogin==login&&
                previous.OwnerAcceptance==(int)ReviewState.Pending&&
                Hasher.VerifyHashedPassword(Subject,previous.PasswordVerifier,request.OwnerPassword!)!=PasswordVerificationResult.Failed;
            return same?new(PendingCafeRegistrationOutcome.Replayed,previous.BranchId):new(PendingCafeRegistrationOutcome.Conflict);
        }
        if(await db.Set<AuditRecord>().AnyAsync(a=>a.ActorId==actor.UserId&&a.CorrelationId==request.RequestId&&
            a.Action=="BranchRegistered"&&a.TargetKind=="Branch",ct))
            return new(PendingCafeRegistrationOutcome.Conflict);
        // Never reuse an existing organizational/customer username, even though
        // the password-only invitation realm is distinct from organization MFA.
        if(await db.Users.AnyAsync(u=>u.NormalizedUserName==login,ct)||
            await db.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM dbo.CafeOwnerEnrollmentDrafts WITH(UPDLOCK,HOLDLOCK)
                WHERE NormalizedLogin={login}
                """).AnyAsync(x=>x>0,ct))
            return new(PendingCafeRegistrationOutcome.Conflict);
        var now=clock.GetUtcNow();
        if(confirmed.ExpiresUtc<=now)return new(PendingCafeRegistrationOutcome.Unauthorized);
        // A structural FK only. There is deliberately no login or password hash on
        // this principal, no phone, no confirmed identity, no role or MFA.
        var provisional=new KafeUser {Id=Guid.NewGuid(),SecurityStamp=Guid.NewGuid().ToString("N")};
        var business=new Business{Id=Guid.NewGuid(),OwnerId=provisional.Id,RecruitedById=actor.UserId,
            Type=VenueType.Cafe,PublicName=name};
        var branch=new Branch{Id=Guid.NewGuid(),BusinessId=business.Id,CityId=request.CityId,Name=name,Address=address,
            Latitude=lat,Longitude=lon,OwnerAcceptance=ReviewState.Pending,BusinessReview=ReviewState.Pending,MapReview=ReviewState.Pending};
        var verifier=CafeOwnerEnrollmentCredentials.Hash(Subject,Hasher,request.OwnerPassword)!;
        db.AddRange(provisional,business,branch,new AuditRecord{Id=Guid.NewGuid(),ActorId=actor.UserId,
            BranchId=branch.Id,TargetId=branch.Id,TargetKind="Branch",CorrelationId=request.RequestId,
            Action="PendingOwnerRegistered",RecordedUtc=now},new AuditRecord{Id=Guid.NewGuid(),ActorId=actor.UserId,
            BranchId=branch.Id,TargetId=branch.Id,TargetKind="Branch",CorrelationId=request.RequestId,
            Action="BranchRegistered",RecordedUtc=now});
        try{
            await db.SaveChangesAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.CafeOwnerEnrollmentDrafts(BranchId,IssuedById,NormalizedLogin,PasswordVerifier,CreatedUtc,ExpiresUtc)
                VALUES({branch.Id},{actor.UserId},{login},{verifier},{now},{now.AddHours(48)});
                """,ct);
            await tx.CommitAsync(ct);
        }
        catch(SqlException ex) when(ex.Number is 2601 or 2627){return new(PendingCafeRegistrationOutcome.Conflict);}
        return new(PendingCafeRegistrationOutcome.Created,branch.Id);
    }
}
