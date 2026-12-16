using System.Globalization;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record ReportScheduleInput(string Action,string? Time,bool? Enabled,Guid? Id,Guid? Run,DateTimeOffset? Expected);
    private sealed class ReportRunListRow
    {
        public Guid Id {get;set;}
        public DateTimeOffset DueUtc {get;set;}
        public int BranchCount {get;set;}
    }
    internal static async Task<IResult> ReportSchedule(KafeDbContext core,Guid actor,string role,Guid city,ReportScheduleInput input,CancellationToken ct)
    {
        if(role!="Manager"||actor==Guid.Empty||city==Guid.Empty)return Results.StatusCode(403);
        if(input.Action is not ("list" or "save" or "run" or "file"))return Results.BadRequest();
        await using var db=Open(core);
        // Only a city-level reporting grant may schedule whole-city files. A narrower regional/branch grant can still use the scoped ad-hoc report.
        if(await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
                SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON s.RoleId=p.RoleId
                WHERE s.UserId={actor} AND p.PermissionKey='Reports.Growth' AND s.BranchId IS NULL
                    AND (s.CityId={city} OR s.CityId IS NULL)
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct)!=1)return Results.StatusCode(403);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.ScheduledReports&&f.Enabled,ct))
            return Results.Conflict(new {reason="Disabled"});
        // City is a durable identity, not inferred from a zone or a request's current UI scope.
        // Old preview rows without a verified binding are not selected, run or returned by this UI.
        var boundIds=db.Database.SqlQuery<Guid>($"""
            SELECT ScheduleId AS [Value] FROM v2.PreviewReportScheduleCities WHERE CityId={city}
            """);
        var own=db.Set<GrowthScheduledReport>().Where(x=>boundIds.Contains(x.Id)&&x.ManagerId==actor&&x.AreaId==null&&
            x.ReportKey=="branch-ledger-daily"&&x.Channel==GrowthChannel.Inbox);
        var zoneId=await core.Cities.AsNoTracking().Where(x=>x.Id==city).Select(x=>x.TimeZoneId).SingleOrDefaultAsync(ct);
        if(zoneId is null)return Results.NotFound();
        var clock=TimeProvider.System;
        var zone=TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        if(input.Action=="list")
        {
            var rows=await own.AsNoTracking().Select(x=>new{x.Id,x.ScheduleRule,x.NextRunUtc,x.Enabled}).Take(2).ToListAsync(ct);
            if(rows.Count>1)return Results.Conflict(new{reason="AmbiguousSchedule"});
            var row=rows.FirstOrDefault();
            var runs=row is null?[]:await db.Database.SqlQuery<ReportRunListRow>($"""
                SELECT TOP(10) Id,DueUtc,BranchCount FROM v2.ScheduledReportRuns
                  WHERE ScheduleId={row.Id} AND ManagerId={actor} ORDER BY DueUtc DESC,Id
                """).ToListAsync(ct);
            return Results.Ok(new{preview=true,zone=zoneId,schedule=row,runs,autoExecution=AutomaticReportPreviewEnabled});
        }
        if(input.Action=="file")
        {
            if(input.Run is not { } run||run==Guid.Empty)return Results.BadRequest();
            var isOwnedSchedule=await db.Database.SqlQuery<int>($"""
                SELECT CASE WHEN EXISTS(SELECT 1 FROM v2.ScheduledReportRuns r
                   JOIN v2.GrowthScheduledReports s ON s.Id=r.ScheduleId AND s.ManagerId=r.ManagerId
                   JOIN v2.PreviewReportScheduleCities b ON b.ScheduleId=s.Id AND b.CityId={city}
                   WHERE r.Id={run} AND r.ManagerId={actor} AND s.AreaId IS NULL AND s.ReportKey='branch-ledger-daily'
                   AND s.Channel={(int)GrowthChannel.Inbox} AND s.TimeZoneId={zoneId}) THEN 1 ELSE 0 END AS [Value]
                """).SingleAsync(ct);
            var contents=isOwnedSchedule==1?await new SyntheticScheduledReportRunner(db,clock).ReadOwnedWorkbookAsync(actor,run,ct):null;
            return contents is null?Results.NotFound():Results.File(contents,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet","kafe2-daily-preview.xlsx");
        }
        if(input.Action=="run")
        {
            if(input.Id is not { } id||id==Guid.Empty||input.Expected is not { } expected)return Results.BadRequest();
            var row=await own.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==id,ct);
            if(row is null)return Results.NotFound();
            if(!row.Enabled||row.TimeZoneId!=zoneId||row.NextRunUtc!=expected||expected>clock.GetUtcNow().AddDays(2))
                return Results.Conflict(new{reason="ScheduleChanged"});
            // Intentional isolated dry-run of this exact due occurrence; no OS clock or live scheduler is changed.
            var result=await new SyntheticScheduledReportRunner(db,new SandboxActionClock(expected.AddSeconds(1))).RunOneAsync(id,city,ct);
            return result.Outcome==SyntheticScheduledReportOutcome.Generated
                ?Results.Ok(new{preview=true,result.RunId,result.NextUtc,result.Branches,transmitted=false})
                :Results.Conflict(new{reason=result.Outcome.ToString()});
        }
        if(input.Enabled is not {} enabled||!TimeOnly.TryParseExact(input.Time,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))
            return Results.BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var key=$"kafe2:growth:report-schedule:{actor:N}:{city:N}";
        var granted=await db.Database.SqlQuery<int>($"""
            DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={key},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
            SELECT @r AS [Value];
            """).ToListAsync(ct);
        if(granted.Count!=1||granted[0]<0)return Results.Conflict(new{reason="Busy"});
        var matches=await own.Take(2).ToListAsync(ct);
        if(matches.Count>1)return Results.Conflict(new{reason="AmbiguousSchedule"});
        var selected=matches.FirstOrDefault();
        if(selected is not null&&(selected.TimeZoneId!=zoneId||input.Id!=selected.Id||selected.NextRunUtc!=input.Expected)||
           selected is null&&(input.Id is not null||input.Expected is not null))return Results.Conflict(new{reason="ScheduleChanged"});
        if(selected is null)
        {
            selected=new GrowthScheduledReport {Id=Guid.NewGuid(),ManagerId=actor,ReportKey="branch-ledger-daily",TimeZoneId=zoneId,Channel=GrowthChannel.Inbox};
            db.Add(selected);
        }
        var rule="daily@"+time.ToString("HH:mm",CultureInfo.InvariantCulture);
        var now=clock.GetUtcNow();
        if(selected.ScheduleRule!=rule||selected.Enabled!=enabled||selected.NextRunUtc is null)
        {
            selected.ScheduleRule=rule;selected.Enabled=enabled;
            selected.NextRunUtc=enabled?UpcomingReport(now,time,zone):null;
        }
        await db.SaveChangesAsync(ct);
        if(matches.Count==0)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT v2.PreviewReportScheduleCities(ScheduleId,CityId) VALUES({selected.Id},{city})
                """,ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new{preview=true,selected.Id,selected.NextRunUtc,selected.Enabled,autoExecution=AutomaticReportPreviewEnabled});
    }
    private static DateTimeOffset UpcomingReport(DateTimeOffset now,TimeOnly time,TimeZoneInfo zone)
    {
        var day=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,zone).DateTime);
        DateTimeOffset At(DateOnly d)
        {
            var local=d.ToDateTime(time,DateTimeKind.Unspecified);
            while(zone.IsInvalidTime(local))local=local.AddMinutes(1);
            return new(TimeZoneInfo.ConvertTimeToUtc(local,zone),TimeSpan.Zero);
        }
        var first=At(day);
        return first>now?first:At(day.AddDays(1));
    }
}