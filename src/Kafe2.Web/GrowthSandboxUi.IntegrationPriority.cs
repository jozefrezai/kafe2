using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;

internal static partial class GrowthSandboxUi
{
    private static readonly TimeProvider PriorityPreviewClock=new SandboxActionClock(new(2026,12,14,10,30,0,TimeSpan.Zero));
    internal sealed record PriorityInput(string? Action,string? Kind,bool? Backup=null,bool? Enable=null,int? Priority=null,
        int? Timeout=null,Guid? RequestId=null);

    internal static async Task<IResult> IntegrationPriority(KafeDbContext db,Guid actor,string role,Guid? city,Guid branch,
        PriorityInput input,IWebHostEnvironment host,CancellationToken ct)
    {
        if(!Enabled)return Results.NotFound();
        if(role!="Manager"||!await new BranchAccessReader(db).HasScopedPermissionAsync(actor,branch,"Integrations.Configure",ct))
            return Results.StatusCode(403);
        if(!Enum.TryParse<IntegrationKind>(input.Kind,false,out var kind)||SandboxIntegrationRanker.Primary(kind) is not {} primary)
            return Results.BadRequest();
        if(input.Action=="save")
        {
            if(input.Backup is not {} backup||input.Enable is not {} enable||input.RequestId is not {} requestId||
                input.Priority is not (>=0 and <=99)||input.Timeout is not (>=1 and <=45))return Results.BadRequest();
            IntegrationPublicOptions cfg=kind switch
            {
                IntegrationKind.Payment=>new(AmountUnit:GatewayMoneyUnit.Rial),
                IntegrationKind.Messaging=>new(Template:"preview-otp"),
                IntegrationKind.Map=>new(MapCenter:new(28.9234m,50.8357m)),
                _=>new(TravelMode:RouteMode.Walking)
            };
            var saved=await new IntegrationConfigurationWriter(db,PriorityPreviewClock).SaveAsync(actor,
                new(requestId,kind,primary+(backup?"-backup":""),true,city,null,input.Timeout.Value,enable,
                    Options:cfg,Priority:input.Priority.Value),ct);
            if(saved.Outcome is not (IntegrationRevisionOutcome.Changed or IntegrationRevisionOutcome.Replayed))
                return saved.Outcome==IntegrationRevisionOutcome.Forbidden?Results.StatusCode(403):
                    Results.Conflict(new{reason=saved.Outcome.ToString()});
        }
        else if(input.Action!="probe")return Results.BadRequest();
        var ranked=await new SandboxIntegrationRanker(db,PriorityPreviewClock).ReadAsync(kind,branch,ct);
        var mapExists=host.WebRootFileProvider.GetFileInfo("maps/bushehr-streets.json").Exists;
        bool Ready(RankedSandboxIntegration x)=> x.Enabled && (kind switch
        {
            IntegrationKind.Payment=>x.Options?.AmountUnit==GatewayMoneyUnit.Rial,
            IntegrationKind.Messaging=>x.Options?.Template=="preview-otp",
            IntegrationKind.Map=>x.Options?.MapCenter is { } location&&location.Latitude is >=-90 and <=90&&location.Longitude is >=-180 and <=180&&mapExists,
            _=>x.Options?.TravelMode==RouteMode.Walking&&mapExists
        });
        var rows=ranked.Select(x=>new{backup=x.Provider!=primary,x.Priority,x.Enabled,x.Revision,x.TimeoutSeconds,ready=Ready(x)}).ToArray();
        return Results.Ok(new{profiles=rows,chosen=rows.FirstOrDefault(x=>x.ready),live=false});
    }
}