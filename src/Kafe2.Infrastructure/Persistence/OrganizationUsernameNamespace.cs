using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

// Shared transaction-owned reservation fence for normal organizational username
// claim writers only. One fixed DB-scoped lock (not a per-string hash) because
// the Identity storage collation can equate different canonical ASCII strings.
// No schema, auth, role, activation or re-use of an expired draft is authorized.
internal static class OrganizationUsernameNamespace
{
    private const string Resource="KAFE2.OrganizationUsernameNamespace.v1";
    internal static async Task<bool> TryAcquireAsync(KafeDbContext db,CancellationToken ct)
    {
        if(!db.Database.IsSqlServer()||db.Database.CurrentTransaction is null||
            db.Database.GetDbConnection().State!=ConnectionState.Open)return false;
        await using var cmd=db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction=db.Database.CurrentTransaction.GetDbTransaction();
        cmd.CommandText="DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000,@DbPrincipal='public'; SELECT @r;";
        var resource=cmd.CreateParameter();resource.ParameterName="@resource";resource.DbType=DbType.String;resource.Value=Resource;cmd.Parameters.Add(resource);
        return await cmd.ExecuteScalarAsync(ct) is int r && r>=0;
    }
    private static bool Canonical(string name)=>name is {Length:>=3 and <=48} &&
        name==name.ToUpperInvariant() && name.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '_' or '-');
    internal static async Task<bool> IsTakenAsync(KafeDbContext db,string name,Guid? exceptUser,Guid? exceptBranch,CancellationToken ct)
    {
        if(!Canonical(name)||db.Database.CurrentTransaction is null||db.Database.GetDbConnection().State!=ConnectionState.Open)
            throw new InvalidOperationException("Username claim requires a valid transaction.");
        // Fail closed on accidental use outside the common lock scope.
        await using(var cmd=db.Database.GetDbConnection().CreateCommand()){
            cmd.Transaction=db.Database.CurrentTransaction.GetDbTransaction();
            cmd.CommandText="SELECT APPLOCK_MODE('public',@resource,'Transaction');";
            var resource=cmd.CreateParameter();resource.ParameterName="@resource";resource.DbType=DbType.String;resource.Value=Resource;cmd.Parameters.Add(resource);
            if(await cmd.ExecuteScalarAsync(ct) is not string mode||mode!="Exclusive")
                throw new InvalidOperationException("Username namespace lock required.");
        }
        // AspNetUsers.NormalizedUserName uses the database's default collation in
        // exact V39 migration. Preserve storage equality (never BIN2-only here).
        if(exceptUser is Guid exemptUser
            ?await db.Users.AnyAsync(u=>u.NormalizedUserName==name&&u.Id!=exemptUser,ct)
            :await db.Users.AnyAsync(u=>u.NormalizedUserName==name,ct))
            return true;
        // Pending owner store is BIN2 varchar, but claim will later be Identity
        // nvarchar. Reject both its native equality and Identity's storage aliases.
        var matches=exceptBranch is Guid exempt
            ?await db.Database.SqlQuery<int>($"""
                SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.CafeOwnerEnrollmentDrafts
                WHERE BranchId<>{exempt} AND (NormalizedLogin={name} OR
                    CONVERT(nvarchar(256),NormalizedLogin) COLLATE DATABASE_DEFAULT={name}))
                THEN 1 ELSE 0 END AS [Value]
                """).SingleAsync(ct)
            :await db.Database.SqlQuery<int>($"""
                SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.CafeOwnerEnrollmentDrafts
                WHERE NormalizedLogin={name} OR CONVERT(nvarchar(256),NormalizedLogin) COLLATE DATABASE_DEFAULT={name})
                THEN 1 ELSE 0 END AS [Value]
                """).SingleAsync(ct);
        return matches!=0;
    }
}
