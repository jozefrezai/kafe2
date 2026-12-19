using System.Text.Json;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;

namespace Kafe2.Web.Api;

public static partial class RestaurantPrivateV1
{
    private static void MapOperationalModelDraftPreview(RouteGroupBuilder routes,object actorKey,
        Func<string,RestaurantModelPurpose> getPurpose)
    {
        static RestaurantModelProvider Provider(string name)=>name switch
        {
            "openai"=>RestaurantModelProvider.OpenAi,"gemini"=>RestaurantModelProvider.Gemini,
            "cloudflare-workers-ai"=>RestaurantModelProvider.CloudflareWorkersAi,"nvidia"=>RestaurantModelProvider.Nvidia,
            "openrouter"=>RestaurantModelProvider.OpenRouter,_=>0
        };
        bool Valid(HttpContext http,string branchId,string purpose,string provider,out Guid branch)=>
            Guid.TryParseExact(branchId,"D",out branch) && branch!=Guid.Empty && getPurpose(purpose)!=0 &&
            Provider(provider)!=0 && http.Request.Query.Count==0;
        var operational=routes.MapGroup("/operational/{provider}");
        operational.MapGet("",async (string branchId,string purpose,string provider,HttpContext http,
            KafeRestaurantWebDbContext db,TimeProvider clock,CancellationToken ct)=>
        {
            if(!Valid(http,branchId,purpose,provider,out var branch))return Error(400,"invalid_request");
            var value=await new OperationalModelDraftPreview(db,clock).ReadAsync(
                (OrganizationSessionPrincipal)http.Items[actorKey]!,branch,getPurpose(purpose),Provider(provider),ct);
            return value is null?Error(404,"not_found"):Results.Ok(new{value,state="live_unverified",liveEnabled=false});
        });
        operational.MapPut("",async (string branchId,string purpose,string provider,HttpContext http,
            KafeRestaurantWebDbContext db,TimeProvider clock,CancellationToken ct)=>
        {
            if(!Valid(http,branchId,purpose,provider,out var branch))return Error(400,"invalid_request");
            var fields=await ReadFields(http.Request,ct,maxBytes:1024);
            var expectedCount=Provider(provider)==RestaurantModelProvider.CloudflareWorkersAi?9:8;
            if(fields is null || fields.Count!=expectedCount ||
                !fields.TryGetValue("expectedRevision",out var e)||e.ValueKind!=JsonValueKind.Number||!e.TryGetInt32(out var expected)||
                !fields.TryGetValue("model",out var m)||m.ValueKind!=JsonValueKind.String||m.GetString() is not { } model||
                !fields.TryGetValue("promptRevisionId",out var v)||v.ValueKind!=JsonValueKind.String||!v.TryGetGuid(out var prompt)||
                !fields.TryGetValue("priority",out var p)||p.ValueKind!=JsonValueKind.Number||!p.TryGetByte(out var priority)||
                !Long("dailyUnits",out var units)||!Long("dailyRial",out var daily)||
                !Long("monthlyRial",out var monthly)||!Long("perCallRial",out var perCall))return Error(400,"invalid_request");
            string? account=null;
            if(expectedCount==9 && (!fields.TryGetValue("cloudflareAccount",out var a)||
                a.ValueKind!=JsonValueKind.String || (account=a.GetString()) is null))return Error(400,"invalid_request");
            var result=await new OperationalModelDraftPreview(db,clock).StageAsync((OrganizationSessionPrincipal)http.Items[actorKey]!,
                branch,getPurpose(purpose),Provider(provider),new(expected,model,prompt,priority,units,daily,monthly,perCall,account),ct);
            return result switch {
                SandboxRouteWrite.Saved=>Results.NoContent(),SandboxRouteWrite.Conflict=>Error(409,"conflict"),
                SandboxRouteWrite.Forbidden=>Error(404,"not_found"),_=>Error(422,"invalid_route_settings")
            };
            bool Long(string key,out long value)
            {
                value=0;
                return fields!.TryGetValue(key,out var item) && item.ValueKind==JsonValueKind.Number && item.TryGetInt64(out value);
            }
        });
        operational.MapPost("/rehearse",async (string branchId,string purpose,string provider,HttpContext http,
            KafeRestaurantWebDbContext db,TimeProvider clock,CancellationToken ct)=>
        {
            if(!Valid(http,branchId,purpose,provider,out var branch))return Error(400,"invalid_request");
            var f=await ReadFields(http.Request,ct,maxBytes:100);
            if(f?.Count!=1 || !f.TryGetValue("expectedRevision",out var r) || r.ValueKind!=JsonValueKind.Number ||
                !r.TryGetInt32(out var revision) || revision<1)return Error(400,"invalid_request");
            var result=await new OperationalModelDraftPreview(db,clock).RehearseAsync(
                (OrganizationSessionPrincipal)http.Items[actorKey]!,branch,getPurpose(purpose),Provider(provider),revision,ct);
            return result switch{
                OperationalRouteRehearsal.Compatible=>Results.Ok(new{rehearsal="compatible",state="live_unverified",liveEnabled=false}),
                OperationalRouteRehearsal.Conflict=>Error(409,"conflict"),
                OperationalRouteRehearsal.Incompatible=>Error(422,"rehearsal_incompatible"),
                _=>Error(404,"not_found")
            };
        });
    }
}
