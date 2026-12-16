using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum LocationConsentChange { Recorded=1, Replayed, Conflict, Invalid }
public sealed record LocationConsentStatus(int Revision, int PolicyRevision, bool IsAllowed);

/// <summary>First-party consent metadata only: no location coordinates or external identity are persisted.</summary>
public sealed class WebLocationConsentWriter(KafeRestaurantWebDbContext db, TimeProvider time, int currentPolicyRevision)
{
    public async Task<LocationConsentChange> RecordAsync(Guid authenticatedCustomer, Guid requestId,
        int expectedRevision, int shownPolicyRevision, bool allow, CancellationToken ct=default)
    {
        if(currentPolicyRevision<1) throw new InvalidOperationException("Set a trusted location policy version.");
        if(authenticatedCustomer==Guid.Empty || requestId==Guid.Empty || expectedRevision<0 || (allow && shownPolicyRevision!=currentPolicyRevision))
            return LocationConsentChange.Invalid;
        var now=time.GetUtcNow().ToUniversalTime();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var answer=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @actor uniqueidentifier={authenticatedCustomer},@key uniqueidentifier={requestId},
                @expected int={expectedRevision},@policy int={currentPolicyRevision},@allow bit={allow},
                @now datetimeoffset={now},@previous int=0,@previousPolicy int=0,@last datetimeoffset;
            IF NOT EXISTS(SELECT 1 FROM dbo.AspNetUsers WITH(UPDLOCK,HOLDLOCK) WHERE Id=@actor)
                BEGIN SELECT 4 AS [Value]; RETURN; END;
            IF EXISTS(SELECT 1 FROM v3.WebLocationConsentHistory WHERE CustomerId=@actor AND RequestId=@key)
                BEGIN
                    SELECT CASE WHEN IsAllowed=@allow AND ((@allow=0) OR PolicyRevision=@policy)
                        AND (@allow=0 OR Revision-1=@expected) THEN 2 ELSE 3 END AS [Value]
                    FROM v3.WebLocationConsentHistory WHERE CustomerId=@actor AND RequestId=@key;
                    RETURN;
                END;
            SELECT TOP(1) @previous=Revision,@previousPolicy=PolicyRevision,@last=RecordedUtc
                FROM v3.WebLocationConsentHistory WHERE CustomerId=@actor ORDER BY Revision DESC;
            IF @policy<@previousPolicy OR @previous=2147483647 OR (@allow=1 AND @expected<>@previous)
                BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF @last>@now SET @now=@last;
            INSERT v3.WebLocationConsentHistory(CustomerId,Revision,PolicyRevision,RequestId,IsAllowed,RecordedUtc)
            VALUES(@actor,@previous+1,@policy,@key,@allow,@now);
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return (LocationConsentChange)answer.Single();
    }

    public async Task<LocationConsentStatus> ReadAsync(Guid authenticatedCustomer,CancellationToken ct=default)
    {
        if(currentPolicyRevision<1) throw new InvalidOperationException("Set a trusted location policy version.");
        if(authenticatedCustomer==Guid.Empty) return new(0,currentPolicyRevision,false);
        var saved=await db.Database.SqlQuery<LocationConsentStatus>($"""
            SELECT TOP(1) Revision,PolicyRevision,CAST(CASE WHEN PolicyRevision={currentPolicyRevision} AND IsAllowed=1
                THEN 1 ELSE 0 END AS bit) AS IsAllowed
            FROM v3.WebLocationConsentHistory WHERE CustomerId={authenticatedCustomer} ORDER BY Revision DESC
            """).ToListAsync(ct);
        return saved.SingleOrDefault()??new(0,currentPolicyRevision,false);
    }
}

