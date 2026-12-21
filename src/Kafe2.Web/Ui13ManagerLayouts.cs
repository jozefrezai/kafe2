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
    private sealed record Item(string Key, bool Hidden, bool Compact);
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

    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        manager.MapMethods("/reports/layout", ["GET", "PUT", "DELETE"], async Task<IResult>
            (HttpContext http, OrganizationSessions sessions, KafeDbContext db, IDataProtectionProvider keys, CancellationToken ct) =>
        {
            var req = http.Request;
            var principal = await sessions.AuthenticateForPortalAsync(req.Cookies[cookie], OrganizationPortalRole.Manager, ct);
            if (principal is null) return Results.Unauthorized();
            if (req.QueryString.HasValue) return Results.BadRequest();
            var id = principal.UserId;
            var access = new BranchAccessReader(db);
            var branches = access.ScopedBranchIds(id, "Reports.Branch");
            var allowed = new List<string>();
            if (await branches.AnyAsync(ct)) allowed.AddRange(["activity", "marketers"]);
            if (await Ui13CustomerGrowthReport.GlobalGrant(db, id, ct)) allowed.Add("growth");
            if (await branches.Intersect(access.ScopedBranchIds(id, Ui13ManagerFinance.Permission)).AnyAsync(ct))
                allowed.Add("finance");
            if (allowed.Count == 0) return Results.StatusCode(403);

            var read = HttpMethods.IsGet(req.Method);
            Item[] items = [];
            if (HttpMethods.IsPut(req.Method))
            {
                if (!req.HasJsonContentType() || req.ContentLength is not (>= 1 and <= 1024))
                    return Results.BadRequest();
                try
                {
                    var bytes = new byte[checked((int)req.ContentLength.Value)];
                    await req.Body.ReadExactlyAsync(bytes, ct);
                    if (JsonSerializer.Deserialize<Input>(bytes, Json) is not { Version: 1, Items: { Length: >= 1 and <= 4 } } input)
                        return Results.BadRequest();
                    items = input.Items;
                    if (items.Any(x => x is null || x.Key is not ("activity" or "marketers" or "growth" or "finance")))
                        return Results.BadRequest();
                    if (items.Any(x => !allowed.Contains(x.Key))) return Results.StatusCode(403);
                    if (items.Length != allowed.Count || items.Select(x => x.Key).Distinct().Count() != items.Length)
                        return Results.BadRequest();
                }
                catch (JsonException) { return Results.BadRequest(); }
                catch (EndOfStreamException) { return Results.BadRequest(); }
            }
            else if (req.ContentLength > 0 || req.Headers.ContainsKey("Transfer-Encoding")) return Results.BadRequest();

            try
            {
                var row = await db.Database.SqlQuery<Row>($"""
                    SELECT FormatVersion,Items,Stamp FROM dbo.Ui13ManagerLayouts WHERE UserId={id}
                    """).SingleOrDefaultAsync(ct);
                if (row is { FormatVersion: not 1 }) return Results.Conflict();
                var protector = keys.CreateProtector("Ui13.ManagerLayout.v1", id.ToString("N"));
                var stamp = row is null ? "new" : Convert.ToHexString(row.Stamp);
                var revision = stamp + ":" + string.Join(",", allowed);
                if (read)
                {
                    var saved = row is null ? Array.Empty<Item>() : JsonSerializer.Deserialize<Item[]>(row.Items, Json) ?? [];
                    var current = saved.Where(x => x is not null && allowed.Contains(x.Key))
                        .Concat(allowed.Select(k => new Item(k, false, false))).DistinctBy(x => x.Key).ToArray();
                    http.Response.Headers.ETag = "\"" + protector.Protect(revision) + "\"";
                    return Results.Ok(new Input(1, current));
                }

                var tag = req.Headers.IfMatch.ToString();
                if (tag.Length is < 3 or > 1024 || tag[0] != '"' || tag[^1] != '"') return Results.StatusCode(428);
                try
                {
                    if (protector.Unprotect(tag[1..^1]) != revision) return Results.StatusCode(412);
                }
                catch (CryptographicException) { return Results.StatusCode(412); }

                // Keep a versioned empty row on reset to invalidate even pre-insert edits.
                var value = JsonSerializer.Serialize(items, Json);
                var count = row is null
                    ? await db.Database.ExecuteSqlInterpolatedAsync(
                        $"INSERT dbo.Ui13ManagerLayouts(UserId,FormatVersion,Items) VALUES({id},1,{value})", ct)
                    : await db.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE dbo.Ui13ManagerLayouts SET Items={value} WHERE UserId={id} AND Stamp={row.Stamp}", ct);
                return count == 1 ? Results.NoContent() : Results.StatusCode(412);
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627) { return Results.StatusCode(412); }
            catch (SqlException ex) when (ex.Number == 208) { return Results.StatusCode(503); }
            catch (JsonException) { return Results.Conflict(); }
        });
    }
}
