using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web.Api;

/// <summary>Anonymous read-only guidance for the local catalog. No model connection, reservations or payments.</summary>
public static class CatalogGuidanceV1
{
    public static void MapLocal(IEndpointRouteBuilder endpoints,TimeProvider clock)
    {
        // Bound simultaneous SQL work; never queue bodies here or grow a per-client dictionary.
        var capacity=new SemaphoreSlim(4,4);
        endpoints.MapPost("/api/v1/search/purchase-guidance",async Task<IResult>
            (HttpContext http,KafeDbContext db,CancellationToken ct)=>
        {
            http.Response.Headers.CacheControl="no-store";
            if(!Equals(http.Connection.RemoteIpAddress,IPAddress.Loopback) ||
                !string.Equals(http.Request.Host.Host,"127.0.0.1",StringComparison.Ordinal) || !IsFixture(db))
                return Error(403,"forbidden");
            if(http.Request.Query.Count!=0) return Error(400,"invalid_request");
            if(!capacity.Wait(0)){
                http.Response.Headers.RetryAfter="2";
                return Error(429,"busy_retry_later");
            }
            try
            {
                GuideInput? input;
                try { input=ReadInput(await RestaurantPrivateV1.ReadFields(http.Request,ct,maxBytes:1536)); }
                catch(Exception e) when(e is JsonException or InvalidOperationException or ArgumentException)
                { return Error(400,"invalid_request"); }
                if(input is null)return Error(400,"invalid_request");
                var result=await new RestaurantPurchaseGuide(db,clock)
                    .FindAsync(input.Phrase,input.City,input.Date,input.Start,input.Credit,ct);
                return Results.Ok(new {state=result.State switch
                {
                    PurchaseGuidanceState.Options=>"options",
                    PurchaseGuidanceState.NothingVerified=>"nothing_verified",
                    _=>"clarify"
                },result.NextStep,result.Offers});
            }
            catch(DbException) { return Error(503,"catalog_unavailable"); }
            finally { capacity.Release(); }
        });
    }

    private static GuideInput? ReadInput(Dictionary<string,JsonElement>? fields)
    {
        if(fields?.Count!=5 ||
            !fields.TryGetValue("phrase",out var p) || p.ValueKind!=JsonValueKind.String ||
            p.GetString() is not {Length:>0 and <=120} phrase ||
            !fields.TryGetValue("cityId",out var c) || c.ValueKind!=JsonValueKind.String ||
            !c.TryGetGuid(out var city) || city==Guid.Empty ||
            !fields.TryGetValue("localDate",out var d) || d.ValueKind!=JsonValueKind.String ||
            !DateOnly.TryParseExact(d.GetString(),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date) ||
            !fields.TryGetValue("startsUtc",out var s) || s.ValueKind!=JsonValueKind.String ||
            !s.TryGetDateTimeOffset(out var start) || start.Offset!=TimeSpan.Zero ||
            !fields.TryGetValue("preferredCreditRial",out var a) || a.ValueKind!=JsonValueKind.Number ||
            !a.TryGetInt64(out var credit) || credit is <1 or >1_000_000_000)
            return null;
        return new(phrase,city,date,start,credit);
    }
    private sealed record GuideInput(string Phrase,Guid City,DateOnly Date,DateTimeOffset Start,long Credit);

    private static bool IsFixture(KafeDbContext db)
    {
        if(!OperatingSystem.IsWindows() || !db.Database.IsSqlServer() ||
            db.Database.GetDbConnection() is not SqlConnection c) return false;
        var cfg=new SqlConnectionStringBuilder(c.ConnectionString);
        return cfg.IntegratedSecurity && cfg.AttachDBFilename.Length==0 &&
            string.Equals(cfg.DataSource,@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(cfg.InitialCatalog,@"\AKafe2_Demo_[a-f0-9]{12}\z",RegexOptions.CultureInvariant);
    }

    private static IResult Error(int status,string code)=>Results.Problem(statusCode:status,
        title:status switch{400=>"Check request fields.",403=>"Not available in this environment.",
            429=>"Try again shortly.",_=>"Catalog temporarily unavailable."},
        extensions:new Dictionary<string,object?>{{"code",code}});
}

