using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum RestaurantPlanChange
{
    Applied = 1, Unchanged, BranchUnavailable, NotRestaurant, NotOwner, PlanUnavailable,
    VersionConflict, InvalidPlan
}

/// <summary>Changes published layout metadata only. V1 still owns resource identity and booking capacity.</summary>
public sealed class RestaurantLayoutPublicationWriter(KafeRestaurantWebDbContext db, TimeProvider clock)
{
    public async Task<RestaurantPlanChange> ChangeAsync(Guid authenticatedOwnerId, Guid branchId, Guid hallId,
        Guid targetId, Guid? expectedLiveId, bool restoreArchived = false, CancellationToken cancellationToken = default)
    {
        if (authenticatedOwnerId == Guid.Empty) return RestaurantPlanChange.NotOwner;
        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var results = await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @branch uniqueidentifier={branchId}, @hall uniqueidentifier={hallId},
                @target uniqueidentifier={targetId}, @actor uniqueidentifier={authenticatedOwnerId},
                @expected uniqueidentifier={expectedLiveId}, @now datetimeoffset={now}, @restore bit={restoreArchived};
            DECLARE @type int,@owner uniqueidentifier,@locked uniqueidentifier,@live uniqueidentifier,
                @state tinyint,@parent uniqueidentifier,@created datetimeoffset;

            SELECT @type=z.Type,@owner=z.OwnerId
                FROM dbo.Branches b WITH(HOLDLOCK)
                JOIN dbo.Businesses z WITH(HOLDLOCK) ON z.Id=b.BusinessId
                WHERE b.Id=@branch;
            IF @type IS NULL BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF @owner IS NULL OR @owner<>@actor BEGIN SELECT 5 AS [Value]; RETURN; END;
            IF @type<>2 BEGIN SELECT 4 AS [Value]; RETURN; END;

            SELECT @locked=Id FROM v3.RestaurantHalls WITH(UPDLOCK,HOLDLOCK)
                WHERE Id=@hall AND BranchId=@branch;
            IF @locked IS NULL BEGIN SELECT 6 AS [Value]; RETURN; END;

            SELECT @live=Id FROM v3.RestaurantPlanVersions WHERE HallId=@hall AND State=2;
            IF @live=@target BEGIN SELECT 2 AS [Value]; RETURN; END;
            IF @live<>@expected OR (@live IS NULL AND @expected IS NOT NULL)
                OR (@live IS NOT NULL AND @expected IS NULL)
                BEGIN SELECT 7 AS [Value]; RETURN; END;
            SELECT @state=State,@parent=ReplacesVersionId,@created=CreatedUtc
                FROM v3.RestaurantPlanVersions WITH(UPDLOCK,HOLDLOCK)
                WHERE Id=@target AND HallId=@hall AND BranchId=@branch;
            IF @state IS NULL BEGIN SELECT 6 AS [Value]; RETURN; END;
            IF (@restore=1 AND @state<>3) OR (@restore=0 AND
                (@state<>1 OR @created>@now OR @parent<>@live OR
                 (@parent IS NULL AND @live IS NOT NULL) OR (@parent IS NOT NULL AND @live IS NULL)))
                BEGIN SELECT 7 AS [Value]; RETURN; END;
            IF NOT EXISTS(SELECT 1 FROM v3.RestaurantSeatPlacements WITH(HOLDLOCK)
                WHERE PlanVersionId=@target AND BranchId=@branch)
                BEGIN SELECT 8 AS [Value]; RETURN; END;

            UPDATE v3.RestaurantPlanVersions SET State=3 WHERE Id=@live AND State=2;
            UPDATE v3.RestaurantPlanVersions
                SET State=2,PublishedUtc=CASE WHEN @restore=1 THEN PublishedUtc ELSE @now END
                WHERE Id=@target;
            SELECT 1 AS [Value];
            """).ToListAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return (RestaurantPlanChange)results.Single();
    }
}

