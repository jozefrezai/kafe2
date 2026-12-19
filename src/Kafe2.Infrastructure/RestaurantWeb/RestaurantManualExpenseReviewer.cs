using System.Data;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum ManualExpenseReview { Applied=1, Replayed, Forbidden, Missing, ClosedOrDecided }

/// <summary>Separate actor confirms the expense for reporting. No payment or change to the original ledger.</summary>
public sealed class RestaurantManualExpenseReviewer(KafeRestaurantWebDbContext db,TimeProvider clock)
{
    public const string PermissionKey="Finance.Expenses.Review";
    public async Task<ManualExpenseReview> ReviewAsync(OrganizationSessionPrincipal? principal,Guid branch,Guid item,
        bool approve,CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(db);
        var now=clock.GetUtcNow().ToUniversalTime();
        if(principal is null||principal.UserId==Guid.Empty||principal.ExpiresUtc<=now||branch==Guid.Empty)
            return ManualExpenseReview.Forbidden;
        if(item==Guid.Empty)return ManualExpenseReview.Missing;
        var state=approve?2:3;
        var action=approve?"ManualExpenseApproved":"ManualExpenseRejected";
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var result=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @branchCity uniqueidentifier=NULL,@recorded uniqueidentifier=NULL,@approved uniqueidentifier=NULL,
                @period uniqueidentifier=NULL,@current tinyint=NULL;
            SELECT @branchCity=b.CityId FROM dbo.Branches b WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE b.Id={branch} AND z.Type=2;
            IF @branchCity IS NULL OR NOT EXISTS(
                SELECT 1 FROM dbo.AspNetUsers u JOIN dbo.ScopedRoleAssignments s ON s.UserId=u.Id
                JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
                WHERE u.Id={principal.UserId} AND u.TwoFactorEnabled=1 AND
                    (u.LockoutEnd IS NULL OR u.LockoutEnd<={now}) AND p.PermissionKey={PermissionKey} AND
                    ((s.BranchId IS NULL AND s.CityId IS NULL) OR s.BranchId={branch} OR s.CityId=@branchCity))
                BEGIN SELECT 3 AS [Value]; RETURN; END;
            SELECT @recorded=m.RecordedBy,@approved=m.ApprovedBy,@period=m.PeriodId,@current=m.State
                FROM v3.FinanceManualItems m WITH(UPDLOCK,HOLDLOCK)
                JOIN v3.FinanceCostCenters c ON c.Id=m.CostCenterId
                WHERE m.Id={item} AND m.CategoryKind=2 AND c.BranchId={branch};
            IF @recorded IS NULL BEGIN SELECT 4 AS [Value]; RETURN; END;
            IF @recorded={principal.UserId} BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF @current={state} AND @approved={principal.UserId} BEGIN SELECT 2 AS [Value]; RETURN; END;
            IF @current<>1 OR NOT EXISTS(SELECT 1 FROM v3.FinancePeriods WITH(HOLDLOCK) WHERE Id=@period AND Closed=0)
                BEGIN SELECT 5 AS [Value]; RETURN; END;
            UPDATE v3.FinanceManualItems SET State={state},ApprovedBy={principal.UserId} WHERE Id={item};
            INSERT dbo.AuditRecords(Id,ActorId,BranchId,CorrelationId,Action,TargetKind,TargetId,RecordedUtc)
                VALUES(NEWID(),{principal.UserId},{branch},NEWID(),{action},'FinanceManualItem',{item},{now});
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return (ManualExpenseReview)result.Single();
    }
}
