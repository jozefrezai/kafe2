using System.Data;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticNoticeOutcome { Disabled, Missing, PolicyDenied, Enqueued, Replayed, Revoked }
public sealed record SyntheticNoticeResult(SyntheticNoticeOutcome Outcome,Guid? DeliveryId=null,
    GrowthChannel? Channel=null,NoticeDecision? Reason=null,int CancelledCount=0);

/// <summary>Local-only queue/outcome proof. Does not send email, SMS, browser notifications or live account messages.</summary>
public sealed class SyntheticNoticeQueueWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    public async Task<SyntheticNoticeResult> EnqueueAsync(Guid customer,string templateKey,string eventKey,
        IReadOnlyList<GrowthChannel> serverFallback,IReadOnlySet<GrowthChannel> simulatedAvailability,
        bool needsAreaMatch,bool verifiedSavedAreaMatch,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticNoticeOutcome.Disabled);
        if(customer==Guid.Empty||string.IsNullOrWhiteSpace(templateKey)||templateKey.Length>80||string.IsNullOrWhiteSpace(eventKey)||
            eventKey.Length>130||serverFallback.Count==0||serverFallback.Count>4||serverFallback.Distinct().Count()!=serverFallback.Count||
            serverFallback.Any(x=>!Enum.IsDefined(x)))return new(SyntheticNoticeOutcome.Missing);
        EnsureFresh();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        if(!await LockCustomer(customer,ct))return new(SyntheticNoticeOutcome.Missing);
        var replay=await db.Set<GrowthDelivery>().AsNoTracking().Where(q=>q.CustomerId==customer&&q.EventKey==eventKey)
            .OrderBy(x=>x.Id).FirstOrDefaultAsync(ct);
        if(replay is not null)return new(SyntheticNoticeOutcome.Replayed,replay.Id,replay.Channel);
        var now=clock.GetUtcNow();
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.ChannelNotifications&&f.Enabled&&f.ChangedUtc<=now,ct))
            return new(SyntheticNoticeOutcome.Disabled);
        var pref=await db.Set<CustomerGrowthPreferences>().AsNoTracking().SingleOrDefaultAsync(p=>p.CustomerId==customer,ct);
        TimeZoneInfo zone;
        try {zone=pref?.TimeZoneId is { Length: >0 } id?TimeZoneInfo.FindSystemTimeZoneById(id):TimeZoneInfo.Utc;}
        catch(TimeZoneNotFoundException){return new(SyntheticNoticeOutcome.PolicyDenied,Reason:NoticeDecision.Invalid);}
        catch(InvalidTimeZoneException){return new(SyntheticNoticeOutcome.PolicyDenied,Reason:NoticeDecision.Invalid);}
        var prior=await db.Set<GrowthDelivery>().AsNoTracking().Where(q=>q.CustomerId==customer&&q.DueUtc>=now.AddDays(-2)&&
            q.State!=GrowthDeliveryState.Cancelled&&q.State!=GrowthDeliveryState.Failed).Select(q=>q.DueUtc).ToListAsync(ct);
        var today=TimeZoneInfo.ConvertTime(now,zone).Date;
        var count=prior.Count(t=>TimeZoneInfo.ConvertTime(t,zone).Date==today);
        var list=await (from c in db.Set<ChannelConsent>().AsNoTracking()
            join s in db.Set<NoticeSubscription>().AsNoTracking() on new{c.CustomerId,c.Channel} equals new{s.CustomerId,s.Channel}
            join t in db.Set<GrowthMessageTemplate>().AsNoTracking() on c.Channel equals t.Channel
            where c.CustomerId==customer && s.Topic==templateKey && t.TemplateKey==templateKey && t.Published
            select new {c.Channel,c.GrantedUtc,c.RevokedUtc,s.Active,s.MinGapMinutes,t.Id}).ToListAsync(ct);
        var options=serverFallback.Where(ch=>list.Any(x=>x.Channel==ch)).Select(ch=>list.Single(x=>x.Channel==ch)).ToArray();
        var last=prior.Count==0?(DateTimeOffset?)null:prior.Max();
        var sinceMax=options.Where(x=>x.Active&&simulatedAvailability.Contains(x.Channel)&&x.GrantedUtc<=now&&
            (x.RevokedUtc==null||x.RevokedUtc>now)).Select(x=>x.MinGapMinutes).DefaultIfEmpty().Max();
        var result=NoticeRoutingPolicy.Choose(new NoticeRoutingInput(now,zone,pref?.QuietFrom,pref?.QuietUntil,
            pref?.DailyNoticeLimit??0,count,sinceMax,last,needsAreaMatch,pref?.SavedAreaId is not null&&verifiedSavedAreaMatch,
            options.Select(x=>new NoticeChannelChoice(ToPolicy(x.Channel),x.GrantedUtc,x.RevokedUtc,x.Active,
                simulatedAvailability.Contains(x.Channel))).ToArray()));
        if(result.Decision!=NoticeDecision.Route)return new(SyntheticNoticeOutcome.PolicyDenied,Reason:result.Decision);
        var target=options.Single(x=>ToPolicy(x.Channel)==result.Channel);
        var queued=new GrowthDelivery {Id=Guid.NewGuid(),CustomerId=customer,Channel=target.Channel,TemplateId=target.Id,EventKey=eventKey,
            CostRial=0,Attempts=0,DueUtc=now,State=GrowthDeliveryState.Queued};
        db.Add(queued);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SyntheticNoticeOutcome.Enqueued,queued.Id,queued.Channel);
    }


    public async Task<SyntheticNoticeResult> EnqueueForBranchAsync(Guid customer,Guid publishedBranch,string templateKey,string eventKey,
        IReadOnlyList<GrowthChannel> serverFallback,IReadOnlySet<GrowthChannel> simulatedAvailability,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticNoticeOutcome.Disabled);
        var match=await new GrowthAudienceReader(db).MatchBranchAsync(customer,publishedBranch,ct);
        if(match==GrowthAudienceMatch.None)return new(SyntheticNoticeOutcome.PolicyDenied,Reason:NoticeDecision.AreaUnknown);
        return await EnqueueAsync(customer,templateKey,eventKey,serverFallback,simulatedAvailability,
            match!=GrowthAudienceMatch.Favorite,match!=GrowthAudienceMatch.None,ct);
    }

    public async Task<SyntheticNoticeResult> RevokeAsync(Guid authenticatedCustomer,GrowthChannel channel,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticNoticeOutcome.Disabled);
        if(authenticatedCustomer==Guid.Empty||!Enum.IsDefined(channel))return new(SyntheticNoticeOutcome.Missing);
        EnsureFresh();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        if(!await LockCustomer(authenticatedCustomer,ct))return new(SyntheticNoticeOutcome.Missing);
        var consent=await db.Set<ChannelConsent>().SingleOrDefaultAsync(x=>x.CustomerId==authenticatedCustomer&&x.Channel==channel,ct);
        if(consent is null)return new(SyntheticNoticeOutcome.Missing);
        var now=clock.GetUtcNow();
        if(consent.RevokedUtc is { } revoked&&revoked<=now)return new(SyntheticNoticeOutcome.Replayed,Channel:channel);
        if(now<consent.GrantedUtc)return new(SyntheticNoticeOutcome.PolicyDenied,Reason:NoticeDecision.Invalid);
        consent.RevokedUtc=now;
        var cancelled=await db.Set<GrowthDelivery>().Where(q=>q.CustomerId==authenticatedCustomer&&q.Channel==channel&&q.State==GrowthDeliveryState.Queued)
            .ExecuteUpdateAsync(x=>x.SetProperty(q=>q.State,GrowthDeliveryState.Cancelled),ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SyntheticNoticeOutcome.Revoked,Channel:channel,CancelledCount:cancelled);
    }

    private static NoticeChannel ToPolicy(GrowthChannel channel)=>channel switch
    {
        GrowthChannel.Sms=>NoticeChannel.Sms,GrowthChannel.Email=>NoticeChannel.Email,
        GrowthChannel.Inbox=>NoticeChannel.Inbox,GrowthChannel.Browser=>NoticeChannel.Browser,
        _=>throw new ArgumentOutOfRangeException(nameof(channel))
    };
    private async Task<bool> LockCustomer(Guid id,CancellationToken ct)=>
        (await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.AspNetUsers WITH (UPDLOCK,HOLDLOCK) WHERE Id={id}
            """).SingleOrDefaultAsync(ct))==id;
    private void EnsureFresh()
    {
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
    }
    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

