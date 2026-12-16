using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum QueuePolicyChange { Recorded=1, Replayed, Conflict, NotAllowed, NotRestaurant, Invalid }
public sealed record RestaurantQueuePolicy(int Revision,int MaximumWaiting,int AdvanceDays,int MaximumWindowMinutes,int InvitationMinutes)
{
    public static RestaurantQueuePolicy Default { get; } = new(0,100,14,180,5);
    public bool Valid() => Revision>=0 && MaximumWaiting is >=1 and <=10000 && AdvanceDays is >=1 and <=90 &&
        MaximumWindowMinutes is >=15 and <=1440 && InvitationMinutes is >=1 and <=30;
}

public sealed class RestaurantQueuePolicyWriter(KafeRestaurantWebDbContext db,TimeProvider clock)
{
    public const string Permission="Restaurant.Queue.Configure";

    // actor is obtained by the caller from OrganizationSessions.AuthenticateAsync, not from request JSON.
    public async Task<QueuePolicyChange> RecordAsync(OrganizationSessionPrincipal? actor,Guid branchId,
        Guid requestId,RestaurantQueuePolicy expectedAndProposed,CancellationToken ct=default)
    {
        var now=clock.GetUtcNow().ToUniversalTime();
        if (actor is null || actor.UserId==Guid.Empty || actor.ExpiresUtc<=now) return QueuePolicyChange.NotAllowed;
        if (branchId==Guid.Empty || requestId==Guid.Empty || !expectedAndProposed.Valid()) return QueuePolicyChange.Invalid;
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var r=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @branch uniqueidentifier={branchId},@actor uniqueidentifier={actor.UserId},@now datetimeoffset={now},
                    @request uniqueidentifier={requestId},@expected int={expectedAndProposed.Revision},
                    @max int={expectedAndProposed.MaximumWaiting},@days int={expectedAndProposed.AdvanceDays},
                    @window int={expectedAndProposed.MaximumWindowMinutes},@invite int={expectedAndProposed.InvitationMinutes},
                    @latest int=0,@last datetimeoffset;
            IF NOT EXISTS (SELECT 1 FROM dbo.AspNetUsers WITH(HOLDLOCK)
                WHERE Id=@actor AND TwoFactorEnabled=1 AND (LockoutEnd IS NULL OR LockoutEnd<=@now))
                OR NOT EXISTS (SELECT 1 FROM dbo.ScopedRoleAssignments a WITH(HOLDLOCK)
                 JOIN dbo.RolePermissions p WITH(HOLDLOCK) ON p.RoleId=a.RoleId AND p.PermissionKey={Permission}
                 WHERE a.UserId=@actor AND a.BranchId IS NULL AND a.CityId IS NULL)
                 BEGIN SELECT 4 AS [Value]; RETURN; END;
            IF NOT EXISTS (SELECT 1 FROM dbo.Branches b WITH(UPDLOCK,HOLDLOCK)
                 JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE b.Id=@branch AND z.Type=2)
                 BEGIN SELECT 5 AS [Value]; RETURN; END;
            IF EXISTS (SELECT 1 FROM v3.RestaurantQueuePolicies WHERE BranchId=@branch AND RequestId=@request)
                BEGIN
                 SELECT CASE WHEN ChangedById=@actor AND Revision-1=@expected AND MaximumWaiting=@max AND
                   AdvanceDays=@days AND MaximumWindowMinutes=@window AND InvitationMinutes=@invite THEN 2 ELSE 3 END AS [Value]
                 FROM v3.RestaurantQueuePolicies WHERE BranchId=@branch AND RequestId=@request;
                 RETURN;
                END;
            SELECT TOP(1) @latest=Revision,@last=ChangedUtc FROM v3.RestaurantQueuePolicies
                 WHERE BranchId=@branch ORDER BY Revision DESC;
            IF @latest<>@expected OR @latest=2147483647 BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF @last>@now SET @now=@last;
            INSERT v3.RestaurantQueuePolicies(BranchId,Revision,RequestId,ChangedById,ChangedUtc,MaximumWaiting,
                AdvanceDays,MaximumWindowMinutes,InvitationMinutes)
                VALUES(@branch,@latest+1,@request,@actor,@now,@max,@days,@window,@invite);
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return (QueuePolicyChange)r.Single();
    }
}
