using System.Data;
using System.Globalization;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticScheduledReportOutcome { Disabled, Missing, UnverifiedSchedule, NotDue, NoScope, Generated }
public sealed record SyntheticScheduledReportResult(SyntheticScheduledReportOutcome Outcome,DateTimeOffset? NextUtc=null,byte[]? Workbook=null,int Branches=0,Guid? RunId=null);

/// <summary>Local scheduler proof for one private workbook; it does not transmit a report or use live channels.</summary>
public sealed class SyntheticScheduledReportRunner(KafeGrowthDbContext db,TimeProvider clock)
{
    public async Task<SyntheticScheduledReportResult> RunOneAsync(Guid scheduleId,Guid configuredCity,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticScheduledReportOutcome.Disabled);
        if(scheduleId==Guid.Empty||configuredCity==Guid.Empty)return new(SyntheticScheduledReportOutcome.Missing);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.GrowthScheduledReports WITH (UPDLOCK,HOLDLOCK) WHERE Id={scheduleId}
            """).SingleOrDefaultAsync(ct);
        if(locked!=scheduleId)return new(SyntheticScheduledReportOutcome.Missing);
        var schedule=await db.Set<GrowthScheduledReport>().SingleAsync(x=>x.Id==scheduleId,ct);
        if(!schedule.Enabled||!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.ScheduledReports&&f.Enabled,ct))
            return new(SyntheticScheduledReportOutcome.Disabled);
        var now=clock.GetUtcNow();
        if(schedule.NextRunUtc is not { } expected||expected>now)return new(SyntheticScheduledReportOutcome.NotDue,schedule.NextRunUtc);
        if(!string.Equals(schedule.ReportKey,"branch-ledger-daily",StringComparison.Ordinal)||
            !schedule.ScheduleRule.StartsWith("daily@",StringComparison.Ordinal)||
            !TimeOnly.TryParseExact(schedule.ScheduleRule[6..],"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))
            return new(SyntheticScheduledReportOutcome.UnverifiedSchedule);
        TimeZoneInfo zone;
        try{zone=TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZoneId);}
        catch(TimeZoneNotFoundException){return new(SyntheticScheduledReportOutcome.UnverifiedSchedule);}
        catch(InvalidTimeZoneException){return new(SyntheticScheduledReportOutcome.UnverifiedSchedule);}
        var dueDay=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(expected,zone).DateTime);
        var nowDay=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,zone).DateTime);
        var windowEnd=ClockTime(dueDay,TimeOnly.MinValue,zone);
        var windowStart=ClockTime(dueDay.AddDays(-1),TimeOnly.MinValue,zone);
        var next=ClockTime(nowDay,time,zone);
        if(next<=now)next=ClockTime(nowDay.AddDays(1),time,zone);
        if(windowStart>=windowEnd||next<=now)return new(SyntheticScheduledReportOutcome.UnverifiedSchedule);
        var rows=await new GrowthScopedReportReader(db,clock).ReadAsync(schedule.ManagerId,configuredCity,windowStart,windowEnd,100,ct);
        if(schedule.AreaId is { } area)
        {
            var allowed=await db.Set<BranchGeoProfile>().AsNoTracking().Where(p=>p.AreaId==area&&p.CityId==configuredCity).Select(p=>p.BranchId).ToListAsync(ct);
            rows=rows.Where(x=>allowed.Contains(x.BranchId)).ToArray();
        }
        if(rows.Count==0)return new(SyntheticScheduledReportOutcome.NoScope);
        var sheet=GrowthReportExport.Xlsx(rows.Select(x=>new BranchExportLine(x.Name,x.Bookings,x.BranchCreditRial,x.BranchDebitRial)).ToArray());

        var runId=Guid.NewGuid();
        var digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(sheet));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v2.ScheduledReportRuns(Id,ScheduleId,ManagerId,DueUtc,GeneratedUtc,Workbook,Sha256,BranchCount)
            VALUES({runId},{schedule.Id},{schedule.ManagerId},{expected},{now},{sheet},{digest},{rows.Count})
            """,ct);

        schedule.NextRunUtc=next;
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return new(SyntheticScheduledReportOutcome.Generated,next,sheet,rows.Count,runId);
    }


    private sealed class ReportArtifact
    {
        public byte[] Workbook {get;set;}=[];
        public string Sha256 {get;set;}="";
    }
    private sealed class ReportRecipient
    {
        public bool NotificationQueued {get;set;}
        public int Channel {get;set;}
    }

    public async Task<byte[]?> ReadOwnedWorkbookAsync(Guid authenticatedActor,Guid runId,CancellationToken ct=default)
    {
        if(!Allowed()||authenticatedActor==Guid.Empty||runId==Guid.Empty)return null;
        var file=await db.Database.SqlQuery<ReportArtifact>($"""
            SELECT r.Workbook,r.Sha256 FROM v2.ScheduledReportRuns r
            JOIN v2.GrowthScheduledReports s ON s.Id=r.ScheduleId AND s.ManagerId=r.ManagerId
            WHERE r.Id={runId} AND r.ManagerId={authenticatedActor}
            """).SingleOrDefaultAsync(ct);
        if(file is null)return null;
        var computed=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file.Workbook));
        return StringComparer.OrdinalIgnoreCase.Equals(computed,file.Sha256)?file.Workbook:null;
    }

    public async Task<SyntheticNoticeResult> QueueOwnedReportNoticeAsync(Guid authenticatedActor,Guid runId,CancellationToken ct=default)
    {
        if(!Allowed()||authenticatedActor==Guid.Empty||runId==Guid.Empty)return new(SyntheticNoticeOutcome.Disabled);
        var address=await db.Database.SqlQuery<ReportRecipient>($"""
            SELECT r.NotificationQueued,s.Channel FROM v2.ScheduledReportRuns r
            JOIN v2.GrowthScheduledReports s ON s.Id=r.ScheduleId AND s.ManagerId=r.ManagerId
            WHERE r.Id={runId} AND r.ManagerId={authenticatedActor}
            """).SingleOrDefaultAsync(ct);
        if(address is null)return new(SyntheticNoticeOutcome.Missing);
        if(address.NotificationQueued)return new(SyntheticNoticeOutcome.Replayed);
        // Local acceptance routes only into a private synthetic Inbox. No SMS, e-mail, browser push or provider call.
        if(address.Channel!=(int)GrowthChannel.Inbox)return new(SyntheticNoticeOutcome.Disabled);
        var channel=GrowthChannel.Inbox;
        var desired=await new SyntheticNoticeQueueWriter(db,clock).EnqueueAsync(authenticatedActor,
            "branch-report-ready",$"growth:v1:report-ready:{runId:N}",[channel],new HashSet<GrowthChannel>{channel},false,false,ct);
        if(desired.Outcome is SyntheticNoticeOutcome.Enqueued or SyntheticNoticeOutcome.Replayed)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE v2.ScheduledReportRuns SET NotificationQueued=1 WHERE Id={runId} AND ManagerId={authenticatedActor}
                """,ct);
        return desired;
    }

    private static DateTimeOffset ClockTime(DateOnly day,TimeOnly time,TimeZoneInfo zone)
    {
        var local=day.ToDateTime(time,DateTimeKind.Unspecified);
        for(var i=0;i<180&&zone.IsInvalidTime(local);i++)local=local.AddMinutes(1);
        if(zone.IsInvalidTime(local))return DateTimeOffset.MinValue;
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local,zone),TimeSpan.Zero);
    }
    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

