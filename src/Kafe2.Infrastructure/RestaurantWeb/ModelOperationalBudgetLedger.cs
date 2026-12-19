using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

internal enum OperationalBudgetDecision { Reserved=1, Duplicate, Invalid, Exhausted, Settled }
internal enum OperationalMeterOutcome:byte { Measured=1, UnknownCharge, ExpiredUnsent }
internal sealed record OperationalBudgetResult(OperationalBudgetDecision Decision,ModelBudgetHold? Hold=null);
internal readonly record struct OperationalRecoveryBatch(int ReleasedUnsent,int RetainedUnknown);

/// <summary>Server-only, unregistered SQL meter. It cannot resolve a route, read credentials, or send a request.</summary>
internal sealed class ModelOperationalBudgetLedger(KafeRestaurantWebDbContext db, TimeProvider clock)
{
    internal async Task<OperationalBudgetResult> ReserveAsync(ModelRouteVerification verification,Guid request,byte attempt,int units,
        CancellationToken ct=default,bool requireDifferentPreviousProvider=false)
    {
        var route=verification.Draft;
        if(!verification.ConnectionVerified||RestaurantModelRoutingCatalog.Plan(route) is null||
            verification.ProviderRevisionId==Guid.Empty||verification.ApprovedPromptSha256 is not {Length:64} ||
            !verification.ApprovedPromptSha256.All(char.IsAsciiHexDigit)||request==Guid.Empty||attempt is <1 or >2 ||
            units is <2 or >65536||units>route.DailyUnits)
            return new(OperationalBudgetDecision.Invalid);
        var now=clock.GetUtcNow().ToUniversalTime();
        var day=DateOnly.FromDateTime(now.UtcDateTime);
        var month=new DateOnly(now.Year,now.Month,1);
        var next=month.AddMonths(1);
        var hold=new ModelBudgetHold(Guid.NewGuid(),request,verification.ProviderRevisionId,route.BranchId,route.Purpose,units,route.PerCallRial,now);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        // This newer route-history dependency is only needed by the current
        // operational dispatcher. The budget ledger still validates its own
        // leases during a refused downgrade to a schema without route history.
        if(attempt==2 && requireDifferentPreviousProvider)
        {
            if(!await LockApprovedBranchAsync(hold.BranchId,ct) || !await HasRouteHistoryAsync(ct))
                return new(OperationalBudgetDecision.Invalid);
            if((await db.Database.SqlQuery<int>($"""
                SELECT 1 AS [Value] FROM v3.ModelOperationalBudgetLeases WITH(HOLDLOCK)
                WHERE BranchId={hold.BranchId} AND Purpose={(byte)hold.Purpose} AND RequestId={request} AND AttemptNo={attempt}
                """).ToListAsync(ct)).Count!=0)
                return new(OperationalBudgetDecision.Duplicate);
            var priorProvider=(await db.Database.SqlQuery<int>($"""
                SELECT 1 AS [Value] FROM v3.ModelOperationalBudgetLeases l WITH(HOLDLOCK)
                JOIN v3.OperationalModelRoutes r WITH(HOLDLOCK) ON r.Id=l.RouteRevisionId
                    AND r.BranchId=l.BranchId AND r.Purpose=l.Purpose
                WHERE l.BranchId={hold.BranchId} AND l.Purpose={(byte)hold.Purpose} AND l.RequestId={request}
                    AND l.AttemptNo=1 AND l.Outcome=3 AND r.Provider<>{(byte)route.Provider}
                """).ToListAsync(ct)).Count==1;
            if(!priorProvider) return new(OperationalBudgetDecision.Invalid);
        }
        var rows=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @branch uniqueidentifier={hold.BranchId},@purpose tinyint={(byte)hold.Purpose},
                @key uniqueidentifier={request},@attempt tinyint={attempt},@policy uniqueidentifier,@enabled bit,
                @units int={units},@rial bigint={hold.MaximumRial},@day date={day},@month date={month},@next date={next},
                @du int,@mu int,@dr bigint,@mr bigint;
            IF NOT EXISTS(SELECT 1 FROM dbo.Branches WITH(UPDLOCK,HOLDLOCK)
                WHERE Id=@branch AND BusinessReview=1 AND OwnerAcceptance=1)
                BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF EXISTS(SELECT 1 FROM v3.ModelOperationalBudgetLeases
                WHERE BranchId=@branch AND Purpose=@purpose AND RequestId=@key AND AttemptNo=@attempt)
                BEGIN SELECT 2 AS [Value]; RETURN; END;
            IF @attempt=2 AND NOT EXISTS(SELECT 1 FROM v3.ModelOperationalBudgetLeases l
                WHERE l.BranchId=@branch AND l.Purpose=@purpose AND l.RequestId=@key AND l.AttemptNo=1 AND l.Outcome=3)
                BEGIN SELECT 3 AS [Value]; RETURN; END;
            SELECT TOP(1) @policy=Id,@enabled=Enabled,@du=DailyUnits,@mu=MonthlyUnits,@dr=DailyRial,@mr=MonthlyRial
                FROM v3.ModelOperationalBudgetPolicies WITH(HOLDLOCK)
                WHERE BranchId=@branch AND Purpose=@purpose ORDER BY Revision DESC;
            IF @policy IS NULL OR @enabled<>1 BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF @units>@du OR @rial>@dr OR @units>@mu OR @rial>@mr OR EXISTS(
                SELECT 1 FROM v3.ModelOperationalBudgetLeases WHERE BranchId=@branch AND Purpose=@purpose AND UtcDay=@day
                HAVING SUM(CONVERT(decimal(38,0),COALESCE(UsedUnits,ReservedUnits)))+@units>@du OR
                    SUM(CONVERT(decimal(38,0),COALESCE(SpentRial,ReservedRial)))+@rial>@dr)
                OR EXISTS(SELECT 1 FROM v3.ModelOperationalBudgetLeases WHERE BranchId=@branch AND Purpose=@purpose
                    AND UtcDay>=@month AND UtcDay<@next
                HAVING SUM(CONVERT(decimal(38,0),COALESCE(UsedUnits,ReservedUnits)))+@units>@mu OR
                    SUM(CONVERT(decimal(38,0),COALESCE(SpentRial,ReservedRial)))+@rial>@mr)
                BEGIN SELECT 4 AS [Value]; RETURN; END;
            INSERT v3.ModelOperationalBudgetLeases(Id,PolicyId,BranchId,Purpose,RouteRevisionId,RequestId,AttemptNo,
                ReservedUtc,UtcDay,ReservedUnits,ReservedRial)
                VALUES({hold.Id},@policy,@branch,@purpose,{hold.ProviderRevisionId},@key,@attempt,{now},@day,@units,@rial);
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        var outcome=(OperationalBudgetDecision)rows.Single();
        return new(outcome,outcome==OperationalBudgetDecision.Reserved?hold:null);
    }

    internal async Task<bool> ClaimAsync(ModelBudgetHold hold,CancellationToken ct=default,RestaurantModelProvider? requireCurrentProvider=null)
    {
        var now=clock.GetUtcNow().ToUniversalTime();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        if(!await LockApprovedBranchAsync(hold.BranchId,ct)) return false;
        if(requireCurrentProvider is { } provider)
        {
            if(!Enum.IsDefined(provider) || !await HasRouteHistoryAsync(ct)) return false;
            var current=await db.Database.SqlQuery<int>($"""
                SELECT 1 AS [Value] FROM v3.OperationalModelRoutes r WITH(HOLDLOCK)
                WHERE r.BranchId={hold.BranchId} AND r.Purpose={(byte)hold.Purpose}
                    AND r.Provider={(byte)provider} AND r.Id={hold.ProviderRevisionId}
                    AND r.State=2 AND r.VerifiedUtc<={now} AND r.ValidUntilUtc>{now}
                    AND NOT EXISTS(SELECT 1 FROM v3.OperationalModelRoutes newer WITH(HOLDLOCK)
                        WHERE newer.BranchId=r.BranchId AND newer.Purpose=r.Purpose
                            AND newer.Provider=r.Provider AND newer.Revision>r.Revision)
                """).ToListAsync(ct);
            if(current.Count!=1) return false;
        }
        var rows=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            UPDATE l SET ClaimedUtc={now}
            FROM v3.ModelOperationalBudgetLeases l JOIN v3.ModelOperationalBudgetPolicies p WITH(HOLDLOCK) ON p.Id=l.PolicyId
            WHERE l.Id={hold.Id} AND l.BranchId={hold.BranchId} AND l.Purpose={(byte)hold.Purpose}
                AND l.RouteRevisionId={hold.ProviderRevisionId} AND l.RequestId={hold.RequestId}
                AND l.ReservedUnits={hold.Units} AND l.ReservedRial={hold.MaximumRial} AND l.ReservedUtc={hold.ReservedAt}
                AND {now} BETWEEN l.ReservedUtc AND DATEADD(second,30,l.ReservedUtc)
                AND l.ClaimedUtc IS NULL AND l.CompletedUtc IS NULL AND p.Enabled=1
                AND NOT EXISTS(SELECT 1 FROM v3.ModelOperationalBudgetPolicies x WITH(HOLDLOCK)
                    WHERE x.BranchId=l.BranchId AND x.Purpose=l.Purpose AND x.Revision>p.Revision);
            SELECT @@ROWCOUNT AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return rows.Single()==1;
    }

    private async Task<bool> LockApprovedBranchAsync(Guid branch,CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""
            SELECT 1 AS [Value] FROM dbo.Branches WITH(UPDLOCK,HOLDLOCK)
            WHERE Id={branch} AND BusinessReview=1 AND OwnerAcceptance=1
            """).ToListAsync(ct)).Count==1;

    private async Task<bool> HasRouteHistoryAsync(CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"SELECT CASE WHEN OBJECT_ID(N'v3.OperationalModelRoutes',N'U') IS NULL THEN 0 ELSE 1 END AS [Value]")
            .ToListAsync(ct)).Single()==1;

    internal async Task<OperationalBudgetDecision> SettleAsync(ModelBudgetHold hold,OperationalMeterOutcome kind,int? units,long? rial,
        CancellationToken ct=default)
    {
        if(kind==OperationalMeterOutcome.Measured ? !units.HasValue||!rial.HasValue||units<0||rial<0||
            units>hold.Units||rial>hold.MaximumRial :
            kind is not (OperationalMeterOutcome.UnknownCharge or OperationalMeterOutcome.ExpiredUnsent)||units.HasValue||rial.HasValue)
            return OperationalBudgetDecision.Invalid;
        var now=clock.GetUtcNow().ToUniversalTime();
        var used=units??(kind==OperationalMeterOutcome.UnknownCharge?hold.Units:0);
        var spent=rial??(kind==OperationalMeterOutcome.UnknownCharge?hold.MaximumRial:0);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var rows=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @id uniqueidentifier={hold.Id},@found bit=0,@done datetimeoffset,@claim datetimeoffset,@reserved datetimeoffset,
                @kind tinyint={(byte)kind},@now datetimeoffset={now};
            IF NOT EXISTS(SELECT 1 FROM dbo.Branches WITH(UPDLOCK,HOLDLOCK) WHERE Id={hold.BranchId})
                BEGIN SELECT 3 AS [Value]; RETURN; END;
            SELECT @found=1,@done=CompletedUtc,@claim=ClaimedUtc,@reserved=ReservedUtc
                FROM v3.ModelOperationalBudgetLeases
                WHERE Id=@id AND BranchId={hold.BranchId} AND Purpose={(byte)hold.Purpose} AND RouteRevisionId={hold.ProviderRevisionId}
                  AND RequestId={hold.RequestId} AND ReservedUnits={hold.Units} AND ReservedRial={hold.MaximumRial}
                  AND ReservedUtc={hold.ReservedAt};
            IF @found=0 BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF @done IS NOT NULL BEGIN SELECT 2 AS [Value]; RETURN; END;
            IF (@kind=3 AND (@claim IS NOT NULL OR @now<=DATEADD(second,30,@reserved))) OR
               (@kind IN(1,2) AND (@claim IS NULL OR @now<@claim))
               BEGIN SELECT 3 AS [Value]; RETURN; END;
            UPDATE v3.ModelOperationalBudgetLeases SET CompletedUtc=@now,Outcome=@kind,UsedUnits={used},SpentRial={spent}
                WHERE Id=@id;
            SELECT 5 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return (OperationalBudgetDecision)rows.Single();
    }

    // One branch/purpose per bounded batch. This is not a public route or a registered worker.
    internal async Task<OperationalRecoveryBatch> RecoverStaleAsync(Guid branch,RestaurantModelPurpose purpose,int limit,
        CancellationToken ct=default)
    {
        if(branch==Guid.Empty||!Enum.IsDefined(purpose)||limit is <1 or >100)
            throw new ArgumentOutOfRangeException(nameof(limit),"A valid scope and bounded recovery batch are required.");
        var now=clock.GetUtcNow().ToUniversalTime();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var outcomes=await db.Database.SqlQuery<byte>($"""
            SET NOCOUNT ON;
            DECLARE @now datetimeoffset={now},@branch uniqueidentifier={branch},@purpose tinyint={(byte)purpose};
            IF NOT EXISTS(SELECT 1 FROM dbo.Branches WITH(UPDLOCK,HOLDLOCK) WHERE Id=@branch)
                BEGIN SELECT CAST(NULL AS tinyint) AS [Value] WHERE 1=0; RETURN; END;
            DECLARE @closed TABLE(Outcome tinyint NOT NULL);
            ;WITH due AS(
                SELECT TOP({limit}) * FROM v3.ModelOperationalBudgetLeases
                WHERE BranchId=@branch AND Purpose=@purpose AND CompletedUtc IS NULL AND
                    ((ClaimedUtc IS NULL AND ReservedUtc<DATEADD(second,-30,@now)) OR
                     (ClaimedUtc IS NOT NULL AND ClaimedUtc<DATEADD(second,-60,@now)))
                ORDER BY ReservedUtc,Id
            )
            UPDATE due SET CompletedUtc=@now,Outcome=CASE WHEN ClaimedUtc IS NULL THEN 3 ELSE 2 END,
                UsedUnits=CASE WHEN ClaimedUtc IS NULL THEN 0 ELSE ReservedUnits END,
                SpentRial=CASE WHEN ClaimedUtc IS NULL THEN 0 ELSE ReservedRial END
                OUTPUT INSERTED.Outcome INTO @closed(Outcome);
            SELECT Outcome AS [Value] FROM @closed;
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return new(outcomes.Count(x=>x==(byte)OperationalMeterOutcome.ExpiredUnsent),
            outcomes.Count(x=>x==(byte)OperationalMeterOutcome.UnknownCharge));
    }

}
