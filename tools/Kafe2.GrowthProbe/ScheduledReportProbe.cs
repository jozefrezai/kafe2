using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class ScheduledReportProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>f.CreateDbContext([]);
        await using var target=Open();
        await using var v1=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        var chosen=await (from b in v1.Branches join business in v1.Businesses on b.BusinessId equals business.Id
                          orderby b.Id select new{b.Id,b.CityId,business.OwnerId}).FirstAsync();
        var outsider=new KafeUser {Id=Guid.NewGuid()};
        var guest=new KafeUser {Id=Guid.NewGuid()};
        v1.AddRange(outsider,guest);
        var samples=new DateTimeOffset(2026,12,19,13,35,0,TimeSpan.Zero); // 17:05 local
        for(var i=0;i<5;i++)
        {
            var seat=new SeatResource {Id=Guid.NewGuid(),BranchId=chosen.Id,Label="Heat "+Guid.NewGuid().ToString("N")[..10],Seats=2,OnlineSeats=2,DefaultVisitMinutes=60};
            var start=samples.AddMinutes(i*2);
            v1.AddRange(seat,new Booking {Id=Guid.NewGuid(),BranchId=chosen.Id,CustomerId=guest.Id,SeatResourceId=seat.Id,
                PartySize=2,StartsUtc=start,VisitEndsUtc=start.AddHours(1),BlocksUntilUtc=start.AddHours(1),State=BookingState.Confirmed});
        }
        await v1.SaveChangesAsync();
        var now=new DateTimeOffset(2026,12,20,4,0,0,TimeSpan.Zero);
        var clock=new Clock(now);
        var flag=await target.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.ScheduledReports);
        flag.Enabled=true;flag.Revision++;flag.ChangedUtc=now.AddDays(-1);flag.ChangedByUserId=chosen.OwnerId;
        var due=new DateTimeOffset(2026,12,20,3,30,0,TimeSpan.Zero);
        var owner=Make(chosen.OwnerId);
        var noScope=Make(outsider.Id);

        var notifications=await target.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.ChannelNotifications);
        notifications.Enabled=true;notifications.Revision++;notifications.ChangedUtc=now.AddDays(-1);notifications.ChangedByUserId=chosen.OwnerId;
        if(!await target.Set<CustomerGrowthPreferences>().AnyAsync(x=>x.CustomerId==chosen.OwnerId))
            target.Add(new CustomerGrowthPreferences {CustomerId=chosen.OwnerId,DailyNoticeLimit=5});
        var permitted=await target.Set<ChannelConsent>().SingleOrDefaultAsync(x=>x.CustomerId==chosen.OwnerId&&x.Channel==GrowthChannel.Inbox);
        if(permitted is null)target.Add(new ChannelConsent {CustomerId=chosen.OwnerId,Channel=GrowthChannel.Inbox,PolicyRevision=1,GrantedUtc=now.AddDays(-1)});
        else {permitted.RevokedUtc=null;permitted.GrantedUtc=now.AddDays(-1);}
        const string topic="branch-report-ready";
        if(!await target.Set<NoticeSubscription>().AnyAsync(x=>x.CustomerId==chosen.OwnerId&&x.Channel==GrowthChannel.Inbox&&x.Topic==topic))
            target.Add(new NoticeSubscription {CustomerId=chosen.OwnerId,Channel=GrowthChannel.Inbox,Topic=topic,Active=true});
        if(!await target.Set<GrowthMessageTemplate>().AnyAsync(x=>x.Channel==GrowthChannel.Inbox&&x.TemplateKey==topic&&x.Published))
            target.Add(new GrowthMessageTemplate {Id=Guid.NewGuid(),Channel=GrowthChannel.Inbox,TemplateKey=topic,Revision=1,Published=true,BodyTemplate="Synthetic report ready"});

        target.AddRange(owner,noScope);await target.SaveChangesAsync();

        var heatmap=new GrowthDemandAnalysisReader(target,clock);
        var cells=await heatmap.ReadAsync(chosen.OwnerId,chosen.CityId,samples.AddMinutes(-20),samples.AddHours(1),5);
        var same=cells.Single(c=>c.LocalHour==17);
        Equal(5L,same.BookingCount);
        Equal(0,(await heatmap.ReadAsync(outsider.Id,chosen.CityId,samples.AddMinutes(-20),samples.AddHours(1),5)).Count);
        await using(var invalid=Open())
            Equal(SyntheticScheduledReportOutcome.NoScope,(await new SyntheticScheduledReportRunner(invalid,clock).RunOneAsync(noScope.Id,chosen.CityId)).Outcome);
        await using var a=Open();await using var parallel=Open();
        var result=await Task.WhenAll(new SyntheticScheduledReportRunner(a,clock).RunOneAsync(owner.Id,chosen.CityId),
            new SyntheticScheduledReportRunner(parallel,clock).RunOneAsync(owner.Id,chosen.CityId));
        Equal(1,result.Count(x=>x.Outcome==SyntheticScheduledReportOutcome.Generated));
        Equal(1,result.Count(x=>x.Outcome==SyntheticScheduledReportOutcome.NotDue));
        var generated=result.Single(x=>x.Outcome==SyntheticScheduledReportOutcome.Generated);
        Equal(due.AddDays(1),generated.NextUtc!.Value);
        if(generated.Branches<=0||generated.Workbook is not {Length:>100})
            throw new InvalidOperationException("The generated retrieval had no workbook.");

        var runId=generated.RunId!.Value;
        await using(var read=Open())
        {
            var durable=await new SyntheticScheduledReportRunner(read,clock).ReadOwnedWorkbookAsync(chosen.OwnerId,runId);
            Equal(true,durable is not null&&durable.SequenceEqual(generated.Workbook!));
        }
        await using(var foreign=Open())
            Equal<byte[]?>(null,await new SyntheticScheduledReportRunner(foreign,clock).ReadOwnedWorkbookAsync(outsider.Id,runId));
        await using var q1=Open();await using var q2=Open();
        var notices=await Task.WhenAll(new SyntheticScheduledReportRunner(q1,clock).QueueOwnedReportNoticeAsync(chosen.OwnerId,runId),
            new SyntheticScheduledReportRunner(q2,clock).QueueOwnedReportNoticeAsync(chosen.OwnerId,runId));
        Equal(1,notices.Count(n=>n.Outcome==SyntheticNoticeOutcome.Enqueued));
        Equal(1,notices.Count(n=>n.Outcome==SyntheticNoticeOutcome.Replayed));
        Equal(1,await target.Set<GrowthDelivery>().CountAsync(n=>n.CustomerId==chosen.OwnerId&&
            n.EventKey==$"growth:v1:report-ready:{runId:N}"&&n.State==GrowthDeliveryState.Queued&&n.SentUtc==null));
        notifications.Enabled=false;notifications.Revision++;notifications.ChangedUtc=now.AddMinutes(1);

        flag.Enabled=false;flag.Revision++;flag.ChangedUtc=now.AddMinutes(1);await target.SaveChangesAsync();
        Console.WriteLine("PASS: authorized heatmap used local buckets; outsider denied; private workbook persisted once, verified after a fresh context, no outsider access, one internal notice under concurrent starts.");

        GrowthScheduledReport Make(Guid who)=>new() {Id=Guid.NewGuid(),ManagerId=who,ReportKey="branch-ledger-daily",
            TimeZoneId="Asia/Tehran",ScheduleRule="daily@07:00",Channel=GrowthChannel.Inbox,NextRunUtc=due,Enabled=true};
    }
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

