using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal static bool AutomaticReportPreviewEnabled => Enabled &&
        Environment.GetEnvironmentVariable("KAFE2_WEB_REPORT_WORKER") == "isolated";

    internal static void RegisterPreviewReportWorker(IServiceCollection services)
    {
        if (AutomaticReportPreviewEnabled) services.AddHostedService<PreviewReportWorker>();
    }

    private sealed class DuePreviewReport
    {
        public Guid ScheduleId { get; set; }
        public Guid CityId { get; set; }
    }

    // Only the loopback LocalDB sandbox can register or open this worker.
    // Generates a private workbook; never dispatches, schedules notifications or accepts a client city.
    private sealed class PreviewReportWorker(IServiceScopeFactory services, ILogger<PreviewReportWorker> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
            do
            {
                try { await RunDue(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception e) { logger.LogWarning("Local preview report batch did not complete ({FailureType}).", e.GetType().Name); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }

        private async Task RunDue(CancellationToken ct)
        {
            using var scope = services.CreateScope();
            var core = scope.ServiceProvider.GetRequiredService<KafeDbContext>();
            var clock = TimeProvider.System;
            List<DuePreviewReport> candidates;
            await using (var read = Open(core))
            {
                var now = clock.GetUtcNow();
                candidates = await read.Database.SqlQuery<DuePreviewReport>($"""
                    SELECT TOP (40) s.Id AS ScheduleId, b.CityId
                    FROM v2.GrowthScheduledReports s
                    JOIN v2.PreviewReportScheduleCities b ON b.ScheduleId=s.Id
                    JOIN dbo.Cities c ON c.Id=b.CityId AND c.TimeZoneId=s.TimeZoneId
                    WHERE s.Enabled=1 AND s.NextRunUtc<={now}
                    AND s.ReportKey='branch-ledger-daily' AND s.AreaId IS NULL AND s.Channel={(int)GrowthChannel.Inbox}
                    AND EXISTS (SELECT 1 FROM v2.FeatureActivations f WHERE f.Feature={(int)GrowthFeature.ScheduledReports} AND f.Enabled=1)
                    AND EXISTS (SELECT 1 FROM dbo.ScopedRoleAssignments a
                        JOIN dbo.RolePermissions p ON p.RoleId=a.RoleId AND p.PermissionKey='Reports.Growth'
                        WHERE a.UserId=s.ManagerId AND a.BranchId IS NULL AND (a.CityId=b.CityId OR a.CityId IS NULL))
                    ORDER BY s.NextRunUtc,s.Id
                    """).ToListAsync(ct);
            }
            foreach (var target in candidates)
            {
                ct.ThrowIfCancellationRequested();
                await using var db = Open(core);
                await new SyntheticScheduledReportRunner(db, clock).RunOneAsync(target.ScheduleId, target.CityId, ct);
            }
        }
    }
}
