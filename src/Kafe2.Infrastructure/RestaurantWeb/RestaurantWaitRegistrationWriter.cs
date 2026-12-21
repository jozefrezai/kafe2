using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum WaitRegistrationStatus { Joined=1, Replayed, ChangedRequest, NotAvailable, AlreadyWaiting, Full, Invalid }
public sealed record WaitRegistration(Guid RequestKey, DateTimeOffset FromUtc, DateTimeOffset ToUtc, short PartySize);
public sealed record RestaurantQueueLimits(int MaximumWaiting, int AdvanceDays, int MaximumWindowMinutes);

/// <summary>Queue admission and withdrawal alone do not place a booking or create payment.</summary>
public sealed class RestaurantWaitRegistrationWriter(KafeRestaurantWebDbContext db, TimeProvider time, RestaurantQueueLimits? configuredLimits = null)
{
    public async Task<WaitRegistrationStatus> JoinAsync(Guid authenticatedCustomer, Guid branchId, WaitRegistration request,
        CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var useStored=configuredLimits is null;
        RestaurantQueueLimits limits=configuredLimits??new(RestaurantQueuePolicy.Default.MaximumWaiting,
            RestaurantQueuePolicy.Default.AdvanceDays,RestaurantQueuePolicy.Default.MaximumWindowMinutes);
        if(limits.MaximumWaiting is < 1 or > 10000 || limits.AdvanceDays is < 1 or > 90 ||
            limits.MaximumWindowMinutes is < 15 or > 1440)
            throw new InvalidOperationException("Invalid trusted restaurant queue limits.");
        if(authenticatedCustomer==Guid.Empty || branchId==Guid.Empty || request.RequestKey==Guid.Empty ||
            request.PartySize is < 1 or > 100 || request.FromUtc.Offset!=TimeSpan.Zero || request.ToUtc.Offset!=TimeSpan.Zero ||
            request.FromUtc>=request.ToUtc || (!useStored && (request.ToUtc-request.FromUtc).TotalMinutes>limits.MaximumWindowMinutes))
            return WaitRegistrationStatus.Invalid;

        var now=time.GetUtcNow().ToUniversalTime();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var result=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @branch uniqueidentifier={branchId},@customer uniqueidentifier={authenticatedCustomer},
                @key uniqueidentifier={request.RequestKey},@newId uniqueidentifier={Guid.NewGuid()},
                @now datetimeoffset={now},@from datetimeoffset={request.FromUtc},@to datetimeoffset={request.ToUtc},
                @party smallint={request.PartySize},@limit int={limits.MaximumWaiting},@days int={limits.AdvanceDays},@maxWindow int={limits.MaximumWindowMinutes};
            IF NOT EXISTS(SELECT 1 FROM dbo.AspNetUsers WITH(HOLDLOCK) WHERE Id=@customer)
              BEGIN SELECT 4 AS [Value]; RETURN; END;
            IF NOT EXISTS(SELECT 1 FROM dbo.Branches b WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.Businesses z WITH(HOLDLOCK) ON z.Id=b.BusinessId
                WHERE b.Id=@branch AND z.Type=2 AND b.IsSuspended=0 AND b.BusinessReview=1 AND b.OwnerAcceptance=1 AND b.MapReview=1
                  AND b.Latitude IS NOT NULL AND b.Longitude IS NOT NULL)
              BEGIN SELECT 4 AS [Value]; RETURN; END;
            IF EXISTS(SELECT 1 FROM v3.RestaurantWaitEntries WHERE BranchId=@branch AND CustomerId=@customer AND RequestKey=@key)
              BEGIN
                SELECT CASE WHEN PartySize=@party AND WindowStartUtc=@from AND WindowEndUtc=@to THEN 2 ELSE 3 END AS [Value]
                FROM v3.RestaurantWaitEntries WHERE BranchId=@branch AND CustomerId=@customer AND RequestKey=@key;
                RETURN;
              END;
            IF {useStored}=1
                SELECT TOP(1) @limit=MaximumWaiting,@days=AdvanceDays,@maxWindow=MaximumWindowMinutes
                FROM v3.RestaurantQueuePolicies WHERE BranchId=@branch ORDER BY Revision DESC;
            IF @to > DATEADD(minute,@maxWindow,@from)
                BEGIN SELECT 7 AS [Value]; RETURN; END;
            IF @from<@now OR @to>DATEADD(day,@days,@now) BEGIN SELECT 7 AS [Value]; RETURN; END;
            IF NOT EXISTS(SELECT 1 FROM dbo.SeatResources WHERE BranchId=@branch AND OnlineSeats>=@party)
              BEGIN SELECT 4 AS [Value]; RETURN; END;
            UPDATE v3.RestaurantWaitEntries SET State=4,IsOpen=0,ClosedUtc=@now
              WHERE BranchId=@branch AND IsOpen=1 AND State=1 AND WindowEndUtc<=@now;
            IF EXISTS(SELECT 1 FROM v3.RestaurantWaitEntries WHERE BranchId=@branch AND CustomerId=@customer AND IsOpen=1)
              BEGIN SELECT 5 AS [Value]; RETURN; END;
            IF (SELECT COUNT(*) FROM v3.RestaurantWaitEntries WHERE BranchId=@branch AND IsOpen=1)>=@limit
              BEGIN SELECT 6 AS [Value]; RETURN; END;
            INSERT v3.RestaurantWaitEntries(Id,BranchId,CustomerId,RequestKey,PartySize,RegisteredUtc,WindowStartUtc,WindowEndUtc,State,IsOpen)
              VALUES(@newId,@branch,@customer,@key,@party,@now,@from,@to,1,1);
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return (WaitRegistrationStatus)result.Single();
    }

    public async Task<int?> FindWaitingPositionAsync(Guid authenticatedCustomer, Guid branchId, CancellationToken ct=default)
    {
        var now=time.GetUtcNow().ToUniversalTime();
        var values=await db.Database.SqlQuery<int>($"""
            SELECT 1+(SELECT COUNT(*) FROM v3.RestaurantWaitEntries q
                WHERE q.BranchId=e.BranchId AND q.State=1 AND q.IsOpen=1 AND q.WindowEndUtc>{now}
                  AND (q.RegisteredUtc<e.RegisteredUtc OR (q.RegisteredUtc=e.RegisteredUtc AND q.Priority<e.Priority))) AS [Value]
            FROM v3.RestaurantWaitEntries e
            WHERE e.BranchId={branchId} AND e.CustomerId={authenticatedCustomer}
              AND e.State=1 AND e.IsOpen=1 AND e.WindowEndUtc>{now}
            """).ToListAsync(ct);
        return values.Count==0 ? null : values.Single();
    }

    public async Task<bool> WithdrawWaitingAsync(Guid authenticatedCustomer, Guid branchId, Guid entryId, CancellationToken ct=default)
    {
        var now=time.GetUtcNow().ToUniversalTime();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.Branches WITH(UPDLOCK,HOLDLOCK) WHERE Id={branchId}
            """).ToListAsync(ct);
        if(locked.Count!=1) return false;
        // An invited customer may already have payment in flight. Its release needs the invitation workflow.
        var changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE v3.RestaurantWaitEntries SET State=3,IsOpen=0,ClosedUtc={now}
            WHERE Id={entryId} AND BranchId={branchId} AND CustomerId={authenticatedCustomer} AND IsOpen=1 AND State=1
            """,ct);
        await tx.CommitAsync(ct);
        return changed==1;
    }
}

