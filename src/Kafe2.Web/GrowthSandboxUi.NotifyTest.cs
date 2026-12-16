using System.Data;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record NotifyTestInput(string Action,Guid? RequestId);
    private const string LocalFailureTemplate="sandbox-provider-failure-v2";
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,Guid> NotificationFixtures=new(StringComparer.Ordinal);
    internal static void RememberNotificationFixture(KafeDbContext core,Guid verifiedCustomer)
    {
        if(Enabled&&verifiedCustomer!=Guid.Empty)
            NotificationFixtures[core.Database.GetDbConnection().Database]=verifiedCustomer;
    }
    private const string LocalFailurePrefix="preview:provider-failure:";
    internal static async Task<IResult> NotifyTest(KafeDbContext core,Guid actor,string role,Guid city,NotifyTestInput input,CancellationToken ct)
    {
        if(role!="Manager")return Results.StatusCode(403);
        if(input.Action is not ("list" or "fail"))return Results.BadRequest();
        await using var db=Open(core);
        var allowed=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
              WHERE s.UserId={actor} AND p.PermissionKey='Integrations.Configure' AND s.BranchId IS NULL
                AND (s.CityId={city} OR s.CityId IS NULL)) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct)==1;
        if(!allowed)return Results.StatusCode(403);
        // Deliberately not user-selectable. No real recipient or outbound provider can be supplied.
        if(input.Action=="fail"&&!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.ChannelNotifications&&f.Enabled,ct))
            return Results.Conflict(new {reason="Disabled"});
        if(!NotificationFixtures.TryGetValue(core.Database.GetDbConnection().Database,out var id))
            return Results.Conflict(new {reason="NoFixture"});
        var cohort=LocalFailurePrefix+city.ToString("N")+":";
        if(input.Action=="list"){
            var list=await db.Set<GrowthDelivery>().AsNoTracking()
                .Where(d=>d.CustomerId==id&&d.Channel==GrowthChannel.Inbox&&d.EventKey.StartsWith(cohort))
                .OrderByDescending(d=>d.DueUtc).Select(d=>new {d.State,d.Attempts,d.CostRial,d.DueUtc}).Take(30).ToListAsync(ct);
            return Results.Ok(new {preview=true,deliveries=list,live=false});
        }
        if(input.RequestId is not { } request||request==Guid.Empty)return Results.BadRequest();

        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var owner=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.AspNetUsers WITH(UPDLOCK,HOLDLOCK) WHERE Id={id}
            """).SingleOrDefaultAsync(ct);
        if(owner!=id)return Results.NotFound();
        var key=cohort+request.ToString("N");
        var existing=await db.Set<GrowthDelivery>().AsNoTracking().Where(x=>x.CustomerId==id&&x.Channel==GrowthChannel.Inbox&&x.EventKey==key)
            .Select(x=>new{x.State,x.CostRial,x.Attempts}).SingleOrDefaultAsync(ct);
        if(existing is not null)return Results.Ok(new {preview=true,existing.State,existing.CostRial,existing.Attempts,live=false});
        var hasConsent=await db.Set<ChannelConsent>().AsNoTracking().AnyAsync(x=>x.CustomerId==id&&x.Channel==GrowthChannel.Inbox&&x.RevokedUtc==null,ct);
        if(!hasConsent)return Results.Conflict(new {reason="NoConsent"});
        var template=await db.Set<GrowthMessageTemplate>().SingleOrDefaultAsync(t=>t.Channel==GrowthChannel.Inbox&&t.TemplateKey==LocalFailureTemplate&&t.Revision==1,ct);
        if(template is null){
            template=new GrowthMessageTemplate {Id=Guid.NewGuid(),Channel=GrowthChannel.Inbox,TemplateKey=LocalFailureTemplate,Revision=1,
                BodyTemplate="Synthetic provider failure only. Does not dispatch.",Published=false};
            db.Add(template);
        }
        var row=new GrowthDelivery {Id=Guid.NewGuid(),CustomerId=id,Channel=GrowthChannel.Inbox,TemplateId=template.Id,
            EventKey=key,State=GrowthDeliveryState.Failed,Attempts=1,DueUtc=TimeProvider.System.GetUtcNow(),CostRial=0};
        db.Add(row);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return Results.Ok(new {preview=true,row.State,row.Attempts,row.CostRial,live=false});
    }
}

