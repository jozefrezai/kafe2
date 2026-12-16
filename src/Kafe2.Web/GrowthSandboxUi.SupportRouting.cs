using System.Data;
using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    private sealed class RouteState
    {
        public Guid Id {get;set;}
        public DateTimeOffset? ClosedUtc {get;set;}
    }

    private static async Task<IResult> RouteSupport(KafeGrowthDbContext db,Guid actor,Guid thread,string? team,CancellationToken ct)
    {
        if(team is not ("general" or "billing" or "booking"))return Results.BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        // Same lock as writing a support reply or closing the ticket; never route a closed thread.
        var row=await db.Database.SqlQuery<RouteState>($"""
            SELECT Id,ClosedUtc FROM v2.GrowthSupportThreads WITH(UPDLOCK,HOLDLOCK) WHERE Id={thread}
            """).SingleOrDefaultAsync(ct);
        if(row is null)return Results.NotFound();
        if(row.ClosedUtc.HasValue)return Results.Conflict();
        var last=await db.Database.SqlQuery<string>($"""
            SELECT TOP(1) Team AS [Value] FROM v2.SupportRoutingPreview WHERE ThreadId={thread} ORDER BY Id DESC
            """).SingleOrDefaultAsync(ct)??"general";
        if(last==team)return Results.Ok(new{preview=true,team,status="Replayed"});
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v2.SupportRoutingPreview(ThreadId,StaffId,Team,AssignedUtc)
             VALUES({thread},{actor},{team},{TimeProvider.System.GetUtcNow()})
            """,ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new{preview=true,team,status="Routed"});
    }

    private sealed class QueueRow
    {
        public Guid Id {get;set;}
        public string Subject {get;set;}="";
        public DateTimeOffset OpenedUtc {get;set;}
        public string Team {get;set;}="";
    }

    private static async Task<IResult> SupportQueue(KafeGrowthDbContext db,string? team,CancellationToken ct)
    {
        if(team is not (null or "general" or "billing" or "booking"))return Results.BadRequest();
        var rows=await db.Database.SqlQuery<QueueRow>($"""
            SELECT TOP(55) t.Id,t.Subject,t.OpenedUtc,COALESCE(route.Team,'general') AS Team
            FROM v2.GrowthSupportThreads t OUTER APPLY(SELECT TOP(1) r.Team FROM v2.SupportRoutingPreview r
              WHERE r.ThreadId=t.Id ORDER BY r.Id DESC)route
            WHERE t.ClosedUtc IS NULL AND ({team} IS NULL OR COALESCE(route.Team,'general')={team})
            ORDER BY t.OpenedUtc,t.Id
            """).ToListAsync(ct);
        return Results.Ok(new{preview=true,pending=rows});
    }
}