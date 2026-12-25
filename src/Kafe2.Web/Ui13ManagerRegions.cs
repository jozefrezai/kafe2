using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

internal static class Ui13ManagerRegions
{
    private const string Permission = "Regions.Configure";
    private const string Exact = "Latin1_General_100_BIN2";
    private const string CreateHeader = "X-Kafe2-City-Create";
    private const string OfflineBushehrCityIdKey = "NeighborhoodOfflineMap:BushehrCityId";
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record CityRequest(string? Name);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record RenameRequest(string? ExpectedName, string? Name);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record NeighborhoodRequest(string? Name, string? Slug, decimal? Latitude, decimal? Longitude);
    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        manager.MapGet("/regions", async (HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            if (!http.Request.Cookies.TryGetValue(cookie, out var token) || !TokenShape(token)) return Results.Unauthorized();

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var actor = await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct);
            if (!Fresh(actor, time)) return Results.Unauthorized();

            var grants = RegionScopes(db, actor!.UserId)
                .Where(id => id == null || db.Cities.Any(c => c.Id == id));
            var hasGrant = await grants.AnyAsync(ct);
            if (!Fresh(actor, time)) return Results.Unauthorized();
            if (!hasGrant) return Results.StatusCode(403);
            var global = await grants.AnyAsync(id => id == null, ct);
            if (!Fresh(actor, time)) return Results.Unauthorized();

            async Task<IResult> Finish(IResult result)
            {
                var current = await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct);
                var denied = await ReadFence(actor, current, async _ => await grants.AnyAsync(ct) &&
                    global == await grants.AnyAsync(id => id == null, ct), time);
                if (denied is not null) return denied;
                if (!Fresh(actor, time)) return Results.Unauthorized();
                await tx.CommitAsync(ct);
                if (!Fresh(actor, time)) return Results.Unauthorized();
                if (global) http.Response.Headers[CreateHeader] = "1";
                return result;
            }

            if (http.Request.Query.ContainsKey("access"))
                return await Finish(Results.NoContent());

            if (http.Request.Query.ContainsKey("directory"))
            {
                var directory = await db.Cities.AsNoTracking()
                    .Where(c => c.Name != "بوشهر نمونه" && grants.Any(id => id == null || id == c.Id))
                    .OrderBy(c => c.Name).ThenBy(c => c.Id)
                    .Select(c => new { c.Id, c.Name }).ToArrayAsync(ct);
                return await Finish(Results.Ok(new { cities = directory }));
            }

            if (http.Request.Query.ContainsKey("edit"))
            {
                if (!global) return Results.StatusCode(403);
                var editable = await db.Cities.AsNoTracking().Where(c => c.Name != "بوشهر نمونه")
                    .OrderBy(c => c.Name).ThenBy(c => c.Id)
                    .Select(c => new { c.Id, c.Name }).ToArrayAsync(ct);
                return await Finish(Results.Ok(new { cities = editable }));
            }
            var cities = await db.Cities.AsNoTracking()
                .Where(c => grants.Any(id => id == null || id == c.Id))
                .OrderBy(c => c.Name).ThenBy(c => c.Id)
                .Select(c => c.Name).ToArrayAsync(ct);
            return await Finish(Results.Ok(new { cities }));
        });

        manager.MapGet("/regions/cities/{id:guid}/neighborhoods", async (Guid id, HttpContext http,
            OrganizationSessions sessions, KafeDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            if (!http.Request.Cookies.TryGetValue(cookie, out var token) || !TokenShape(token)) return Results.Unauthorized();

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct) is not { } actor || !Fresh(actor, time))
                return Results.Unauthorized();
            var allowed = await RegionScopes(db, actor.UserId).AnyAsync(scope => scope == null || scope == id, ct);
            if (!Fresh(actor, time)) return Results.Unauthorized();
            if (!allowed) return Results.StatusCode(403);
            var cityName = await db.Cities.AsNoTracking().Where(c => c.Id == id && c.Name != "بوشهر نمونه")
                .Select(c => c.Name).SingleOrDefaultAsync(ct);
            if (cityName is null) return Results.NotFound();

            // Existing installations without this key keep the explicitly labeled legacy name check.
            // A present but invalid value is not a request to fall back, and the discovery city is unrelated.
            var configuredMapCity = http.RequestServices.GetRequiredService<IConfiguration>()[OfflineBushehrCityIdKey];
            var offlineMapMode = configuredMapCity is null
                ? (string.Equals(cityName.Trim(), "بوشهر", StringComparison.Ordinal) ? "legacyName" : "manual")
                : (Guid.TryParseExact(configuredMapCity, "D", out var mapCityId) && mapCityId != Guid.Empty &&
                    string.Equals(configuredMapCity, mapCityId.ToString("D"), StringComparison.OrdinalIgnoreCase) && mapCityId == id
                    ? "configuredCity" : "manual");

            try
            {
                // Older installations can lack the additive V2 directory. Reading never installs it.
                var hasDirectory = await db.Database.SqlQueryRaw<int>("""
                    SELECT CASE WHEN OBJECT_ID(N'v2.LocalAreas', N'U') IS NOT NULL
                      AND COL_LENGTH(N'v2.LocalAreas', N'Id') = 16
                      AND COL_LENGTH(N'v2.LocalAreas', N'CityId') = 16
                      AND COL_LENGTH(N'v2.LocalAreas', N'Kind') = 4
                      AND COL_LENGTH(N'v2.LocalAreas', N'Name') = 200
                      AND COL_LENGTH(N'v2.LocalAreas', N'Enabled') = 1
                      THEN 1 ELSE 0 END AS [Value]
                    """).ToListAsync(ct);
                if (hasDirectory is not [1]) return PortalAvailability.Unavailable();

                // One optional after=<last returned neighborhood GUID>. GET retries are safe.
                // Live keyset: inserts before the anchor appear on restart, later ones may
                // appear on following pages. No cross-request snapshot or rename guarantee.
                Guid? after = null;
                if (http.Request.Query.Count != 0)
                {
                    if (http.Request.Query.Count != 1 ||
                        !http.Request.Query.TryGetValue("after", out var values) ||
                        values.Count != 1 || values[0] is not { Length: 36 } text ||
                        !Guid.TryParseExact(text, "D", out var parsed) || parsed == Guid.Empty)
                        return Results.BadRequest();
                    after = parsed;
                }
                var kind = (int)LocalAreaKind.Neighborhood;
                if (after is Guid anchor)
                {
                    var exists = await db.Database.SqlQuery<int>($"""
                        SELECT 1 AS [Value] FROM v2.LocalAreas
                        WHERE CityId = {id} AND Kind = {kind} AND Id = {anchor}
                        """).AnyAsync(ct);
                    if (!exists) return Results.BadRequest();
                }
                // Compare both keys in SQL Server using the column's collation and GUID order.
                var rows = after is Guid cursor
                    ? await db.Database.SqlQuery<NeighborhoodRow>($"""
                        SELECT TOP (101) n.Id, n.Name, n.Enabled FROM v2.LocalAreas AS n
                        JOIN v2.LocalAreas AS a ON a.CityId = n.CityId AND a.Kind = n.Kind AND a.Id = {cursor}
                        WHERE n.CityId = {id} AND n.Kind = {kind}
                          AND (n.Name > a.Name OR (n.Name = a.Name AND n.Id > a.Id))
                        ORDER BY n.Name, n.Id
                        """).ToListAsync(ct)
                    : await db.Database.SqlQuery<NeighborhoodRow>($"""
                        SELECT TOP (101) Id, Name, Enabled FROM v2.LocalAreas
                        WHERE CityId = {id} AND Kind = {kind}
                        ORDER BY Name, Id
                        """).ToListAsync(ct);
                var current = await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct);
                var denied = await ReadFence(actor, current, uid => RegionScopes(db, uid)
                    .AnyAsync(scope => scope == null || scope == id, ct), time);
                if (denied is not null) return denied;
                if (!Fresh(actor, time)) return Results.Unauthorized();
                await tx.CommitAsync(ct);
                if (!Fresh(actor, time)) return Results.Unauthorized();
                return Results.Ok(new { neighborhoods = rows.Take(100).ToArray(), truncated = rows.Count > 100,
                    nextAfter = rows.Count > 100 ? rows[99].Id.ToString("D") : null, offlineMapMode });
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208 or 229)
            {
                return PortalAvailability.Unavailable();
            }
        });
        manager.MapPost("/regions/cities/{id:guid}/neighborhoods", async (Guid id, NeighborhoodRequest input, HttpContext http,
            OrganizationSessions sessions, KafeDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            if (!string.Equals(http.Request.Headers.Origin.ToString(), $"https://{http.Request.Host.Value}", StringComparison.Ordinal))
                return Results.StatusCode(403);
            if (!http.Request.Cookies.TryGetValue(cookie, out var token) || !TokenShape(token)) return Results.Unauthorized();

            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                if (await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct) is not { } actor || !Fresh(actor, time))
                    return Results.Unauthorized();
                var allowed = await RegionScopes(db, actor.UserId).AnyAsync(scope => scope == null || scope == id, ct);
                if (!Fresh(actor, time)) return Results.Unauthorized();
                if (!allowed) return Results.StatusCode(403);
                if (!await db.Cities.AnyAsync(c => c.Id == id && c.Name != "بوشهر نمونه", ct))
                    return Results.NotFound();
                if (Normalize(input.Name) is not { } name || NormalizeAreaSlug(input.Slug) is not { } slug ||
                    input.Latitude is not (>= -90 and <= 90) || input.Longitude is not (>= -180 and <= 180))
                    return Results.BadRequest();

                var supported = await db.Database.SqlQueryRaw<int>("""
                    SELECT CASE WHEN OBJECT_ID(N'v2.LocalAreas', N'U') IS NOT NULL AND EXISTS (
                        SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'v2.LocalAreas', N'U')
                        AND name = N'IX_LocalAreas_CityId_Slug' AND is_unique = 1 AND is_disabled = 0 AND has_filter = 0
                    ) THEN 1 ELSE 0 END AS [Value]
                    """).ToListAsync(ct);
                if (supported is not [1]) return PortalAvailability.Unavailable();

                var key = "kafe2:growth:area:" + id.ToString("N") + ":" + slug;
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DECLARE @result int;
                    EXEC @result=sys.sp_getapplock @Resource={key},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=3000;
                    IF @result<0 THROW 51494,'Area lock unavailable',1;
                    """, ct);

                var lat = decimal.Round(input.Latitude.Value, 6);
                var lon = decimal.Round(input.Longitude.Value, 6);
                var kind = (int)LocalAreaKind.Neighborhood;
                var geo = JsonSerializer.Serialize(new { type = "Point", coordinates = new[] { lon, lat } });
                var previous = await db.Database.SqlQuery<PriorArea>($"""
                    SELECT Id, Name, Kind, Enabled, BoundaryGeoJson FROM v2.LocalAreas
                    WHERE CityId = {id} AND Slug = {slug}
                    """).ToListAsync(ct);
                if (!Fresh(actor, time)) return Results.Unauthorized();
                if (previous.Count > 0)
                    return previous is [var prior] && prior.Kind == kind && prior.Enabled &&
                        string.Equals(prior.Name, name, StringComparison.Ordinal) &&
                        MatchesPoint(prior.BoundaryGeoJson, lon, lat) ? Results.NoContent() : Results.Conflict();

                var neighborhoodId = Guid.NewGuid();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT v2.LocalAreas(Id, CityId, ParentId, Kind, Name, Slug, BoundaryGeoJson, Enabled)
                    VALUES ({neighborhoodId}, {id}, NULL, {kind}, {name}, {slug}, {geo}, 1)
                    """, ct);
                db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor.UserId, CorrelationId = Guid.NewGuid(),
                    TargetKind = "LocalArea", TargetId = neighborhoodId, Action = "NeighborhoodCreated", RecordedUtc = time.GetUtcNow() });
                await db.SaveChangesAsync(ct);
                if (!Fresh(actor, time)) return Results.Unauthorized();
                await tx.CommitAsync(ct);
                return Results.NoContent();
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208 or 229)
            {
                return PortalAvailability.Unavailable();
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 1205 or 2601 or 2627 or 51494)
            {
                return Results.Conflict();
            }
        });
        manager.MapPost("/regions/cities", async (CityRequest input, HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            if (!string.Equals(http.Request.Headers.Origin.ToString(), $"https://{http.Request.Host.Value}", StringComparison.Ordinal))
                return Results.StatusCode(403);
            if (!http.Request.Cookies.TryGetValue(cookie, out var token) || !TokenShape(token)) return Results.Unauthorized();

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct) is not { } actor || !Fresh(actor, time))
                return Results.Unauthorized();
            var allowed = await RegionScopes(db, actor.UserId).AnyAsync(scope => scope == null, ct);
            if (!Fresh(actor, time)) return Results.Unauthorized();
            if (!allowed) return Results.StatusCode(403);
            if (Normalize(input.Name) is not { } name) return Results.BadRequest();
            if (string.Equals(name, "بوشهر نمونه", StringComparison.Ordinal)) return Results.Conflict();

            if (!await LockDirectory(db, ct)) return Results.Conflict();
            const string zone = "Asia/Tehran";
            var known = await db.Cities.AsNoTracking().Where(c => c.Name == name)
                .Select(c => c.TimeZoneId).Take(2).ToListAsync(ct);
            if (!Fresh(actor, time)) return Results.Unauthorized();
            if (known.Count > 0)
                return known.Count == 1 && known[0] == zone ? Results.NoContent() : Results.Conflict();

            var city = new City { Id = Guid.NewGuid(), Name = name, TimeZoneId = zone };
            db.AddRange(city, new AuditRecord { Id = Guid.NewGuid(), ActorId = actor.UserId,
                CorrelationId = Guid.NewGuid(), TargetKind = "City", TargetId = city.Id,
                Action = "CityCreated", RecordedUtc = time.GetUtcNow() });
            await db.SaveChangesAsync(ct);
            if (!Fresh(actor, time)) return Results.Unauthorized();
            await tx.CommitAsync(ct);
            return Results.NoContent();
        });

        manager.MapPost("/regions/cities/{id:guid}/rename", async (Guid id, RenameRequest input, HttpContext http,
            OrganizationSessions sessions, KafeDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            if (!string.Equals(http.Request.Headers.Origin.ToString(), $"https://{http.Request.Host.Value}", StringComparison.Ordinal))
                return Results.StatusCode(403);
            if (!http.Request.Cookies.TryGetValue(cookie, out var token) || !TokenShape(token)) return Results.Unauthorized();

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct) is not { } actor || !Fresh(actor, time))
                return Results.Unauthorized();
            var allowed = await RegionScopes(db, actor.UserId).AnyAsync(scope => scope == null, ct);
            if (!Fresh(actor, time)) return Results.Unauthorized();
            if (!allowed) return Results.StatusCode(403);
            if (id == Guid.Empty || input.ExpectedName is not { Length: > 0 and <= 120 } expected ||
                expected.Any(char.IsControl) || Normalize(input.Name) is not { } name)
                return Results.BadRequest();
            if (!await LockDirectory(db, ct)) return Results.Conflict();
            var city = await db.Cities.SingleOrDefaultAsync(c => c.Id == id && c.Name != "بوشهر نمونه", ct);
            if (!Fresh(actor, time)) return Results.Unauthorized();
            if (city is null) return Results.NotFound();
            if (!string.Equals(city.Name, expected, StringComparison.Ordinal)) return Results.Conflict();
            if (string.Equals(name, city.Name, StringComparison.Ordinal)) return Results.NoContent();
            if (string.Equals(name, "بوشهر نمونه", StringComparison.Ordinal) ||
                await db.Cities.AnyAsync(c => c.Id != id && c.Name == name, ct)) return Results.Conflict();
            if (!Fresh(actor, time)) return Results.Unauthorized();
            city.Name = name;
            db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor.UserId, CorrelationId = Guid.NewGuid(),
                TargetKind = "City", TargetId = city.Id, Action = "CityRenamed", RecordedUtc = time.GetUtcNow() });
            await db.SaveChangesAsync(ct);
            if (!Fresh(actor, time)) return Results.Unauthorized();
            await tx.CommitAsync(ct);
            return Results.NoContent();
        });
    }

    private static bool TokenShape(string? token) => OrganizationSessions.IsPortalBearer(token, OrganizationPortalRole.Manager);

    private static bool Fresh(OrganizationSessionPrincipal? actor, TimeProvider time) =>
        actor is not null && actor.UserId != Guid.Empty && actor.ExpiresUtc > time.GetUtcNow();

    internal static async Task<IResult?> ReadFence(OrganizationSessionPrincipal? original,
        OrganizationSessionPrincipal? current, Func<Guid, Task<bool>> hasScope, TimeProvider time)
    {
        if (!Fresh(original, time) || current is null || original!.UserId != current.UserId ||
            original.ExpiresUtc != current.ExpiresUtc || !Fresh(current, time)) return Results.Unauthorized();
        var allowed = await hasScope(current.UserId);
        if (!Fresh(current, time)) return Results.Unauthorized();
        return allowed ? null : Results.StatusCode(403);
    }

    // Only the canonical operation grant gives city/global scope. A branch grant
    // must not confer administrative rights over the city directory.
    internal static IQueryable<Guid?> RegionScopes(KafeDbContext db, Guid actor) =>
        from s in db.Set<ScopedRoleAssignment>().AsNoTracking()
        join p in db.Set<RolePermission>().AsNoTracking() on s.RoleId equals p.RoleId
        where s.UserId == actor && s.BranchId == null &&
            EF.Functions.Collate(p.PermissionKey, Exact) == Permission &&
            EF.Functions.DataLength(p.PermissionKey) == Permission.Length * 2
        select s.CityId;

    private sealed record PriorArea(Guid Id, string Name, int Kind, bool Enabled, string? BoundaryGeoJson);

    private static string? NormalizeAreaSlug(string? value)
    {
        if (value is not { Length: >= 3 and <= 63 }) return null;
        static bool Alnum(char c) => c is >= 'a' and <= 'z' or >= '0' and <= '9';
        return Alnum(value[0]) && Alnum(value[^1]) && value.All(c => Alnum(c) || c == '-') ? value : null;
    }

    private static bool MatchesPoint(string? raw, decimal lon, decimal lat)
    {
        if (raw is not { Length: <= 256 }) return false;
        try
        {
            using var json = JsonDocument.Parse(raw);
            var point = json.RootElement;
            return point.ValueKind == JsonValueKind.Object &&
                point.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "Point" &&
                point.TryGetProperty("coordinates", out var pair) && pair.ValueKind == JsonValueKind.Array && pair.GetArrayLength() == 2 &&
                pair[0].ValueKind == JsonValueKind.Number && pair[0].TryGetDecimal(out var x) && x == lon &&
                pair[1].ValueKind == JsonValueKind.Number && pair[1].TryGetDecimal(out var y) && y == lat;
        }
        catch (JsonException) { return false; }
    }
    private sealed record NeighborhoodRow(Guid Id, string Name, bool Enabled);
    private static string? Normalize(string? value)
    {
        if (value is not { Length: <= 120 } raw || raw.Any(char.IsControl)) return null;
        string name;
        try { name = raw.Normalize(NormalizationForm.FormKC).Trim().Replace('ي', 'ی').Replace('ك', 'ک'); }
        catch (ArgumentException) { return null; }
        return name.Length is >= 2 and <= 100 && name.Any(char.IsLetter) &&
            name.All(ch => char.IsLetter(ch) || ch is ' ' or '-' or '\u200C') ? name : null;
    }

    private static async Task<bool> LockDirectory(KafeDbContext db, CancellationToken ct)
    {
        // Create and rename share a transaction-held lock and duplicate-name check.
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @result int;
                EXEC @result=sys.sp_getapplock @Resource={"kafe2:normal:city-create"},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=3000;
                IF @result<0 THROW 51493,'City directory busy',1;
                """, ct);
            return true;
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 51493 or 1205)
        {
            return false;
        }
    }
}
