using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Kafe2.Infrastructure.RestaurantWeb;

/// <summary>Opt-in worker: a bounded batch per tick, with deadlines and leases persisted in the core database.</summary>
public sealed class RestaurantWaitQueueWorker(IDbContextFactory<KafeDbContext> factory, TimeProvider time,
    TimeSpan interval, Action? onTransientIssue = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if(interval < TimeSpan.FromMilliseconds(50) || interval > TimeSpan.FromMinutes(5))
            throw new InvalidOperationException("Set a bounded waitlist worker interval.");
        using var timer = new PeriodicTimer(interval,time);
        var job = new RestaurantWaitInvitationJob(factory,time);
        do
        {
            try
            {
                for(var i=0;i<16 && !stoppingToken.IsCancellationRequested;i++)
                    if(await job.RunOneAsync(stoppingToken)==WaitInvitationJobResult.NoDueJob) break;
            }
            catch(Exception e) when (e is SqlException or TimeoutException)
            {
                onTransientIssue?.Invoke();
                // Do not release unverified funds/table. Any acquired lease is eligible for later recovery.
            }
        }
        while(!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken));
    }
}
