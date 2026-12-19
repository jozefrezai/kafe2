using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.RateLimiting;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;

namespace Kafe2.Web.Api;

public static partial class RestaurantPrivateV1
{
    // Private V3LocalProbe only; no secrets, external provider selection or valid production transport.
    private static void MapRestaurantModelSettings(WebApplication app)
    {
        var actorKey=new object();
        var limits=PartitionedRateLimiter.Create<Guid,Guid>(owner=>
            RateLimitPartition.GetFixedWindowLimiter(owner,_=>new FixedWindowRateLimiterOptions
            {
                PermitLimit=20,Window=TimeSpan.FromMinutes(1),QueueLimit=0,AutoReplenishment=true
            }));
        app.Lifetime.ApplicationStopped.Register(limits.Dispose);
        var routes=app.MapGroup("/api/v1/owner/restaurant-branches/{branchId}/model-settings/{purpose}");
        routes.AddEndpointFilter(async (call,next)=>
        {
            var http=call.HttpContext;
            http.Response.Headers.CacheControl="no-store";
            if(!Equals(http.Connection.RemoteIpAddress,IPAddress.Loopback) ||
               !string.Equals(http.Request.Host.Host,"127.0.0.1",StringComparison.Ordinal))
                return Error(403,"forbidden");
            var headers=http.Request.Headers.Authorization;
            if(headers.Count!=1 || !AuthenticationHeaderValue.TryParse(headers[0],out var header) ||
                !string.Equals(header.Scheme,"Bearer",StringComparison.OrdinalIgnoreCase) ||
                await http.RequestServices.GetRequiredService<OrganizationSessions>()
                    .AuthenticateAsync(header.Parameter,http.RequestAborted) is not { } actor)
            {
                http.Response.Headers.WWWAuthenticate="Bearer";
                return Error(401,"unauthenticated");
            }
            using var permit=limits.AttemptAcquire(actor.UserId);
            if(!permit.IsAcquired) return Error(429,"model_settings_rate_limited");
            http.Items[actorKey]=actor;
            return await next(call);
        });
        static RestaurantModelPurpose Purpose(string name)=>name switch
        {
            "discovery"=>RestaurantModelPurpose.Discovery,
            "support"=>RestaurantModelPurpose.Support,
            "owner-draft"=>RestaurantModelPurpose.OwnerDraft,
            _=>0
        };
        MapOperationalModelDraftPreview(routes,actorKey,Purpose);
        routes.MapGet("",async (string branchId,string purpose,HttpContext http,
            KafeRestaurantWebDbContext db,TimeProvider clock,CancellationToken ct)=>
        {
            if(http.Request.Query.Count!=0 || !Guid.TryParseExact(branchId,"D",out var branch)||branch==Guid.Empty||
               Purpose(purpose) is 0) return Error(400,"invalid_request");
            var value=await new SandboxRestaurantRouteSettings(db,clock)
                .ReadAsync((OrganizationSessionPrincipal)http.Items[actorKey]!,branch,Purpose(purpose),ct);
            return value is null?Error(404,"not_found"):Results.Ok(new
            {
                value.Revision,value.Model,value.Priority,value.DailyUnits,value.PromptRevisionId,mode="synthetic_only"
            });
        });
        routes.MapGet("/providers",async (string branchId,string purpose,HttpContext http,
            KafeRestaurantWebDbContext db,TimeProvider clock,CancellationToken ct)=>
        {
            if(http.Request.Query.Count!=0 || !Guid.TryParseExact(branchId,"D",out var branch)||branch==Guid.Empty||
               Purpose(purpose) is 0) return Error(400,"invalid_request");
            var value=await new SandboxRestaurantRouteSettings(db,clock)
                .ReadAsync((OrganizationSessionPrincipal)http.Items[actorKey]!,branch,Purpose(purpose),ct);
            if(value is null) return Error(404,"not_found");
            var providers=new[] {"openai","gemini","cloudflare-workers-ai","nvidia","openrouter","ollama"}
                .Select(code=>new
                {
                    code,
                    state=code=="ollama"?"synthetic_only":"live_unverified",
                    liveEnabled=false
                });
            return Results.Ok(new { mode="synthetic_only",providers });
        });
        routes.MapPut("",async (string branchId,string purpose,HttpContext http,
            KafeRestaurantWebDbContext db,TimeProvider clock,CancellationToken ct)=>
        {
            if(http.Request.Query.Count!=0 || !Guid.TryParseExact(branchId,"D",out var branch)||branch==Guid.Empty||
               Purpose(purpose) is 0) return Error(400,"invalid_request");
            var fields=await ReadFields(http.Request,ct,maxBytes:768);
            if(fields?.Count!=5 ||
               !fields.TryGetValue("expectedRevision",out var e) || e.ValueKind!=JsonValueKind.Number ||
                   !e.TryGetInt32(out var expected) || expected<0 ||
               !fields.TryGetValue("model",out var m) || m.ValueKind!=JsonValueKind.String ||
                   m.GetString() is not {Length:>=1 and <=100} model ||
               !fields.TryGetValue("priority",out var p) || p.ValueKind!=JsonValueKind.Number ||
                   !p.TryGetByte(out var priority) || priority>99 ||
               !fields.TryGetValue("dailyUnits",out var u) || u.ValueKind!=JsonValueKind.Number ||
                   !u.TryGetInt64(out var units) || units is <1 or >1_000_000_000 ||
               !fields.TryGetValue("promptRevisionId",out var r) || r.ValueKind!=JsonValueKind.String ||
                   !r.TryGetGuid(out var revision) || revision==Guid.Empty)
                return Error(400,"invalid_request");
            var draft=new RestaurantModelRouteDraft(branch,Purpose(purpose),RestaurantModelProvider.LocalOllama,
                model,revision,null,null,priority,units,0,0,0);
            var outcome=await new SandboxRestaurantRouteSettings(db,clock)
                .SaveAsync((OrganizationSessionPrincipal)http.Items[actorKey]!,expected,draft,ct);
            return outcome switch {
                SandboxRouteWrite.Saved=>Results.NoContent(),
                SandboxRouteWrite.Conflict=>Error(409,"conflict"),
                SandboxRouteWrite.Forbidden=>Error(404,"not_found"),
                _=>Error(422,"invalid_request")
            };
        });
    }
}
