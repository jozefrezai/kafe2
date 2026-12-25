using System.Data;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Exact local scope and replay predicates for manager marketer delegation; never widens the generic reader.</summary>
internal static class Ui13ManagerMarketerGrantPolicy
{
    internal const string Exact="Latin1_General_100_BIN2";
    internal const string Assign="Roles.AssignMarketer",Register="Branch.RegisterMarketer",Draft="Offers.Draft",Commission="Commission.Configure";

    internal static IQueryable<Guid> Scope(KafeDbContext db,Guid actor,string permission)
    {
        if(permission is not (Assign or Register))throw new ArgumentException("Exact delegation scope only.");
        var bytes=permission.Length*2;
        return (from branch in db.Branches.AsNoTracking()
                from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
                join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
                where assignment.UserId==actor&&EF.Functions.Collate(grant.PermissionKey,Exact)==permission&&
                    EF.Functions.DataLength(grant.PermissionKey)==bytes&&
                    ((assignment.BranchId==null&&assignment.CityId==null)||assignment.BranchId==branch.Id||assignment.CityId==branch.CityId)
                select branch.Id).Distinct();
    }
    internal static IQueryable<Branch> CafeBranches(KafeDbContext db,Guid actor)
    {
        var scope=Scope(db,actor,Assign);
        return from branch in db.Branches.AsNoTracking()
               join business in db.Businesses.AsNoTracking() on branch.BusinessId equals business.Id
               where business.Type==VenueType.Cafe&&scope.Contains(branch.Id)
               select branch;
    }
    internal sealed record CountRow(Guid BranchId,string PermissionKey,int Count);
    internal static IQueryable<CountRow> Counts(KafeDbContext db,Guid manager,Guid[] ids)
    {
        var branches=CafeBranches(db,manager);
        var grants=from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
                   join p in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals p.RoleId
                   select new {a.UserId,a.BranchId,a.CityId,p.PermissionKey};
        return (from branch in branches
                join grant in grants on (Guid?)branch.Id equals grant.BranchId
                where ids.Contains(branch.Id)&&
                    ((EF.Functions.Collate(grant.PermissionKey,Exact)==Draft&&EF.Functions.DataLength(grant.PermissionKey)==Draft.Length*2)||
                     (EF.Functions.Collate(grant.PermissionKey,Exact)==Commission&&EF.Functions.DataLength(grant.PermissionKey)==Commission.Length*2))&&
                    grants.Any(eligible=>eligible.UserId==grant.UserId&&
                        EF.Functions.Collate(eligible.PermissionKey,Exact)==Register&&EF.Functions.DataLength(eligible.PermissionKey)==Register.Length*2&&
                        ((eligible.CityId==null&&eligible.BranchId==null)||eligible.CityId==branch.CityId||eligible.BranchId==branch.Id))
                select new {BranchId=branch.Id,grant.UserId,grant.PermissionKey})
            .Distinct().GroupBy(x=>new{x.BranchId,x.PermissionKey})
            .Select(g=>new CountRow(g.Key.BranchId,g.Key.PermissionKey,g.Count()));
    }
    internal static IQueryable<Permission> MasterPermission(KafeDbContext db,string permission)
    {
        if(permission is not (Draft or Commission))throw new ArgumentException("Exact delegated capability only.");
        var bytes=permission.Length*2;
        return db.Set<Permission>().AsNoTracking().Where(p=>EF.Functions.Collate(p.Key,Exact)==permission&&EF.Functions.DataLength(p.Key)==bytes);
    }
    internal static IQueryable<KafeUser> CredentialReady(KafeDbContext db,Guid target)=>
        db.Users.AsNoTracking().Where(u=>u.Id==target&&u.TwoFactorEnabled&&u.PasswordHash!=null&&u.PasswordHash!=""&&u.SecurityStamp!=null&&u.SecurityStamp!="");
    // Enrollment row existence only; never reads any factor, hash or secret and does not prove a future TOTP login.
    internal static IQueryable<Guid> MfaEnrollment(KafeDbContext db,Guid target)=>
        db.Database.SqlQuery<Guid>($"SELECT UserId AS [Value] FROM dbo.OrganizationMfa WHERE UserId={target}");

    internal static bool Fresh(OrganizationSessionPrincipal? principal,TimeProvider clock)=>
        principal is not null&&principal.UserId!=Guid.Empty&&principal.ExpiresUtc>clock.GetUtcNow();
    internal static bool SameFresh(OrganizationSessionPrincipal initial,OrganizationSessionPrincipal? current,TimeProvider clock)=>
        Fresh(current,clock)&&current!.UserId==initial.UserId&&current.ExpiresUtc==initial.ExpiresUtc;
    internal static bool CanBegin(KafeDbContext db)=>
        db.Database.IsSqlServer()&&System.Transactions.Transaction.Current is null&&db.Database.CurrentTransaction is null&&
        !db.Database.CreateExecutionStrategy().RetriesOnFailure&&db.Database.GetDbConnection().State==ConnectionState.Closed&&!db.ChangeTracker.Entries().Any();
    internal static bool ExactReplay(AuditRecord[] prior,Guid actor,Guid request,Guid target,Guid branch,string action,string permission)=>
        prior is [var row]&&row.ActorId==actor&&row.CorrelationId==request&&row.TargetId==target&&row.BranchId==branch&&
        row.TargetKind==Ui13ManagerMarketerDelegation.Kind&&row.Action==action&&row.ReasonCode==permission;
    internal static bool DedicatedRoleShape(IdentityRole<Guid> role,string tag,string permission,string[] permissions,ScopedRoleAssignment[] assignments,Guid target,Guid branch,bool hasIdentityRole)=>
        role.Name==tag&&role.NormalizedName==tag.ToUpperInvariant()&&permissions is [var only]&&only==permission&&
        assignments.Length<=1&&assignments.All(a=>a.RoleId==role.Id&&a.BranchId==branch&&a.CityId==null&&a.UserId==target)&&!hasIdentityRole;
}
