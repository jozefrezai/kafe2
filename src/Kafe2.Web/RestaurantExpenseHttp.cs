using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace Kafe2.Web.Api;

public static class RestaurantExpenseHttp
{
    public const string DataPath="/restaurant-expenses/data";
    public const string ReviewPath=DataPath+"/review";
    private const int BodyLimit=1024;
    private static readonly JsonSerializerOptions Wire=new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive=false, AllowDuplicateProperties=false,
        RespectRequiredConstructorParameters=true,MaxDepth=2
    };
    private sealed record ReviewInput(Guid Item,string Decision);
    private sealed record ExpenseInput(Guid RequestKey,Guid Category,Guid CostCenter,string LocalOccurrence,long Rial);

    public static void MapLocalRestaurantExpenses(this IEndpointRouteBuilder endpoints,Guid branch)
    {
        if(branch==Guid.Empty)throw new ArgumentException("Expected a server-selected restaurant.");
        endpoints.MapGet(DataPath,async (HttpContext http,OrganizationSessions sessions,
            KafeRestaurantWebDbContext db,TimeProvider clock,IHostEnvironment host,CancellationToken ct)=>
        {
            if(!Available(http,host))return Results.NotFound();
            var actor=await Authenticate(http,sessions,ct);
            if(actor is null)return Results.Unauthorized();
            var data=await new RestaurantExpenseWorkspaceReader(db,clock).ReadAsync(actor,branch,ct);
            if(data is null)return Results.NotFound();
            return Results.Json(new
            {
                data.CanRecord,data.Categories,data.CostCenters,
                recent=data.Recent.Select(r=>new {r.Source,r.Category,r.CostCenter,r.Status,r.ReviewItem,
                    localOccurrence=r.OccurredAt.ToString("yyyy-MM-dd'T'HH:mm:ss",CultureInfo.InvariantCulture),
                    signedRial=r.SignedRial.ToString(CultureInfo.InvariantCulture)})
            });
        });
        endpoints.MapPost(DataPath,async (HttpContext http,OrganizationSessions sessions,
            KafeRestaurantWebDbContext db,TimeProvider clock,IHostEnvironment host,CancellationToken ct)=>
        {
            if(!Available(http,host))return Results.NotFound();
            if(http.Request.Headers.Origin.Count!=1 || !string.Equals(http.Request.Headers.Origin[0],
                "https://"+http.Request.Host.Value,StringComparison.Ordinal))return Results.StatusCode(403);
            var actor=await Authenticate(http,sessions,ct);
            if(actor is null)return Results.Unauthorized();
            if(!http.Request.HasJsonContentType())return Results.StatusCode(415);
            if(http.Request.ContentLength>BodyLimit)return Results.StatusCode(413);
            var bytes=new byte[BodyLimit+1];
            var count=await http.Request.Body.ReadAtLeastAsync(bytes,bytes.Length,false,ct);
            if(count>BodyLimit)return Results.StatusCode(413);
            ExpenseInput? input;
            try{input=JsonSerializer.Deserialize<ExpenseInput>(bytes.AsSpan(0,count),Wire);}
            catch(JsonException){return Results.BadRequest();}
            if(input is null || !DateTime.TryParseExact(input.LocalOccurrence,"yyyy-MM-dd'T'HH:mm",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var when))return Results.BadRequest();
            return await new RestaurantManualExpenseWriter(db,clock).RecordAsync(actor,branch,
                new(input.RequestKey,input.Category,input.CostCenter,when,input.Rial),ct) switch
            {
                ManualExpenseResult.Recorded=>Results.Json(new{status="pending"},statusCode:201),
                ManualExpenseResult.Replayed=>Results.Json(new{status="already_recorded"}),
                ManualExpenseResult.Forbidden=>Results.NotFound(),
                ManualExpenseResult.Invalid=>Results.UnprocessableEntity(new{code="invalid_expense"}),
                ManualExpenseResult.NoOpenPeriod=>Results.Conflict(new{code="no_open_period"}),
                _=>Results.Conflict(new{code="request_conflict"})
            };
        });
        endpoints.MapPost(ReviewPath,async (HttpContext http,OrganizationSessions sessions,
            KafeRestaurantWebDbContext db,TimeProvider clock,IHostEnvironment host,CancellationToken ct)=>
        {
            if(!Available(http,host))return Results.NotFound();
            if(http.Request.Headers.Origin.Count!=1 || !string.Equals(http.Request.Headers.Origin[0],
                "https://"+http.Request.Host.Value,StringComparison.Ordinal))return Results.StatusCode(403);
            var actor=await Authenticate(http,sessions,ct);
            if(actor is null)return Results.Unauthorized();
            if(!http.Request.HasJsonContentType())return Results.StatusCode(415);
            if(http.Request.ContentLength>BodyLimit)return Results.StatusCode(413);
            var bytes=new byte[BodyLimit+1];
            var count=await http.Request.Body.ReadAtLeastAsync(bytes,bytes.Length,false,ct);
            if(count>BodyLimit)return Results.StatusCode(413);
            ReviewInput? input;
            try{input=JsonSerializer.Deserialize<ReviewInput>(bytes.AsSpan(0,count),Wire);}
            catch(JsonException){return Results.BadRequest();}
            if(input is not { Decision:"approve" or "reject" })return Results.BadRequest();
            return await new RestaurantManualExpenseReviewer(db,clock)
                .ReviewAsync(actor,branch,input.Item,input.Decision=="approve",ct) switch
            {
                ManualExpenseReview.Applied or ManualExpenseReview.Replayed=>Results.NoContent(),
                ManualExpenseReview.ClosedOrDecided=>Results.Conflict(),
                _=>Results.NotFound()
            };
        });
    }

    private static bool Available(HttpContext http,IHostEnvironment host)
    {
        http.Response.Headers.CacheControl="no-store";
        http.Response.Headers.XContentTypeOptions="nosniff";
        return host.IsEnvironment("Phase11PlanProof") && RestaurantPlanDraftHttp.IsPrivateRequest(http) &&
            http.Request.Query.Count==0;
    }

    private static Task<OrganizationSessionPrincipal?> Authenticate(HttpContext http,OrganizationSessions sessions,CancellationToken ct)=>
        sessions.AuthenticateAsync(http.Request.Cookies[RestaurantPlanDraftHttp.CookieName],ct);
}
