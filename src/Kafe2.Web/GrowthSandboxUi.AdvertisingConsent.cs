using System.Data;
using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    // Match the subscription topic and template key checked by the existing queue writer.
    private const string AdvertisingTopic = "branch-advertising-v2";

    private static async Task<IResult> AdvertisingConsent(KafeGrowthDbContext db, Guid customer, NoticeChoice input, CancellationToken ct)
    {
        if (input.Topic != AdvertisingTopic || input.Channel != (int)GrowthChannel.Inbox ||
            input.Allow == true && !input.Confirmed)
            return Results.BadRequest();

        var channel = GrowthChannel.Inbox;
        var now = TimeProvider.System.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var owner = await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.AspNetUsers WITH (UPDLOCK,HOLDLOCK) WHERE Id={customer}
            """).SingleOrDefaultAsync(ct);
        if (owner == Guid.Empty || owner != customer) return Results.Unauthorized();

        var channelAllowed = await db.Set<ChannelConsent>().AnyAsync(x => x.CustomerId == customer && x.Channel == channel &&
            x.GrantedUtc <= now && x.RevokedUtc == null, ct);
        var subscription = await db.Set<NoticeSubscription>().SingleOrDefaultAsync(x => x.CustomerId == customer &&
            x.Channel == channel && x.Topic == AdvertisingTopic, ct);
        if (input.Allow is null)
            return Results.Ok(new { preview = true, channelAllowed, active = channelAllowed && subscription?.Active == true });
        if (input.Allow == true && !channelAllowed)
            return Results.Conflict(new { reason = "NoChannelConsent" });

        var cancelled = 0;
        if (input.Allow == true)
        {
            if (subscription is null)
                db.Add(new NoticeSubscription { CustomerId = customer, Channel = channel, Topic = AdvertisingTopic, Active = true });
            else subscription.Active = true;
        }
        else
        {
            if (subscription is not null) subscription.Active = false;
            var templates = db.Set<GrowthMessageTemplate>().Where(x => x.TemplateKey == AdvertisingTopic && x.Channel == channel);
            cancelled = await db.Set<GrowthDelivery>().Where(x => x.CustomerId == customer && x.Channel == channel &&
                x.State == GrowthDeliveryState.Queued && templates.Any(t => t.Id == x.TemplateId))
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.State, GrowthDeliveryState.Cancelled), ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { preview = true, channelAllowed, active = input.Allow == true, cancelled });
    }
}

