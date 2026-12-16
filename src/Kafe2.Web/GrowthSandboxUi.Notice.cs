using System.Data;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record NoticeChoice(int Channel, bool? Allow, bool Confirmed, string? Topic=null);
    internal static async Task<IResult> Notice(KafeDbContext core, Guid customer, NoticeChoice input, CancellationToken ct)
    {
        if (input.Topic is null && (input.Allow is null || !Enum.IsDefined((GrowthChannel)input.Channel) || input.Allow == true && !input.Confirmed))
            return Results.BadRequest();
        await using var db=Open(core);
        if (!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.ChannelNotifications&&f.Enabled,ct))
            return Results.StatusCode(409);
        if(input.Topic is not null)return await AdvertisingConsent(db,customer,input,ct);
        var channel=(GrowthChannel)input.Channel;
        var clock=TimeProvider.System;
        if(input.Allow != true)
        {
            var outcome=await new SyntheticNoticeQueueWriter(db,clock).RevokeAsync(customer,channel,ct);
            return outcome.Outcome switch {
                SyntheticNoticeOutcome.Revoked or SyntheticNoticeOutcome.Replayed or SyntheticNoticeOutcome.Missing =>
                    Results.Ok(new {channel,active=false,preview=true}),
                _ => Results.StatusCode(409)
            };
        }
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var owner=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.AspNetUsers WITH (UPDLOCK,HOLDLOCK) WHERE Id={customer}
            """).SingleOrDefaultAsync(ct);
        if(owner!=customer)return Results.Unauthorized();
        // Runtime isolation and explicit opt-in only. This endpoint cannot send or schedule any message.
        var existing=await db.Set<ChannelConsent>().SingleOrDefaultAsync(x=>x.CustomerId==customer&&x.Channel==channel,ct);
        var now=clock.GetUtcNow();
        const int revision=1;
        if(existing is null)db.Add(new ChannelConsent {CustomerId=customer,Channel=channel,PolicyRevision=revision,GrantedUtc=now});
        else if(existing.RevokedUtc is not null || existing.PolicyRevision!=revision)
        {
            if(existing.GrantedUtc>now || existing.RevokedUtc is { } revoked&&revoked>now)return Results.StatusCode(409);
            existing.GrantedUtc=now;existing.RevokedUtc=null;existing.PolicyRevision=revision;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new {channel,active=true,preview=true,policyRevision=revision});
    }
}

