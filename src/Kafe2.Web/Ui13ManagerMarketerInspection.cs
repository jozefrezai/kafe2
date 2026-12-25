using System.Data;
using System.Data.Common;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Unarmed preparation for inspecting one already known marketer on one
/// authorized cafe branch. Never lists accounts, returns IDs, mutates grants,
/// reads factor values or claims generic user/role administration.</summary>
internal static class Ui13ManagerMarketerInspection
{
    internal static bool Accepted=>false; // No endpoint, DI registration or configuration bypass.
    private const string Exact="Latin1_General_100_BIN2";
    internal const string Register="Branch.RegisterMarketer",Draft="Offers.Draft",Commission="Commission.Configure";
    private const string Assign="Roles.AssignMarketer";
    private const string Workflow="Ui13MarketerDelegation";
    internal enum Outcome { Unavailable,Invalid,Unauthorized,NotFound,Visible }
    // Existing stored grants are not proof of a later successful TOTP login.
    // MeetsTargetPreconditions does not mean manager has approved a new grant:
    // canonical master permission, CSRF, audit/idempotency and actual write still required.
    internal sealed record Status(bool MeetsTargetPreconditions,bool DraftEffective,bool CommissionEffective,
        bool DraftWorkflowRemovable,bool CommissionWorkflowRemovable);
    internal sealed record Inspection(Outcome State,Status? Value=null);

    internal static string? NormalizeKnownName(string? username)
    {
        if(username is not {Length:>0 and <=256}||username.Any(char.IsControl))return null;
        try{var value=username.Trim().Normalize().ToUpperInvariant();return value.Length is >0 and <=256?value:null;}
        catch(ArgumentException){return null;}
    }
    internal static IQueryable<Guid> ManagerBranches(KafeDbContext db,Guid actor)
    {
        var scope=Ui13ManagerReports.Scope(db,actor,Assign);
        return from b in db.Branches.AsNoTracking()
               join z in db.Businesses.AsNoTracking() on b.BusinessId equals z.Id
               where actor!=Guid.Empty&&z.Type==VenueType.Cafe&&scope.Contains(b.Id)
               select b.Id;
    }

    // Invert the exact branch grant predicate without admitting broad user enumeration.
    // Only the three explicitly supported permission keys can be queried.
    internal static IQueryable<Guid> ScopedUsers(KafeDbContext db,Guid branch,string permission,bool branchOnly=false)
    {
        if(permission is not (Register or Draft or Commission))throw new ArgumentException("Inspection capability only.");
        var length=permission.Length*2;
        return (from b in db.Branches.AsNoTracking()
                from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
                join g in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals g.RoleId
                where b.Id==branch&&EF.Functions.Collate(g.PermissionKey,Exact)==permission&&
                    EF.Functions.DataLength(g.PermissionKey)==length&&
                    (branchOnly?(a.BranchId==b.Id&&a.CityId==null):
                        ((a.BranchId==null&&a.CityId==null)||a.BranchId==b.Id||a.CityId==b.CityId))
                select a.UserId).Distinct();
    }
    internal static IQueryable<Guid> KnownScopedTarget(KafeDbContext db,Guid manager,Guid branch,string normalized)
    {
        var managerBranches=ManagerBranches(db,manager);
        var register=ScopedUsers(db,branch,Register);
        // A dormant marketer may have a prior specific delegation eligible to remove.
        // Narrow lookup to registered branch scope OR an exact branch-specific grant;
        // the latter alone does NOT authorize a response unless workflow shape checks pass.
        var draft=ScopedUsers(db,branch,Draft,branchOnly:true);
        var commission=ScopedUsers(db,branch,Commission,branchOnly:true);
        return db.Users.AsNoTracking().Where(u=>u.Id!=manager&&managerBranches.Contains(branch)&&
            EF.Functions.Collate(u.NormalizedUserName!,Exact)==normalized&&
            EF.Functions.DataLength(u.NormalizedUserName!)==normalized.Length*2&&
            (register.Contains(u.Id)||draft.Contains(u.Id)||commission.Contains(u.Id)))
            .Select(u=>u.Id).Take(2);
    }
    internal static IQueryable<Guid> CredentialReady(KafeDbContext db,Guid target)=>
        db.Users.AsNoTracking().Where(u=>u.Id==target&&u.TwoFactorEnabled&&u.PasswordHash!=null&&u.PasswordHash!=""&&
            u.SecurityStamp!=null&&u.SecurityStamp!="").Select(u=>u.Id);
    internal static IQueryable<Guid> MfaExists(KafeDbContext db,Guid target)=>
        db.Database.SqlQuery<Guid>($"SELECT UserId AS [Value] FROM dbo.OrganizationMfa WHERE UserId={target}");

    internal static IQueryable<Guid> WorkflowRemovable(KafeDbContext db,Guid target,Guid branch,string permission)
    {
        if(permission is not (Draft or Commission))throw new ArgumentException("Delegated capability only.");
        var name=$"{Workflow}.{target:N}.{branch:N}.{permission}";
        var normalized=name.ToUpperInvariant();
        var nameBytes=name.Length*2;var normalizedBytes=normalized.Length*2;var permBytes=permission.Length*2;
        return db.Roles.AsNoTracking().Where(r=>
            EF.Functions.Collate(r.Name!,Exact)==name&&EF.Functions.DataLength(r.Name!)==nameBytes&&
            EF.Functions.Collate(r.NormalizedName!,Exact)==normalized&&EF.Functions.DataLength(r.NormalizedName!)==normalizedBytes&&
            db.Set<RolePermission>().Count(p=>p.RoleId==r.Id)==1&&
            db.Set<RolePermission>().Any(p=>p.RoleId==r.Id&&EF.Functions.Collate(p.PermissionKey,Exact)==permission&&
                EF.Functions.DataLength(p.PermissionKey)==permBytes)&&
            db.Set<ScopedRoleAssignment>().Count(a=>a.RoleId==r.Id)==1&&
            db.Set<ScopedRoleAssignment>().Any(a=>a.RoleId==r.Id&&a.UserId==target&&a.BranchId==branch&&a.CityId==null)&&
            !db.UserRoles.Any(a=>a.RoleId==r.Id)).Select(r=>r.Id);
    }

    internal static Status? VisibleStatus(bool registered,bool credentialReady,bool mfa,bool draftEffective,
        bool commissionEffective,bool draftRemovable,bool commissionRemovable)
    {
        // Do not distinguish whether unrelated/unknown target exists.
        if(!registered&&!draftRemovable&&!commissionRemovable)return null;
        // A workflow-owned branch grant must also be an effective stored grant.
        if(draftRemovable&&!draftEffective||commissionRemovable&&!commissionEffective)return null;
        return new(registered&&credentialReady&&mfa,draftEffective,commissionEffective,draftRemovable,commissionRemovable);
    }

    private static bool Fresh(OrganizationSessionPrincipal? actor,TimeProvider clock)=>
        actor is not null&&actor.UserId!=Guid.Empty&&actor.ExpiresUtc>clock.GetUtcNow();
    private static bool CanBegin(KafeDbContext db)=>db.Database.IsSqlServer()&&
        System.Transactions.Transaction.Current is null&&db.Database.CurrentTransaction is null&&
        !db.Database.CreateExecutionStrategy().RetriesOnFailure&&db.Database.GetDbConnection().State==ConnectionState.Closed&&
        !db.ChangeTracker.Entries().Any();

    // Deliberately unreachable until separately reviewed stage auth/scope/privacy
    // tests and a future explicit route/UI decision. No caller-supplied actor.
    internal static async Task<Inspection> InspectAsync(KafeDbContext db,OrganizationSessions sessions,string? bearer,
        Guid branch,string? username,TimeProvider clock,CancellationToken ct=default)
    {
        if(!Accepted)return new(Outcome.Unavailable);
        if(!OrganizationSessions.IsPortalBearer(bearer, OrganizationPortalRole.Manager))return new(Outcome.Unauthorized);
        var normalized=NormalizeKnownName(username);
        if(branch==Guid.Empty||normalized is null)return new(Outcome.Invalid);
        try{
            if(!CanBegin(db))return new(Outcome.Unavailable);
            Status status;DateTimeOffset expires;
            await using(var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct))
            {
                var actor=await sessions.AuthenticateForPortalAsync(bearer,OrganizationPortalRole.Manager,ct);
                if(!Fresh(actor,clock))return new(Outcome.Unauthorized);
                if(!await ManagerBranches(db,actor!.UserId).AnyAsync(id=>id==branch,ct))
                    return new(Fresh(actor,clock)?Outcome.NotFound:Outcome.Unauthorized);
                var targets=await KnownScopedTarget(db,actor.UserId,branch,normalized).ToArrayAsync(ct);
                if(!Fresh(actor,clock))return new(Outcome.Unauthorized);
                if(targets is not [var target]||target==Guid.Empty)return new(Outcome.NotFound);
                var register=await ScopedUsers(db,branch,Register).AnyAsync(id=>id==target,ct);
                var draft=await ScopedUsers(db,branch,Draft).AnyAsync(id=>id==target,ct);
                var commission=await ScopedUsers(db,branch,Commission).AnyAsync(id=>id==target,ct);
                var draftOwned=await WorkflowRemovable(db,target,branch,Draft).AnyAsync(ct);
                var commissionOwned=await WorkflowRemovable(db,target,branch,Commission).AnyAsync(ct);
                var credential=register&&await CredentialReady(db,target).AnyAsync(ct);
                var mfa=credential&&await MfaExists(db,target).AnyAsync(ct);
                var visible=VisibleStatus(register,credential,mfa,draft,commission,draftOwned,commissionOwned);
                if(visible is null)return new(Fresh(actor,clock)?Outcome.NotFound:Outcome.Unauthorized);
                var current=await sessions.AuthenticateForPortalAsync(bearer,OrganizationPortalRole.Manager,ct);
                if(!Fresh(current,clock)||current!.UserId!=actor.UserId||current.ExpiresUtc!=actor.ExpiresUtc)
                    return new(Outcome.Unauthorized);
                if(!await ManagerBranches(db,actor.UserId).AnyAsync(id=>id==branch,ct))
                    return new(Fresh(actor,clock)?Outcome.NotFound:Outcome.Unauthorized);
                if(!Fresh(actor,clock))return new(Outcome.Unauthorized);
                status=visible;expires=actor.ExpiresUtc;
                await tx.RollbackAsync(ct);
            }
            return expires>clock.GetUtcNow()?new(Outcome.Visible,status):new(Outcome.Unauthorized);
        }
        catch(DbException){return new(Outcome.Unavailable);}
        catch(InvalidOperationException){return new(Outcome.Unavailable);}
    }
}
