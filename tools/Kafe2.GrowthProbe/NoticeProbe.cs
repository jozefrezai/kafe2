using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static class NoticeProbe
{
    internal static async Task Run()
    {
        var factory=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>factory.CreateDbContext([]);
        await using var target=Open();
        var ids=await target.Database.SqlQueryRaw<Guid>("""
            SELECT TOP(1) u.Id AS [Value] FROM dbo.AspNetUsers u
            WHERE NOT EXISTS(SELECT 1 FROM v2.ChannelConsents c WHERE c.CustomerId=u.Id)
            AND NOT EXISTS(SELECT 1 FROM v2.CustomerGrowthPreferences p WHERE p.CustomerId=u.Id)
            ORDER BY u.Id
            """).ToListAsync();
        var customer=ids.Single();
        var now=new DateTimeOffset(2026,12,14,9,0,0,TimeSpan.Zero);
        var clock=new Clock(now);
        var feature=await target.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.ChannelNotifications);
        feature.Enabled=true;feature.Revision++;feature.ChangedUtc=now.AddMinutes(-60);feature.ChangedByUserId=customer;
        var topic="qa:notice:"+Guid.NewGuid().ToString("N");
        var key="qa:event:"+Guid.NewGuid().ToString("N");
        var channels=new[]{GrowthChannel.Sms,GrowthChannel.Inbox};
        target.Add(new CustomerGrowthPreferences {CustomerId=customer,DailyNoticeLimit=4});
        foreach(var c in channels)
            target.AddRange(new ChannelConsent {CustomerId=customer,Channel=c,GrantedUtc=now.AddHours(-2),PolicyRevision=1,
                    RevokedUtc=c==GrowthChannel.Sms?now.AddHours(-1):null},
                new NoticeSubscription {CustomerId=customer,Channel=c,Topic=topic,Active=true,MinGapMinutes=0},
                new GrowthMessageTemplate {Id=Guid.NewGuid(),Channel=c,TemplateKey=topic,Revision=1,BodyTemplate="Synthetic notice",Published=true});
        await target.SaveChangesAsync();

        await using var one=Open();await using var two=Open();
        var results=await Task.WhenAll(new SyntheticNoticeQueueWriter(one,clock).EnqueueAsync(customer,topic,key,channels,channels.ToHashSet(),false,false),
            new SyntheticNoticeQueueWriter(two,clock).EnqueueAsync(customer,topic,key,channels,channels.ToHashSet(),false,false));
        Equal(1,results.Count(x=>x.Outcome==SyntheticNoticeOutcome.Enqueued));
        Equal(1,results.Count(x=>x.Outcome==SyntheticNoticeOutcome.Replayed));
        var queued=results.Single(x=>x.Outcome==SyntheticNoticeOutcome.Enqueued);
        Equal(GrowthChannel.Inbox,queued.Channel!.Value);
        await using(var revoke=Open())
            Equal(1,(await new SyntheticNoticeQueueWriter(revoke,clock).RevokeAsync(customer,GrowthChannel.Inbox)).CancelledCount);
        await using(var after=Open())
            Equal(SyntheticNoticeOutcome.PolicyDenied,(await new SyntheticNoticeQueueWriter(after,clock)
                .EnqueueAsync(customer,topic,key+"-later",channels,channels.ToHashSet(),false,false)).Outcome);
        Equal(1,await target.Set<GrowthDelivery>().CountAsync(q=>q.CustomerId==customer&&q.EventKey==key&&
            q.State==GrowthDeliveryState.Cancelled&&q.CostRial==0&&q.SentUtc==null));
        feature.Enabled=false;feature.ChangedUtc=now.AddHours(1);feature.Revision++;
        await target.SaveChangesAsync();
        Console.WriteLine("PASS: revoked SMS skipped, one internal queue record under retry, revocation cancelled the queued item and blocked later sends, zero cost and no live notification.");
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

