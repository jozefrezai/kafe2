using System.Text.Json;
using System.Text.Json.Serialization;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace Kafe2.Web.Api;

public static class RestaurantManagerModelHttp
{
    public const string UsagePath="/manager-models/usage";
    public const string DraftPath="/manager-models/drafts/{provider}";
    private const int BodyLimit=8192;
    private static readonly JsonSerializerOptions Wire=new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive=false,
        AllowDuplicateProperties=false,
        RespectRequiredConstructorParameters=true,
        MaxDepth=2
    };

    public static void MapLocalRestaurantManagerModel(this IEndpointRouteBuilder endpoints,Guid branch)
    {
        if(branch==Guid.Empty)throw new ArgumentException("Expected a server-selected restaurant.");
        endpoints.MapGet(UsagePath,async (HttpContext http,OrganizationSessions sessions,
            KafeRestaurantWebDbContext db,TimeProvider clock,IHostEnvironment host,CancellationToken ct)=>
        {
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers.XContentTypeOptions="nosniff";
            if(!host.IsEnvironment("Phase11PlanProof") || !RestaurantPlanDraftHttp.IsPrivateRequest(http) ||
                http.Request.Query.Count!=0) return Results.NotFound();
            var actor=await sessions.AuthenticateAsync(http.Request.Cookies[RestaurantPlanDraftHttp.CookieName],ct);
            if(actor is null)return Results.Unauthorized();
            var report=await new RestaurantManagerModelUsageReader(db,clock)
                .ReadAsync(actor,branch,RestaurantModelPurpose.Discovery,ct);
            if(report is null)return Results.NotFound();
            return Results.Json(new{report.UtcDay,report.Usage,mode="synthetic_only",liveEnabled=false});
        });

        endpoints.MapGet(DraftPath,async (string provider,HttpContext http,OrganizationSessions sessions,
            KafeRestaurantWebDbContext db,TimeProvider clock,IHostEnvironment host,CancellationToken ct)=>
        {
            if(!Available(http,host,provider,out var selected))return Results.NotFound();
            var actor=await sessions.AuthenticateAsync(http.Request.Cookies[RestaurantPlanDraftHttp.CookieName],ct);
            if(actor is null)return Results.Unauthorized();
            var view=await new RestaurantManagerModelDraftWriter(db,clock).ReadAsync(actor,branch,selected,ct);
            return view is null?Results.NotFound():Results.Json(new{view.Locked,view.Draft,liveEnabled=false});
        });

        endpoints.MapPost(DraftPath,async (string provider,HttpContext http,OrganizationSessions sessions,
            KafeRestaurantWebDbContext db,TimeProvider clock,IHostEnvironment host,CancellationToken ct)=>
        {
            if(!Available(http,host,provider,out var selected))return Results.NotFound();
            if(http.Request.Headers.Origin.Count!=1 || !string.Equals(http.Request.Headers.Origin[0],
                "https://"+http.Request.Host.Value,StringComparison.Ordinal)) return Results.StatusCode(403);
            var actor=await sessions.AuthenticateAsync(http.Request.Cookies[RestaurantPlanDraftHttp.CookieName],ct);
            if(actor is null)return Results.Unauthorized();
            if(!http.Request.HasJsonContentType())return Results.StatusCode(415);
            if(http.Request.ContentLength>BodyLimit)return Results.StatusCode(413);
            var body=new byte[BodyLimit+1];
            var count=await http.Request.Body.ReadAtLeastAsync(body,body.Length,false,ct);
            if(count>BodyLimit)return Results.StatusCode(413);
            RestaurantManagerDraftInput? input;
            try{input=JsonSerializer.Deserialize<RestaurantManagerDraftInput>(body.AsSpan(0,count),Wire);}
            catch(JsonException){return Results.BadRequest();}
            if(input is null)return Results.BadRequest();
            return await new RestaurantManagerModelDraftWriter(db,clock).SaveAsync(actor,branch,selected,input,ct) switch
            {
                SandboxRouteWrite.Saved=>Results.NoContent(),
                SandboxRouteWrite.Conflict=>Results.Conflict(),
                SandboxRouteWrite.Invalid=>Results.UnprocessableEntity(),
                _=>Results.NotFound()
            };
        });
    }

    private static bool Available(HttpContext http,IHostEnvironment host,string provider,out RestaurantModelProvider selected)
    {
        http.Response.Headers.CacheControl="no-store";
        http.Response.Headers.XContentTypeOptions="nosniff";
        selected=provider switch
        {
            "openai"=>RestaurantModelProvider.OpenAi,"gemini"=>RestaurantModelProvider.Gemini,
            "cloudflare-workers-ai"=>RestaurantModelProvider.CloudflareWorkersAi,"nvidia"=>RestaurantModelProvider.Nvidia,
            "openrouter"=>RestaurantModelProvider.OpenRouter,_=>0
        };
        return selected!=0 && host.IsEnvironment("Phase11PlanProof") &&
            RestaurantPlanDraftHttp.IsPrivateRequest(http) && http.Request.Query.Count==0;
    }
}
