using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kafe2.Infrastructure.RestaurantWeb;

/// <summary>Hosts timed model-budget recovery only in an explicitly selected isolated Windows probe.</summary>
public static class OperationalModelRecoveryProbe
{
    public static bool TryRegister(IServiceCollection services,string environment,string connection,
        string? enabled,string? expectedCatalog,TimeProvider clock)
    {
        if(!OperatingSystem.IsWindows()||environment!="V3LocalProbe"||enabled!="1"||
            expectedCatalog is null||!Regex.IsMatch(expectedCatalog,@"\AKafe2_Demo_[a-f0-9]{12}\z"))
            return false;
        SqlConnectionStringBuilder cfg;
        try{cfg=new(connection);}
        catch(ArgumentException){return false;}
        if(!cfg.IntegratedSecurity||cfg.DataSource!=@"(localdb)\MSSQLLocalDB"||cfg.InitialCatalog!=expectedCatalog||
            cfg.AttachDBFilename.Length!=0||cfg.UserID.Length!=0||cfg.Password.Length!=0)
            return false;
        var options=new DbContextOptionsBuilder<KafeRestaurantWebDbContext>().UseSqlServer(cfg.ConnectionString).Options;
        services.AddHostedService<RecoveryWorker>(sp=>new(options,clock,
            sp.GetRequiredService<ILogger<RecoveryWorker>>()));
        return true;
    }

    private sealed record ScopeRow(Guid BranchId,byte Purpose);

    private sealed class RecoveryWorker(DbContextOptions<KafeRestaurantWebDbContext> options,TimeProvider clock,
        ILogger<RecoveryWorker> log):BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer=new PeriodicTimer(TimeSpan.FromSeconds(15),clock);
            try
            {
                do
                {
                    using var pass=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    pass.CancelAfter(TimeSpan.FromSeconds(10));
                    try
                    {
                        await using var db=new KafeRestaurantWebDbContext(options);
                        var now=clock.GetUtcNow().ToUniversalTime();
                        var scopes=await db.Database.SqlQuery<ScopeRow>($"""
                            SELECT TOP(8) BranchId,Purpose
                            FROM v3.ModelOperationalBudgetLeases
                            WHERE CompletedUtc IS NULL AND
                                ((ClaimedUtc IS NULL AND ReservedUtc<DATEADD(second,-30,{now})) OR
                                 (ClaimedUtc IS NOT NULL AND ClaimedUtc<DATEADD(second,-60,{now})))
                            GROUP BY BranchId,Purpose ORDER BY MIN(ReservedUtc),BranchId,Purpose
                            """).ToListAsync(pass.Token);
                        var ledger=new ModelOperationalBudgetLedger(db,clock);
                        var released=0;var retained=0;
                        foreach(var scope in scopes)
                        {
                            var r=await ledger.RecoverStaleAsync(scope.BranchId,(RestaurantModelPurpose)scope.Purpose,16,pass.Token);
                            released+=r.ReleasedUnsent;retained+=r.RetainedUnknown;
                        }
                        if(released!=0||retained!=0)
                            log.LogInformation("Model probe recovery closed {Released} unsent and {Retained} unknown holds.",released,retained);
                    }
                    catch(Exception ex) when(!stoppingToken.IsCancellationRequested&&
                        ex is SqlException or TimeoutException or OperationCanceledException)
                    {
                        log.LogWarning("Model probe recovery was interrupted; pending holds remain conservative.");
                    }
                }while(await timer.WaitForNextTickAsync(stoppingToken));
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { }
        }
    }
}
