using System.Data;
using System.Data.Common;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Web;

/// <summary>Short read-only SERIALIZABLE lease for the two scoped manager queue lists. No mutation; release by rollback.</summary>
internal static class Ui13ManagerQueueReadSnapshot
{
    internal static readonly TimeSpan ReadBudget=TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan CleanupBudget=TimeSpan.FromSeconds(2);
    internal const int CommandTimeoutSeconds=3;

    // Both endpoints also enforce these conditions in HandleAsync. Refuse cheap malformed requests
    // before acquiring a connection/transaction, including an invalid opaque organization bearer shape.
    internal static IResult? Preflight(HttpContext http,string? token)
    {
        http.Response.Headers.CacheControl="private, no-store";
        if(!HttpMethods.IsGet(http.Request.Method))return Results.StatusCode(405);
        if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
        var origin=http.Request.Headers.Origin;
        if(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))return Results.StatusCode(403);
        if(!OrganizationSessions.IsPortalBearer(token, OrganizationPortalRole.Manager))return Results.Unauthorized();
        return null;
    }

    internal interface IReadLease:IAsyncDisposable
    {
        bool IsClean {get;}
        Task RollbackAsync(CancellationToken ct);
    }

    internal static Task<IResult> RunAsync(HttpContext http,string? token,KafeDbContext db,TimeProvider clock,
        Func<Action<DateTimeOffset>,CancellationToken,Task<IResult>> work,CancellationToken ct)
    {
        var refused=Preflight(http,token);
        if(refused is not null)return Task.FromResult(refused);
        return RunCoreAsync(clock,stop=>BeginAsync(db,stop),work,ct);
    }

    // Only the route's known SELECT-only callbacks run in this lease. No execution-strategy retry, ambient
    // transaction, pre-opened connection or tracked state is allowed. Tests can substitute a non-SQL lease.
    internal static bool CanBegin(KafeDbContext db) =>
        db.Database.IsSqlServer() && System.Transactions.Transaction.Current is null &&
        db.Database.CurrentTransaction is null && !db.Database.CreateExecutionStrategy().RetriesOnFailure &&
        db.Database.GetDbConnection().State==ConnectionState.Closed && !db.ChangeTracker.Entries().Any();

    private static async Task<IReadLease> BeginAsync(KafeDbContext db,CancellationToken ct)
    {
        if(!CanBegin(db))throw new InvalidOperationException("Fresh non-retrying read context required.");
        var previous=db.Database.GetCommandTimeout();
        db.Database.SetCommandTimeout(CommandTimeoutSeconds);
        try
        {
            var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            return new SqlReadLease(db,tx,previous);
        }
        catch
        {
            db.Database.SetCommandTimeout(previous);
            throw;
        }
    }

    private sealed class SqlReadLease(KafeDbContext db,IDbContextTransaction tx,int? previous):IReadLease
    {
        public bool IsClean=>ReferenceEquals(db.Database.CurrentTransaction,tx)&&!db.ChangeTracker.Entries().Any();
        public Task RollbackAsync(CancellationToken ct)=>tx.RollbackAsync(ct);
        public async ValueTask DisposeAsync()
        {
            try{await tx.DisposeAsync();}
            finally{db.Database.SetCommandTimeout(previous);}
        }
    }

    internal static async Task<IResult> RunCoreAsync(TimeProvider clock,
        Func<CancellationToken,Task<IReadLease>> begin,
        Func<Action<DateTimeOffset>,CancellationToken,Task<IResult>> work,CancellationToken caller)
    {
        caller.ThrowIfCancellationRequested();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(caller);
        budget.CancelAfter(ReadBudget);
        var stop=budget.Token;
        IReadLease? lease=null;
        IResult result=PortalAvailability.Unavailable();
        DateTimeOffset? authorizedUntil=null;
        var clean=false;
        var released=false;
        try
        {
            lease=await begin(stop);
            stop.ThrowIfCancellationRequested();
            result=await work(until=>{
                if(authorizedUntil.HasValue)throw new InvalidOperationException("Repeated authorization deadline.");
                authorizedUntil=until;
            },stop);
            stop.ThrowIfCancellationRequested();
            clean=lease.IsClean;
            if(result is not IStatusCodeHttpResult {StatusCode:200 or 204 or 400 or 401 or 403 or 404 or 405 or 503})result=PortalAvailability.Unavailable();
            // Successful data is materialized by the handler; every successful response requires final
            // authorization deadline. No result is executed/serialized before the transaction releases.
            if(result is IStatusCodeHttpResult {StatusCode:>=200 and <300})
            {
                if(authorizedUntil is not {} until)result=PortalAvailability.Unavailable();
                else if(until<=clock.GetUtcNow())result=Results.Unauthorized();
            }
        }
        catch(Exception e) when(e is DbException or InvalidOperationException or TimeoutException ||
            e is OperationCanceledException && !caller.IsCancellationRequested)
        {
            result=PortalAvailability.Unavailable();
        }
        finally
        {
            if(lease is not null)
            {
                // Even a disconnected caller or expired read budget needs best-effort cleanup.
                // This lease never commits: unexpected tracked state or failure cannot return success.
                using var cleanup=new CancellationTokenSource(CleanupBudget);
                try{await lease.RollbackAsync(cleanup.Token);released=true;}
                catch(Exception e) when(e is DbException or InvalidOperationException or TimeoutException or OperationCanceledException){released=false;}
                finally
                {
                    try{await lease.DisposeAsync();}
                    catch(Exception e) when(e is DbException or InvalidOperationException or TimeoutException or OperationCanceledException){released=false;}
                }
            }
        }
        caller.ThrowIfCancellationRequested();
        if(!released||!clean||stop.IsCancellationRequested)return PortalAvailability.Unavailable();
        if(result is IStatusCodeHttpResult {StatusCode:>=200 and <300}&&
            (authorizedUntil is not {} expiry||expiry<=clock.GetUtcNow()))return Results.Unauthorized();
        return result;
    }
}
