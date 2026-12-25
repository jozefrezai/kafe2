using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

internal static class Ui13ManagerLayouts
{
    private sealed record Row(int FormatVersion, string Items, byte[] Stamp);
    internal sealed record Item(string Key, bool Hidden, bool Compact);
    private sealed record Input(int Version, Item[] Items);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };

    private const int MaximumItems=4;
    private static bool KnownKey(string? key)=>key is "activity" or "marketers" or "growth" or "finance";
    private static bool ValidAllowed(string[] allowed)=>allowed is {Length:>=1 and <=MaximumItems}&&
        allowed.All(KnownKey)&&allowed.Distinct(StringComparer.Ordinal).Count()==allowed.Length;
    private static bool ValidItems(Item[]? items)=>items is {Length:<=MaximumItems}&&
        items.All(i=>i is not null&&KnownKey(i.Key))&&items.Select(i=>i.Key).Distinct(StringComparer.Ordinal).Count()==items.Length;

    // Persisted rows contain only this account's known personal widget preferences. An unavailable
    // widget is not removed or exposed merely because its current data grant is absent.
    internal static Item[]? ReadStored(string? value)
    {
        if(value is not {Length:>=2 and <=1024})return null;
        try{return JsonSerializer.Deserialize<Item[]>(value,Json) is {} items&&ValidItems(items)?items:null;}
        catch(JsonException){return null;}
    }
    internal static Item[]? CurrentItems(Item[] saved,string[] allowed)
    {
        if(!ValidItems(saved)||!ValidAllowed(allowed))return null;
        return saved.Where(i=>allowed.Contains(i.Key,StringComparer.Ordinal))
            .Concat(allowed.Where(k=>!saved.Any(i=>i.Key==k)).Select(k=>new Item(k,false,false))).ToArray();
    }
    internal static Item[]? MergeItems(Item[] saved,string[] allowed,Item[] submitted,bool reset)
    {
        if(!ValidItems(saved)||!ValidAllowed(allowed)||!ValidItems(submitted)||reset&&submitted.Length!=0)return null;
        var requested=reset?allowed.Select(k=>new Item(k,false,false)).ToArray():submitted;
        if(requested.Length!=allowed.Length||requested.Any(i=>!allowed.Contains(i.Key,StringComparer.Ordinal)))return null;
        // Rewrite only visible slots in requested order. Previously inaccessible settings and
        // their relative order stay intact; newly authorized/missing items append after stored slots.
        var merged=new List<Item>(MaximumItems);int index=0;
        foreach(var old in saved)merged.Add(allowed.Contains(old.Key,StringComparer.Ordinal)?requested[index++]:old);
        while(index<requested.Length)merged.Add(requested[index++]);
        var result=merged.ToArray();
        return ValidItems(result)?result:null;
    }
    internal static string? Revision(byte[]? stamp,bool newRow,string[] allowed)
    {
        if(!ValidAllowed(allowed)||(newRow?stamp is not null:stamp is not {Length:8}))return null;
        return (newRow?"new":Convert.ToHexString(stamp!))+":"+string.Join(",",allowed);
    }
    internal static IResult? CheckRevision(IDataProtector protector,string tag,string revision)
    {
        if(tag.Length is <3 or >1024||tag[0]!='\"'||tag[^1]!='\"')return Results.StatusCode(428);
        try{return protector.Unprotect(tag[1..^1])==revision?null:Results.StatusCode(412);}
        catch(CryptographicException){return Results.StatusCode(412);}
    }

    // Personal layout only; exact reports grants determine available widget keys.
    // These are not a role-wide chart policy and do not authorize actual report data.
    internal static IQueryable<Guid> BranchWidgetScope(KafeDbContext db,Guid id) =>
        Ui13ManagerReports.Scope(db,id,"Reports.Branch");
    internal static IQueryable<Guid> FinanceWidgetScope(KafeDbContext db,Guid id) =>
        BranchWidgetScope(db,id).Intersect(Ui13ManagerReports.Scope(db,id,Ui13ManagerFinance.Permission));
    internal static async Task<string[]> AllowedWidgetsAsync(KafeDbContext db,Guid id,CancellationToken ct)
    {
        if(id==Guid.Empty)return [];
        var allowed=new List<string>();
        if(await BranchWidgetScope(db,id).AnyAsync(ct))allowed.AddRange(["activity","marketers"]);
        if(await Ui13CustomerGrowthReport.GlobalGrant(db,id,ct))allowed.Add("growth");
        if(await FinanceWidgetScope(db,id).AnyAsync(ct))allowed.Add("finance");
        return allowed.ToArray();
    }
    internal static bool Fresh(OrganizationSessionPrincipal? principal,TimeProvider clock)=>
        principal is not null&&principal.UserId!=Guid.Empty&&principal.ExpiresUtc>clock.GetUtcNow();
    internal static async Task<IResult?> RecheckAsync(OrganizationSessionPrincipal principal,
        OrganizationSessionPrincipal? current,string[] original,bool read,TimeProvider clock,
        Func<Guid,CancellationToken,Task<string[]>> allowed,CancellationToken ct)
    {
        if(!Fresh(principal,clock)||!Fresh(current,clock)||current!.UserId!=principal.UserId||
            current.ExpiresUtc!=principal.ExpiresUtc)return Results.Unauthorized();
        var latest=await allowed(current.UserId,ct);
        if(!Fresh(current,clock))return Results.Unauthorized();
        if(latest.Length==0)return Results.StatusCode(403);
        if(!original.SequenceEqual(latest,StringComparer.Ordinal))return Results.StatusCode(read?403:412);
        return null;
    }
    private static bool CanBegin(KafeDbContext db)=>
        db.Database.IsSqlServer()&&System.Transactions.Transaction.Current is null&&db.Database.CurrentTransaction is null&&
        !db.Database.CreateExecutionStrategy().RetriesOnFailure&&db.Database.GetDbConnection().State==ConnectionState.Closed&&
        !db.ChangeTracker.Entries().Any();

    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        manager.MapMethods("/reports/layout", ["GET", "PUT", "DELETE"], async Task<IResult>
            (HttpContext http, OrganizationSessions sessions, KafeDbContext db, IDataProtectionProvider keys,
                TimeProvider clock,CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl="private, no-store";
            var req=http.Request;
            var read=HttpMethods.IsGet(req.Method);
            if(!req.IsHttps)return PortalAvailability.Unavailable();
            var origin=req.Headers.Origin;
            if((!read||origin.Count!=0)&&(origin.Count!=1||!string.Equals(origin[0],$"https://{req.Host.Value}",StringComparison.Ordinal)))
                return Results.StatusCode(403);
            var bearer=req.Cookies[cookie];
            if(!OrganizationSessions.IsPortalBearer(bearer, OrganizationPortalRole.Manager))return Results.Unauthorized();

            try
            {
                if(!CanBegin(db))return PortalAvailability.Unavailable();
                IResult readResult;
                string readTag;
                DateTimeOffset expires;
                await using(var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct))
                {
                    var principal=await sessions.AuthenticateForPortalAsync(bearer,OrganizationPortalRole.Manager,ct);
                    if(!Fresh(principal,clock))return Results.Unauthorized();
                    if(req.QueryString.HasValue)return Results.BadRequest();
                    var id=principal!.UserId;
                    var allowed=await AllowedWidgetsAsync(db,id,ct);
                    if(!Fresh(principal,clock))return Results.Unauthorized();
                    if(allowed.Length==0)return Results.StatusCode(403);
                    Item[] items=[];
                    if(HttpMethods.IsPut(req.Method))
                    {
                        if(!req.HasJsonContentType()||req.ContentLength is not (>=1 and <=1024))return Results.BadRequest();
                        try
                        {
                            var bytes=new byte[checked((int)req.ContentLength.Value)];
                            // Bound the client body wait while the auth/scope transaction is held.
                            using var bodyBudget=CancellationTokenSource.CreateLinkedTokenSource(ct);
                            bodyBudget.CancelAfter(TimeSpan.FromSeconds(3));
                            try{await req.Body.ReadExactlyAsync(bytes,bodyBudget.Token);}
                            catch(OperationCanceledException) when(!ct.IsCancellationRequested){return Results.BadRequest();}
                            if(JsonSerializer.Deserialize<Input>(bytes,Json)is not {Version:1,Items:{Length:>=1 and <=4}} input)
                                return Results.BadRequest();
                            items=input.Items;
                            if(items.Any(x=>x is null||x.Key is not ("activity" or "marketers" or "growth" or "finance")))return Results.BadRequest();
                            if(items.Any(x=>!allowed.Contains(x.Key,StringComparer.Ordinal)))return Results.StatusCode(403);
                            if(items.Length!=allowed.Length||items.Select(x=>x.Key).Distinct(StringComparer.Ordinal).Count()!=items.Length)
                                return Results.BadRequest();
                        }
                        catch(JsonException){return Results.BadRequest();}
                        catch(EndOfStreamException){return Results.BadRequest();}
                    }
                    else if(req.ContentLength>0||req.Headers.ContainsKey("Transfer-Encoding"))return Results.BadRequest();
                    if(!Fresh(principal,clock))return Results.Unauthorized();

                    var row=await db.Database.SqlQuery<Row>($"""
                        SELECT FormatVersion,Items,Stamp FROM dbo.Ui13ManagerLayouts WHERE UserId={id}
                        """).SingleOrDefaultAsync(ct);
                    if(!Fresh(principal,clock))return Results.Unauthorized();
                    if(row is {FormatVersion:not 1})return Results.Conflict();
                    var saved=row is null?Array.Empty<Item>():ReadStored(row.Items);
                    var revision=Revision(row?.Stamp,row is null,allowed);
                    if(saved is null||revision is null)return Results.Conflict();
                    var protector=keys.CreateProtector("Ui13.ManagerLayout.v1",id.ToString("N"));
                    async Task<IResult?> Fence() => await RecheckAsync(principal,
                        await sessions.AuthenticateForPortalAsync(bearer,OrganizationPortalRole.Manager,ct),
                        allowed,read,(TimeProvider)clock,(user,stop)=>AllowedWidgetsAsync(db,user,stop),ct);

                    if(read)
                    {
                        var current=CurrentItems(saved,allowed);
                        if(current is null)return Results.Conflict();
                        var denied=await Fence();
                        if(denied is not null)return denied;
                        if(!Fresh(principal,clock))return Results.Unauthorized();
                        readTag="\""+protector.Protect(revision)+"\"";
                        readResult=Results.Ok(new Input(1,current));
                        expires=principal.ExpiresUtc;
                        await tx.RollbackAsync(ct); // read-only response; release without committing
                    }
                    else
                    {
                        var stale=CheckRevision(protector,req.Headers.IfMatch.ToString(),revision);
                        if(stale is not null)return stale;
                        var merged=MergeItems(saved,allowed,items,HttpMethods.IsDelete(req.Method));
                        if(merged is null)return Results.Conflict();

                        var denied=await Fence();
                        if(denied is not null)return denied;
                        if(!Fresh(principal,clock))return Results.Unauthorized();
                        // Reset only currently accessible widgets; own inaccessible preferences remain private.
                        // Always keep a versioned row, including reset, to invalidate pre-insert edits.
                        var value=JsonSerializer.Serialize(merged,Json);
                        var count=row is null
                            ? await db.Database.ExecuteSqlInterpolatedAsync(
                                $"INSERT dbo.Ui13ManagerLayouts(UserId,FormatVersion,Items) VALUES({id},1,{value})",ct)
                            : await db.Database.ExecuteSqlInterpolatedAsync(
                                $"UPDATE dbo.Ui13ManagerLayouts SET Items={value} WHERE UserId={id} AND Stamp={row.Stamp}",ct);
                        if(count!=1)return Results.StatusCode(412);
                        denied=await Fence();
                        if(denied is not null)return denied;
                        if(!Fresh(principal,clock))return Results.Unauthorized();
                        await tx.CommitAsync(ct);
                        return Results.NoContent(); // never claim denial after a committed edit
                    }
                }
                if(expires<=clock.GetUtcNow())return Results.Unauthorized();
                // Only a successful current read can send its protected ETag.
                http.Response.Headers.ETag=readTag;
                return readResult;
            }
            catch(SqlException ex) when(ex.Number is 2601 or 2627 or 1205){return Results.StatusCode(412);}
            catch(SqlException ex) when(ex.Number==208){return Results.StatusCode(503);}
            catch(DbException){return PortalAvailability.Unavailable();}
            catch(InvalidOperationException){return PortalAvailability.Unavailable();}
            catch(JsonException){return Results.Conflict();}
        });
    }
}
