using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>
/// UNARMED, stage-only source candidate. No route registration, no DI, no schema, no actual match
/// binding. This is reviewed-state compare-and-swap, NOT a SQL rowversion or ABA proof.
/// </summary>
internal static class Ui13StageMapApprovalCandidate
{
    internal static bool Accepted => false; // Compile-time policy; configuration cannot arm this candidate.
    internal static readonly Guid Deployment=Guid.Parse("b0b6897f-0d71-4ffe-a33f-c9f9915ab29c");
    // Previously reviewed deterministic synthetic plan IDs only, not a newly created or verified fixture.
    internal static readonly Guid BranchId=Guid.Parse("c2aa1543-66c2-8514-88f3-118117a2b559");
    internal static readonly Guid BusinessId=Guid.Parse("dc15d3dc-4241-89e8-9ddd-efa392bfbace");
    internal static readonly Guid CityId=Guid.Parse("e5a2b250-6721-8cdf-a82a-dd01a9b88cbb");
    internal const string Permission="Branch.MapApprove",Action="ApproveMap",Kind="Branch";
    private const string Exact="Latin1_General_100_BIN2";
    internal static readonly TimeSpan EvidenceLifetime=TimeSpan.FromMinutes(2);
    private static readonly JsonSerializerOptions Json=new()
    {
        PropertyNameCaseInsensitive=false,AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters=true,RespectNullableAnnotations=true,MaxDepth=5
    };
    internal sealed record Snapshot(Guid Id,Guid Business,Guid City,string Name,string Address,decimal? Latitude,decimal? Longitude,
        ReviewState BusinessState,ReviewState OwnerState,ReviewState MapState,bool Suspended);
    internal sealed record Proof(Guid DeploymentId,Guid RequestId,Guid ActorId,string BearerDigest,
        DateTimeOffset IssuedUtc,DateTimeOffset ExpiresUtc,DateTimeOffset SessionExpiresUtc,Snapshot State);
    internal sealed record Confirmation(string? Evidence,bool? Confirm);

    internal static Snapshot Capture(Branch b)=>new(b.Id,b.BusinessId,b.CityId,b.Name,b.Address,b.Latitude,b.Longitude,b.BusinessReview,b.OwnerAcceptance,b.MapReview,b.IsSuspended);
    internal static bool ValidCoordinates(decimal? lat,decimal? lon)=>lat is >=-90 and <=90&&lon is >=-180 and <=180&&
        decimal.Round(lat.Value,6)==lat.Value&&decimal.Round(lon.Value,6)==lon.Value;
    internal static bool Eligible(Snapshot? s)=>s is not null&&s.Id==BranchId&&s.Business==BusinessId&&s.City==CityId&&
        s.Name is {Length:>0 and <=160}&&s.Address is {Length:>0 and <=600}&&ValidCoordinates(s.Latitude,s.Longitude)&&
        s.Suspended&&s.BusinessState==ReviewState.Pending&&s.OwnerState==ReviewState.Accepted&&s.MapState==ReviewState.Pending;
    internal static bool Matches(Snapshot reviewed,Snapshot actual)=>Eligible(reviewed)&&Eligible(actual)&&reviewed==actual;
    internal static bool Fresh(OrganizationSessionPrincipal? principal,DateTimeOffset now)=>principal is not null&&principal.UserId!=Guid.Empty&&principal.ExpiresUtc>now;
    internal static bool SameFresh(OrganizationSessionPrincipal initial,OrganizationSessionPrincipal? current,DateTimeOffset now)=>
        Fresh(current,now)&&current!.UserId==initial.UserId&&current.ExpiresUtc==initial.ExpiresUtc;
    private static bool ValidBearer(string? token)=>OrganizationSessions.IsPortalBearer(token, OrganizationPortalRole.Manager);
    private static string DigestBearer(string token)=>OrganizationSessions.TryPortalBearerDigest(token,OrganizationPortalRole.Manager,out var digest) && digest is not null ? digest : throw new ArgumentException("Invalid manager bearer.");
    private static bool EqualDigest(string? a,string b)=>a is {Length:64}&&a.All(char.IsAsciiHexDigit)&&
        CryptographicOperations.FixedTimeEquals(Convert.FromHexString(a),Convert.FromHexString(b));
    private static IDataProtector Protector(IDataProtectionProvider provider)=>provider.CreateProtector("KAFE2","stage-map-review-snapshot","v2-role-bound",Deployment.ToString("N"));

    // Only future reviewed selected-snapshot service may call this after its exact SQL scope read.
    // This pure seam never claims a bare caller snapshot is an authenticated observation.
    internal static string? SealSyntheticSnapshot(IDataProtectionProvider provider,Snapshot state,OrganizationSessionPrincipal actor,string? token,DateTimeOffset now,Guid request)
    {
        if(!Eligible(state)||!Fresh(actor,now)||!ValidBearer(token)||now.Offset!=TimeSpan.Zero||request==Guid.Empty)return null;
        var until=actor.ExpiresUtc.ToUniversalTime()<now+EvidenceLifetime?actor.ExpiresUtc.ToUniversalTime():now+EvidenceLifetime;
        var proof=new Proof(Deployment,request,actor.UserId,DigestBearer(token!),now,until,actor.ExpiresUtc.ToUniversalTime(),state);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(proof,Json);
        try{return Convert.ToBase64String(Protector(provider).Protect(bytes));}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    internal static Proof? OpenSnapshot(IDataProtectionProvider provider,string? evidence,OrganizationSessionPrincipal actor,string? token,DateTimeOffset now)
    {
        if(evidence is not {Length:>0 and <=8192}||!ValidBearer(token)||!Fresh(actor,now)||now.Offset!=TimeSpan.Zero)return null;
        byte[]? raw=null;
        try
        {
            var cipher=Convert.FromBase64String(evidence);
            if(Convert.ToBase64String(cipher)!=evidence)return null;
            raw=Protector(provider).Unprotect(cipher);
            if(raw.Length>4096)return null;
            var p=JsonSerializer.Deserialize<Proof>(raw,Json);
            if(p is null||p.DeploymentId!=Deployment||p.RequestId==Guid.Empty||p.ActorId!=actor.UserId||
                !EqualDigest(p.BearerDigest,DigestBearer(token!))||p.SessionExpiresUtc!=actor.ExpiresUtc.ToUniversalTime()||
                p.IssuedUtc.Offset!=TimeSpan.Zero||p.ExpiresUtc.Offset!=TimeSpan.Zero||p.SessionExpiresUtc.Offset!=TimeSpan.Zero||
                p.IssuedUtc>now||p.ExpiresUtc<=now||p.ExpiresUtc<=p.IssuedUtc||p.ExpiresUtc-p.IssuedUtc>EvidenceLifetime||
                p.ExpiresUtc>p.SessionExpiresUtc||!Eligible(p.State))return null;
            return p;
        }
        catch(Exception e) when(e is CryptographicException or JsonException or FormatException or ArgumentException or InvalidOperationException){return null;}
        finally{if(raw is not null)CryptographicOperations.ZeroMemory(raw);}
    }

    // Only opaque audit digest, no raw coordinate, address, bearer, or proof. Stable for the protected evidence.
    internal static string Reason(Proof proof)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(proof.State,Json);
        try{return "MapReview-v1-"+Convert.ToHexString(SHA256.HashData(bytes));}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    internal static bool ExactReplay(AuditRecord[] rows,Proof p)=>
        rows is [var a]&&a.ActorId==p.ActorId&&a.CorrelationId==p.RequestId&&a.BranchId==p.State.Id&&a.TargetId==p.State.Id&&
        a.TargetKind==Kind&&a.Action==Action&&a.ReasonCode==Reason(p);

    internal static IQueryable<Guid> Scope(KafeDbContext db,Guid actor)=>
        (from b in db.Branches.AsNoTracking()
         from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
         join g in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals g.RoleId
         where b.Id==BranchId&&actor!=Guid.Empty&&a.UserId==actor&&EF.Functions.Collate(g.PermissionKey,Exact)==Permission&&
             EF.Functions.DataLength(g.PermissionKey)==Permission.Length*2&&
             ((a.BranchId==null&&a.CityId==null)||a.BranchId==b.Id||a.CityId==b.CityId)
         select b.Id).Distinct();

    // Explicit state CAS. No real rowversion exists on Branch; this cannot detect an ABA to the same values.
    internal static IQueryable<Branch> ExactCurrent(KafeDbContext db,Snapshot expected)
    {
        if(!Eligible(expected))throw new ArgumentException("Only a reviewed suspended pending synthetic branch.");
        var nameBytes=expected.Name.Length*2;var addressBytes=expected.Address.Length*2;
        return db.Branches.Where(b=>b.Id==expected.Id&&b.BusinessId==expected.Business&&b.CityId==expected.City&&
            EF.Functions.Collate(b.Name,Exact)==expected.Name&&EF.Functions.DataLength(b.Name)==nameBytes&&
            EF.Functions.Collate(b.Address,Exact)==expected.Address&&EF.Functions.DataLength(b.Address)==addressBytes&&
            b.Latitude==expected.Latitude&&b.Longitude==expected.Longitude&&b.BusinessReview==expected.BusinessState&&
            b.OwnerAcceptance==expected.OwnerState&&b.MapReview==expected.MapState&&b.IsSuspended==expected.Suspended);
    }

    private static bool CanBegin(KafeDbContext db)=>db.Database.IsSqlServer()&&System.Transactions.Transaction.Current is null&&
        db.Database.CurrentTransaction is null&&!db.Database.CreateExecutionStrategy().RetriesOnFailure&&
        db.Database.GetDbConnection().State==ConnectionState.Closed&&!db.ChangeTracker.Entries().Any();
    private static bool StageRequest(HttpContext http,IConfiguration config,IWebHostEnvironment env,KafeDbContext db,string method)
    {
        var origin=http.Request.Headers.Origin;
        if(!Accepted||(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))||
            !env.IsProduction()||http.Request.Method!=method||http.Request.Query.Count!=0||
            !IsolatedStageProfile.IsExpectedRequest(http)||
            !IsolatedStageDataProtection.MatchesActualScope(config,env.ContentRootPath,AppContext.BaseDirectory)||
            !CanBegin(db))return false;
        // Exact runtime scoped connection only. Never owner/provision fallback. Program's sealed
        // DP and normal stage activation are also prerequisites; no registration of this class exists.
        try
        {
            var sql=new SqlConnectionStringBuilder(db.Database.GetConnectionString());
            return sql.DataSource=="db89674.databaseasp.net"&&sql.InitialCatalog=="db89674"&&sql.UserID=="db89674_runtime"&&
                !sql.IntegratedSecurity&&!sql.TrustServerCertificate&&!sql.PersistSecurityInfo&&sql.ConnectRetryCount==0&&
                (sql.Encrypt==SqlConnectionEncryptOption.Mandatory||sql.Encrypt==SqlConnectionEncryptOption.Strict);
        }
        catch(ArgumentException){return false;}
    }
    private static Task<bool> MarkerSafe(KafeDbContext db,CancellationToken ct)=>
        db.Database.SqlQuery<int>($"""
        SELECT CONVERT(int,CASE WHEN (SELECT COUNT_BIG(*) FROM dbo.Kafe2StageMarker)=1
          AND EXISTS(SELECT 1 FROM dbo.Kafe2StageMarker WHERE DeploymentId={Deployment} AND SchemaVersion=3 AND SyntheticOnly=1 AND OutboundIntegrationsEnabled=0)
          AND NOT EXISTS(SELECT 1 FROM dbo.IntegrationRevisions) THEN 1 ELSE 0 END) AS [Value]
        """).AnyAsync(x=>x==1,ct);

    // Not mapped anywhere. Both entry points fail before reading HTTP, stage settings, credentials or DB.
    internal static async Task<IResult> PrepareUnarmedAsync(HttpContext http,IConfiguration config,IWebHostEnvironment env,KafeDbContext db,
        OrganizationSessions sessions,IDataProtectionProvider keys,TimeProvider clock,string? token,Guid branch,CancellationToken ct)
    {
        if(!Accepted)return PortalAvailability.Unavailable();
        http.Response.Headers.CacheControl="private, no-store";
        if(branch!=BranchId||!ValidBearer(token)||!StageRequest(http,config,env,db,"GET"))return PortalAvailability.Unavailable();
        try
        {
            string? evidence=null;Snapshot? state=null;OrganizationSessionPrincipal? actor=null;
            await using(var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct))
            {
                actor=await sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,ct);
                if(!Fresh(actor,clock.GetUtcNow()))return Results.Unauthorized();
                if(!await MarkerSafe(db,ct))return PortalAvailability.Unavailable();
                var allowed=Scope(db,actor!.UserId);
                var b=await db.Branches.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==branch&&allowed.Contains(x.Id),ct);
                if(b is null)return Results.NotFound();
                state=Capture(b);if(!Eligible(state))return Results.Conflict();
                var current=await sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,ct);
                if(!SameFresh(actor,current,clock.GetUtcNow()))return Results.Unauthorized();
                evidence=SealSyntheticSnapshot(keys,state,actor,token,clock.GetUtcNow(),Guid.NewGuid());
                if(evidence is null)return PortalAvailability.Unavailable();
                await tx.RollbackAsync(ct);
            }
            if(!Fresh(actor,clock.GetUtcNow())||state is null||evidence is null||
                OpenSnapshot(keys,evidence,actor!,token,clock.GetUtcNow()) is null)return Results.Unauthorized();
            // Future privately selected synthetic coordinate review only, never normal list/public map.
            return Results.Ok(new{branchId=state.Id,branchName=state.Name,latitude=state.Latitude,longitude=state.Longitude,approvalEvidence=evidence});
        }
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
    }

    internal static async Task<IResult> ApplyUnarmedAsync(HttpContext http,IConfiguration config,IWebHostEnvironment env,KafeDbContext db,
        OrganizationSessions sessions,IDataProtectionProvider keys,TimeProvider clock,string? token,Guid branch,Confirmation command,CancellationToken ct)
    {
        if(!Accepted)return PortalAvailability.Unavailable();
        http.Response.Headers.CacheControl="private, no-store";
        if(branch!=BranchId||!ValidBearer(token)||!StageRequest(http,config,env,db,"POST"))return PortalAvailability.Unavailable();
        if(command.Confirm is not true||command.Evidence is not {Length:>0 and <=8192})return Results.BadRequest();
        try
        {
            await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            var actor=await sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,ct);
            if(!Fresh(actor,clock.GetUtcNow()))return Results.Unauthorized();
            if(!await MarkerSafe(db,ct))return PortalAvailability.Unavailable();
            var proof=OpenSnapshot(keys,command.Evidence,actor!,token,clock.GetUtcNow());
            if(proof is null||proof.State.Id!=branch)return Results.Conflict();
            if(!await Scope(db,actor!.UserId).AnyAsync(ct))return Results.NotFound();
            // Serialize coordinates, identity and suspension review under the same branch row/range lock.
            var locked=await db.Database.SqlQuery<Guid>($"SELECT Id AS [Value] FROM dbo.Branches WITH (UPDLOCK,HOLDLOCK) WHERE Id={branch}").SingleOrDefaultAsync(ct);
            if(locked!=branch)return Results.NotFound();
            var prior=await db.Set<AuditRecord>().AsNoTracking().Where(a=>a.ActorId==actor.UserId&&a.CorrelationId==proof.RequestId).Take(2).ToArrayAsync(ct);
            if(prior.Length>0)
            {
                if(!ExactReplay(prior,proof))return Results.Conflict();
                var current=await sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,ct);
                if(!SameFresh(actor,current,clock.GetUtcNow())||proof.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
                await tx.RollbackAsync(ct);
                if(!Fresh(actor,clock.GetUtcNow())||proof.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
                return Results.Ok(new{status="replayed"}); // historical audit only, not claim current state unchanged
            }
            var b=await db.Branches.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==branch,ct);
            if(b is null||!Matches(proof.State,Capture(b)))return Results.Conflict();
            if(!Fresh(actor,clock.GetUtcNow())||proof.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            var changed=await ExactCurrent(db,proof.State).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.MapReview,ReviewState.Accepted),ct);
            if(changed!=1)return Results.Conflict();
            db.Add(new AuditRecord
            {
                Id=Guid.NewGuid(),ActorId=actor.UserId,BranchId=branch,CorrelationId=proof.RequestId,
                TargetId=branch,TargetKind=Kind,Action=Action,ReasonCode=Reason(proof),RecordedUtc=clock.GetUtcNow()
            });
            await db.SaveChangesAsync(ct);
            var final=await sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,ct);
            if(!SameFresh(actor,final,clock.GetUtcNow())||proof.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            if(!await Scope(db,actor.UserId).AnyAsync(ct))return Results.NotFound();
            if(!Fresh(actor,clock.GetUtcNow())||proof.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            // MapReview only. BusinessReview stays Pending; IsSuspended remains true. No public admission/resume.
            await tx.CommitAsync(ct);
            return Results.Ok(new{status="changed"}); // never report denial after a committed action
        }
        catch(SqlException e) when(e.Number is 1205 or 2601 or 2627){return Results.Conflict();}
        catch(DbUpdateException e) when(e.InnerException is SqlException{Number:1205 or 2601 or 2627}){return Results.Conflict();}
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(DbUpdateException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
    }
}
