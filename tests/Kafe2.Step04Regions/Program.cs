using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariables().Keys.Cast<string>()
    .Any(k => k.StartsWith("KAFE2_", StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("Run inside a fresh Windows process without KAFE2_* overrides.");
const string area = "/ui13/organization/manager";
const string path = area + "/regions";
var name = "Kafe2_Demo_" + Guid.NewGuid().ToString("N")[..12];
var connection = $@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;Encrypt=true";
var options = new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options;
await using var db = new KafeDbContext(options);
Need(!await db.Database.CanConnectAsync(), "Only a fresh synthetic database may be used");
try
{
    await db.Database.MigrateAsync();
    var provider = new EphemeralDataProtectionProvider();
    var hashes = new PasswordHasher<KafeUser>();
    var cityA = new City { Id = Guid.NewGuid(), Name = "City A", TimeZoneId = "Asia/Tehran" };
    var currentCityA = cityA.Name;
    var stableMapProof = args is ["--stable-map"];
    var cityB = new City { Id = Guid.NewGuid(), Name = args is ["--chrome"] or ["--stable-map"] ? "بوشهر" : "City B" };
    var owner = new KafeUser { Id = Guid.NewGuid() };
    var business = new Business { Id = Guid.NewGuid(), OwnerId = owner.Id, Type = VenueType.Cafe };
    var branchA = new Branch { Id = Guid.NewGuid(), CityId = cityA.Id, BusinessId = business.Id, Name = "Branch A" };
    var cityC = new City { Id = Guid.NewGuid(), Name = "City C <b>plain</b>" };
    var branchB = new Branch { Id = Guid.NewGuid(), CityId = cityB.Id, BusinessId = business.Id, Name = "Branch B" };
    db.AddRange(cityA, cityB, cityC, owner, business, branchA, branchB);
    var global = Fresh(); var regional = Fresh(); var branch = Fresh(); var none = Fresh();
    var managers = new[] {global, regional, branch, none};
    var stableGlobal = Fresh(); var stableRegional = Fresh();
    var fixtureActors = stableMapProof ? managers.Concat([stableGlobal, stableRegional]).ToArray() : managers;
    var delegateTarget = Fresh() with { Login = "UI13DELEGATEFIXTURE" };
    foreach (var actor in fixtureActors.Append(delegateTarget))
    {
        var user = new KafeUser { Id = actor.Id, UserName = actor.Login, NormalizedUserName = actor.Login,
            TwoFactorEnabled = true, SecurityStamp = Guid.NewGuid().ToString("N") };
        user.PasswordHash = hashes.HashPassword(user, actor.Password);
        db.Add(user);
    }
    await db.SaveChangesAsync();
    const string key = "Regions.Configure";
    foreach (var permission in new[] { "Branch.Admission", key, "Integrations.Configure", "Roles.AssignMarketer", "Branch.RegisterMarketer", "Offers.Draft", "Commission.Configure", "Reports.Branch" })
        if (!await db.Set<Permission>().AnyAsync(p => p.Key == permission)) db.Add(new Permission { Key = permission });
    foreach (var manager in fixtureActors) Grant(manager, null, null, "Branch.Admission");
    var globalRegions = Grant(global, null, null, key);
    if (stableMapProof)
    {
        Grant(stableGlobal, null, null, key);
        Grant(stableRegional, cityA.Id, null, key);
        Grant(stableRegional, cityB.Id, null, key);
    }
    var first = Grant(regional, cityA.Id, null, key);
    var second = Grant(regional, cityB.Id, null, key);
    Grant(branch, null, branchA.Id, key);
    const string gatewayPermission = "Integrations.Configure";
    Grant(global, null, null, gatewayPermission);
    var regionalGateway = Grant(regional, cityA.Id, null, gatewayPermission);
    const string assignPermission = "Roles.AssignMarketer";
    Grant(global, null, null, assignPermission);
    var regionalAssignments = Grant(regional, cityA.Id, null, assignPermission);
    if (args is ["--delegation"])
    {
        Grant(regional, null, branchA.Id, "Reports.Branch");
        Grant(none, null, branchA.Id, "Reports.Branch"); // Report-only manager.
    }
    Grant(branch, null, branchA.Id, assignPermission);
    var marketer = Fresh();
    var ineligible = Fresh();
    db.AddRange(new KafeUser { Id = marketer.Id, UserName = marketer.Login, NormalizedUserName = marketer.Login },
        new KafeUser { Id = ineligible.Id, UserName = ineligible.Login, NormalizedUserName = ineligible.Login });
    var targetEligibility = Grant(delegateTarget, cityA.Id, null, "Branch.RegisterMarketer");
    var targetIndependent = Grant(delegateTarget, cityA.Id, null, "Offers.Draft");
    Grant(marketer, cityA.Id, null, "Branch.RegisterMarketer");
    Grant(marketer, null, branchA.Id, "Offers.Draft", "Commission.Configure");
    Grant(marketer, null, branchA.Id, "Offers.Draft");
    Grant(marketer, null, branchB.Id, "Offers.Draft");
    Grant(ineligible, null, branchA.Id, "Offers.Draft", "Commission.Configure");
    Grant(branch, null, branchA.Id, gatewayPermission);
    IntegrationRevision Integration(string provider, int revision = 1, bool enabled = false,
        string environment = "Sandbox", Guid? city = null, Guid? site = null, bool future = false,
        IntegrationKind kind = IntegrationKind.Payment) => new() {
        Id = Guid.NewGuid(), Kind = kind, ProviderKey = provider, Enabled = enabled,
        CityId = city, BranchId = site, EnvironmentName = environment, Revision = revision,
        PublicSettingsJson = "{\"proof\":\"not-for-wire\"}", SecretReference = "env:KAFE2_TEST_NOT_FOR_WIRE",
        EffectiveUtc = future ? DateTimeOffset.UtcNow.AddDays(1) : DateTimeOffset.UtcNow.AddHours(-1)
    };
    db.AddRange(Integration("test-global", enabled: true), Integration("test-global", 2),
        Integration("test-global", 3, enabled: true, future: true), Integration("test-live", environment: "Live"),
        Integration("test-branch", site: branchA.Id, enabled: true), Integration("test-city-a", city: cityA.Id),
        Integration("test-city-c", city: cityC.Id), Integration("test-map", kind: IntegrationKind.Map));
    await db.SaveChangesAsync();
    foreach (var actor in fixtureActors.Append(delegateTarget))
    {
        var protectedSecret = OrganizationSessions.ProtectProvisionedSecret(provider, actor.Id, actor.Key);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
            VALUES ({actor.Id},{protectedSecret},-1,0)
            """);
    }
    await using var app = new RegionFactory(connection, provider, Path.GetFullPath("src/Kafe2.Web"));
    using var anon = Client(app);
    var routes = typeof(Kafe2.Web.Ui13MarketerOperations).Assembly.GetType("Kafe2.Web.Ui13OrganizationPortal");
    var asset = routes?.GetMethod("IsAsset", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
        ?? throw new InvalidOperationException("UI13 asset guard unavailable");
    bool AllowedAsset(string p) => (bool)asset.Invoke(null, new object[] { new Microsoft.AspNetCore.Http.PathString(p) })!;
    Need(AllowedAsset("/ui13-manager-marketer-assignments.js") && AllowedAsset("/ui13-neighborhood-map.js") &&
        AllowedAsset("/maps/bushehr-streets.json") && !AllowedAsset("/maps/other.json") &&
        !AllowedAsset("/ui13-manager-marketer-assignments.js/extra") && !AllowedAsset("/UI13-MANAGER-MARKETER-ASSIGNMENTS.JS"),
        "isolated UI13 profile permits only the new exact asset paths");
    var html = await anon.GetStringAsync("/admin/login");
    Need(html.Contains("manager-region-toggle") && !html.Contains("id=\"portal-password\" disabled"), "manager entry");
    await Check(anon, "anonymous", 401);
    await CheckNeighborhoods(anon, cityA.Id, 401, 0, false, null);
    var gateway = area + "/gateway-configuration";
    await CheckGateway(anon, 401);
    var assignments = area + "/marketer-assignments";
    await CheckAssignments(anon, 401);
    async Task CheckAssignments(HttpClient cli, int expected, int count = 0)
    {
        using var r = await cli.GetAsync(assignments);
        Need((int)r.StatusCode == expected && r.Headers.CacheControl?.NoStore == true, "assignments response and no-store");
        var raw = await r.Content.ReadAsStringAsync();
        if (expected != 200) { Need(raw.Length == 0, "denied assignments return no rows"); return; }
        using var payload = JsonDocument.Parse(raw);
        var rows = payload.RootElement.GetProperty("branches").EnumerateArray().ToArray();
        Need(rows.Length == count && !payload.RootElement.GetProperty("truncated").GetBoolean() &&
            rows.All(row => row.EnumerateObject().Select(p => p.Name).Order()
                .SequenceEqual(new[] { "commission", "draft", "id", "name" })), "assignments scope and public projection");
        Need(!raw.Contains(marketer.Login) && !raw.Contains(marketer.Id.ToString()), "no marketer identifiers");
        var expectedNames = count == 2 ? new[] { "Branch A", "Branch B" } : new[] { "Branch A" };
        Need(rows.Select(row => row.GetProperty("name").GetString()).SequenceEqual(expectedNames) &&
            rows[0].GetProperty("draft").GetInt32() == 1 && rows[0].GetProperty("commission").GetInt32() == 1 &&
            (count == 1 || rows[1].GetProperty("draft").GetInt32() == 0 && rows[1].GetProperty("commission").GetInt32() == 0),
            "no duplicate assignment and no ineligible or out-of-scope marketer count");
    }
    async Task CheckGateway(HttpClient cli, int expected, int count = 0)
    {
        using var r = await cli.GetAsync(gateway);
        Need((int)r.StatusCode == expected && r.Headers.CacheControl?.NoStore == true, "gateway status and no-store");
        var raw = await r.Content.ReadAsStringAsync();
        if (expected != 200) { Need(raw.Length == 0, "denied gateway returns no rows"); return; }
        using var payload = JsonDocument.Parse(raw);
        var entries = payload.RootElement.GetProperty("entries").EnumerateArray().ToArray();
        Need(entries.Length == count && !payload.RootElement.GetProperty("truncated").GetBoolean() &&
            entries.All(e => e.EnumerateObject().Select(p => p.Name).Order()
                .SequenceEqual(new[] { "area", "enabled", "revision", "sandbox", "scope" })),
            "gateway scope count and exact public fields");
        Need(!raw.Contains("NOT_FOR_WIRE") && !raw.Contains("not-for-wire") && !raw.Contains("test-global"),
            "no references, raw settings or provider internals");
        if (count == 5)
        {
            Need(entries.Count(e => e.GetProperty("scope").GetString() == "global") == 2 &&
                entries.Any(e => e.GetProperty("revision").GetInt32() == 2 && !e.GetProperty("enabled").GetBoolean()) &&
                entries.All(e => e.GetProperty("revision").GetInt32() < 3) &&
                entries.Count(e => !e.GetProperty("sandbox").GetBoolean()) == 1, "current revision only; future and superseded excluded");
        }
        else Need(entries.All(e => e.GetProperty("area").GetString() is "Branch A" || e.GetProperty("area").GetString() == currentCityA),
            "no outside configured locations");
    }
    if (args is ["--reserved-city"])
    {
        const string reserved = "بوشهر نمونه";
        using var adminClient = Client(app);
        using var regionalClient = Client(app);
        await SignIn(adminClient, area, global);
        await SignIn(regionalClient, area, regional);
        var directory = db.Cities.AsNoTracking().OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.Name, c.TimeZoneId });
        var audits = db.Set<AuditRecord>().AsNoTracking().Where(a => a.TargetKind == "City")
            .OrderBy(a => a.Id).Select(a => new { a.Id, a.Action, a.TargetId });
        Need(!await db.Cities.AnyAsync(c => c.Name == reserved), "reserved fixture starts absent");
        foreach (var present in new[] { false, true })
        {
            if (present)
            {
                db.Add(new City { Id = Guid.NewGuid(), Name = reserved, TimeZoneId = "Asia/Tehran" });
                await db.SaveChangesAsync();
            }
            var beforeCities = await directory.ToArrayAsync();
            var beforeAudits = await audits.ToArrayAsync();
            foreach (var candidate in new[] { reserved, "  " + reserved + "  " })
            foreach (var (caller, expectedStatus) in new[] {
                (anon, HttpStatusCode.Unauthorized), (regionalClient, HttpStatusCode.Forbidden),
                (adminClient, HttpStatusCode.Conflict) })
            {
                using var reply = await caller.PostAsJsonAsync(path + "/cities", new { name = candidate });
                Need(reply.StatusCode == expectedStatus && (await reply.Content.ReadAsByteArrayAsync()).Length == 0,
                    $"reserved city present={present} expected={expectedStatus} actual={reply.StatusCode}");
                var afterCities = await directory.ToArrayAsync();
                var afterAudits = await audits.ToArrayAsync();
                Need(beforeCities.SequenceEqual(afterCities) &&
                    beforeAudits.SequenceEqual(afterAudits), "reserved request changed cities or audit");
            }
            Console.WriteLine($"PASS reserved city present={present}, no city or audit changes");
        }
        return;
    }
    using (var anonymousWrite = await anon.PostAsJsonAsync(path + "/cities", new { name = "City Z" }))
        Need(anonymousWrite.StatusCode == HttpStatusCode.Unauthorized, "anonymous creation");
    string Neighborhoods(Guid id) => path + "/cities/" + id + "/neighborhoods";
    async Task<HttpStatusCode> AddNeighborhood(HttpClient cli, Guid id, string name = "Harbor Area",
        string slug = "harbor-area", decimal latitude = 28.971234m, decimal longitude = 50.837654m)
    {
        using var r = await cli.PostAsJsonAsync(Neighborhoods(id), new { name, slug, latitude, longitude });
        Need(r.Headers.CacheControl?.NoStore == true, "neighborhood write must not be cached");
        return r.StatusCode;
    }
    Need(await AddNeighborhood(anon, cityA.Id) == HttpStatusCode.Unauthorized, "neighborhood write requires sign-in");
    if (stableMapProof)
    {
        await PrepareNeighborhoods();
        using var allCities = Client(app);
        using var twoCities = Client(app);
        await SignIn(allCities, area, global);
        await SignIn(twoCities, area, regional);
        var config = app.Services.GetRequiredService<IConfiguration>();
        const string binding = "NeighborhoodOfflineMap:BushehrCityId";
        async Task MapMode(HttpClient caller, Guid city, string mode)
        {
            using var response = await caller.GetAsync(Neighborhoods(city));
            Need(response.StatusCode == HttpStatusCode.OK && response.Headers.CacheControl?.NoStore == true, "ordinary neighborhood map scope");
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = payload.RootElement;
            Need(root.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal)
                .SequenceEqual(new [] { "neighborhoods", "nextAfter", "offlineMapMode", "truncated" }) &&
                root.GetProperty("neighborhoods").ValueKind == JsonValueKind.Array &&
                root.GetProperty("offlineMapMode").GetString() == mode, "map mode preserves old paging fields");
        }
        // Override only this test host's in-memory settings, not the environment or checked-in configuration.
        config[binding] = null;
        config["NormalPublicDiscovery:CityId"] = cityA.Id.ToString("D");
        await MapMode(allCities, cityB.Id, "legacyName");
        await MapMode(allCities, cityA.Id, "manual");
        config[binding] = cityB.Id.ToString("D");
        await MapMode(allCities, cityB.Id, "configuredCity");
        await MapMode(allCities, cityA.Id, "manual");
        using (var renameB = await allCities.PostAsJsonAsync(path + "/cities/" + cityB.Id + "/rename",
            new { expectedName = "بوشهر", name = "Verified Pilot" }))
            Need(renameB.StatusCode == HttpStatusCode.NoContent, "verified city rename");
        using (var renameA = await allCities.PostAsJsonAsync(path + "/cities/" + cityA.Id + "/rename",
            new { expectedName = "City A", name = "بوشهر" }))
            Need(renameA.StatusCode == HttpStatusCode.NoContent, "moving the display label does not change binding");
        await MapMode(allCities, cityB.Id, "configuredCity");
        await MapMode(twoCities, cityB.Id, "configuredCity");
        await MapMode(twoCities, cityA.Id, "manual");
        foreach (var invalid in new[]{ "", "bogus", Guid.Empty.ToString("D"), Guid.NewGuid().ToString("D"), " " + cityB.Id.ToString("D") })
        {
            config[binding] = invalid;
            await MapMode(allCities, cityA.Id, "manual");
            await MapMode(allCities, cityB.Id, "manual");
        }
        config[binding] = cityC.Id.ToString("D");
        using (var forbidden = await twoCities.GetAsync(Neighborhoods(cityC.Id)))
            Need(forbidden.StatusCode == HttpStatusCode.Forbidden &&
                (await forbidden.Content.ReadAsByteArrayAsync()).Length == 0, "configured asset never exposes out-of-scope neighborhood data");
        using (var unauthorized = await anon.GetAsync(Neighborhoods(cityC.Id)))
            Need(unauthorized.StatusCode == HttpStatusCode.Unauthorized &&
                (await unauthorized.Content.ReadAsByteArrayAsync()).Length == 0, "binding does not grant anonymous access");
        config[binding] = cityB.Id.ToString("D");
        Console.WriteLine("PASS normal scoped map opt-in, legacy, renamed city, misleading display name, malformed/missing GUID and out-of-scope scope");
        using var browserGlobal = Client(app);
        using var browserRegional = Client(app);
        await BrowserRun(browserGlobal, stableGlobal, "global", "tests/Kafe2.Step04Regions/stable-map.cjs", AppContext.BaseDirectory);
        await BrowserRun(browserRegional, stableRegional, "regional", "tests/Kafe2.Step04Regions/stable-map.cjs", AppContext.BaseDirectory);
        return;
    }
    if (args is ["--neighborhood-pages"])
    {
        await PrepareNeighborhoods();
        await using var pagesDb = new KafeGrowthDbContext(
            new DbContextOptionsBuilder<KafeGrowthDbContext>().UseSqlServer(connection,
                sql => sql.MigrationsHistoryTable("__GrowthMigrationsHistory", "v2")).Options);
        using var allCities = Client(app);
        using var twoCities = Client(app);
        await SignIn(allCities, area, global);
        await SignIn(twoCities, area, regional);
        var areas = pagesDb.Set<LocalArea>();
        var neighborhoods = areas.AsNoTracking().Where(x => x.Kind == LocalAreaKind.Neighborhood);
        async Task<(Guid[] Ids, string? Next)> Page(HttpClient reader, Guid cityId, string query = "")
        {
            using var response = await reader.GetAsync(Neighborhoods(cityId) + query);
            Need(response.StatusCode == HttpStatusCode.OK && response.Headers.CacheControl?.NoStore == true, "page status");
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = payload.RootElement;
            var ids = root.GetProperty("neighborhoods").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToArray();
            var next = root.TryGetProperty("nextAfter", out var value) ? value.GetString() : null;
            Need(ids.Length <= 100 && root.GetProperty("truncated").GetBoolean() == (next != null) &&
                (next == null || (ids.Length == 100 && next == ids[^1].ToString("D"))), "cursor and cap");
            return (ids, next);
        }
        async Task Walk(HttpClient reader, Guid cityId, int total)
        {
            var ordered = await neighborhoods.Where(x => x.CityId == cityId).OrderBy(x => x.Name)
                .ThenBy(x => x.Id).Select(x => x.Id).ToArrayAsync();
            Need(ordered.Length == total, "fixture size");
            string? next = null;
            var seen = new List<Guid>();
            do
            {
                var page = await Page(reader, cityId, next == null ? "" : "?after=" + next);
                Need(page.Ids.SequenceEqual(ordered.Skip(seen.Count).Take(100)), "SQL order and city scope");
                seen.AddRange(page.Ids);
                next = page.Next;
                Need((next != null) == (seen.Count < total), "continuation");
            } while (next != null);
            Need(seen.Distinct().Count() == total, "exact coverage");
            Console.WriteLine($"PASS neighborhood pages {total}");
        }
        await Walk(allCities, cityC.Id, 0);
        await Walk(twoCities, cityA.Id, 101);
        // B starts with one row. Equal names straddle both page boundaries.
        for (int i = 1; i <= 200; i++)
        {
            areas.Add(new LocalArea { Id = Guid.NewGuid(), CityId = cityB.Id, Kind = LocalAreaKind.Neighborhood,
                Name = "Repeated", Slug = $"tie-{i:D3}", Enabled = true });
            if (i is 99 or 200)
            {
                await pagesDb.SaveChangesAsync();
                await Walk(twoCities, cityB.Id, i + 1);
            }
        }
        var initial = await Page(twoCities, cityA.Id);
        var suffix = "?after=" + initial.Next;
        async Task Reject(HttpClient reader, Guid cityId, string query, int code)
        {
            using var r = await reader.GetAsync(Neighborhoods(cityId) + query);
            Need((int)r.StatusCode == code && r.Headers.CacheControl?.NoStore == true &&
                (await r.Content.ReadAsByteArrayAsync()).Length == 0, "invalid or unauthorized page");
        }
        var district = await areas.Where(x => x.CityId == cityA.Id && x.Kind == LocalAreaKind.District)
            .Select(x => x.Id).SingleAsync();
        foreach (var bad in new[] { "?after=", "?after=no", "?after=" + Guid.Empty, "?after=" + Guid.NewGuid(),
            "?after=" + district, suffix + "&after=" + initial.Next, suffix + "&AFTER=" + Guid.NewGuid(), "?size=101" })
            await Reject(twoCities, cityA.Id, bad, 400);
        await Reject(twoCities, cityB.Id, suffix, 400);
        await Reject(twoCities, cityC.Id, suffix, 403);
        await Reject(anon, cityA.Id, suffix, 401);
        foreach (var label in new[] { "AAA", "ZZZ" })
            areas.Add(new LocalArea { Id = Guid.NewGuid(), CityId = cityA.Id, Kind = LocalAreaKind.Neighborhood,
                Name = label, Slug = "insert-" + label.ToLowerInvariant(), Enabled = true });
        await pagesDb.SaveChangesAsync();
        var tail = await Page(twoCities, cityA.Id, suffix);
        var expectedTail = await neighborhoods.Where(x => x.CityId == cityA.Id).OrderBy(x => x.Name)
            .ThenBy(x => x.Id).Skip(101).Select(x => x.Id).ToArrayAsync();
        Need(tail.Next == null && tail.Ids.Length == 2 && tail.Ids.SequenceEqual(expectedTail) &&
            !tail.Ids.Intersect(initial.Ids).Any(), "inserts around anchor");
        await Walk(twoCities, cityA.Id, 103);
        var pending = await Page(twoCities, cityA.Id);
        db.Remove(first);
        await db.SaveChangesAsync();
        await Reject(twoCities, cityA.Id, "?after=" + pending.Next, 403);
        await Walk(twoCities, cityB.Id, 201);
        Console.WriteLine("PASS invalid cursors, insertion and revocation");
        return;
    }
    if (args is ["--delegation"])
    {
        using var regionalManager = Client(app);
        using var marketerClient = Client(app);
        using var deniedManager = Client(app);
        const string marketerArea = "/ui13/organization/marketer";
        await SignIn(regionalManager, area, regional);
        await SignIn(deniedManager, area, none);
        await SignIn(marketerClient, marketerArea, delegateTarget);
        async Task<HttpStatusCode> Change(HttpClient client, Guid request, Guid branchId, bool granted,
            string? user = null, string permission = "Commission.Configure", string? origin = null)
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post, assignments + "/delegation")
            {
                Content = JsonContent.Create(new { requestId = request, branchId, userName = user ?? delegateTarget.Login,
                    permission, granted, confirm = true })
            };
            if (origin != null) msg.Headers.TryAddWithoutValidation("Origin", origin);
            using var response = await client.SendAsync(msg);
            Need(response.Headers.CacheControl?.NoStore == true, "delegation command cache");
            Need(!(await response.Content.ReadAsStringAsync()).Contains(delegateTarget.Login), "delegation command leaks username");
            return response.StatusCode;
        }
        async Task CountDelegations(int expected)
        {
            var json = await marketerClient.GetFromJsonAsync<JsonElement>(marketerArea + "/operations");
            Need(json.GetProperty("currentAssignments").GetProperty("assignedCount").GetInt64() == expected,
                "same marketer session reflects live scoped assignment");
        }
        await CountDelegations(0);
        Need(await Change(anon, Guid.NewGuid(), branchA.Id, true) == HttpStatusCode.Unauthorized &&
            await Change(deniedManager, Guid.NewGuid(), branchA.Id, true) == HttpStatusCode.NotFound &&
            await Change(regionalManager, Guid.NewGuid(), branchB.Id, true) == HttpStatusCode.NotFound &&
            await Change(regionalManager, Guid.NewGuid(), branchA.Id, true, user: ineligible.Login) == HttpStatusCode.NotFound &&
            await Change(regionalManager, Guid.NewGuid(), branchA.Id, true, user: "missing") == HttpStatusCode.NotFound &&
            await Change(regionalManager, Guid.NewGuid(), branchA.Id, true, permission: "Branch.Admission") == HttpStatusCode.BadRequest &&
            await Change(regionalManager, Guid.NewGuid(), branchA.Id, true, origin: "https://example.invalid") == HttpStatusCode.Forbidden,
            "delegation blocks guest, scope crossing, ineligible targets, elevation and cross origin");
        var grantId = Guid.NewGuid(); var revokeId = Guid.NewGuid();
        var reportDay = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran"));
        var startDay = reportDay.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var endDay = reportDay.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        async Task<string[]> DelegationFeed(HttpClient client)
        {
            using var response = await client.GetAsync(area + $"/reports?from={startDay}&through={endDay}");
            Need(response.StatusCode == HttpStatusCode.OK, "delegation report still accessible");
            using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var items = result.RootElement.GetProperty("recentActivity").GetProperty("items").EnumerateArray().ToArray();
            Need(items.All(i => i.EnumerateObject().Select(p => p.Name).Order()
                 .SequenceEqual(new[] { "action", "branchName", "recordedUtc" }) &&
                 i.GetProperty("branchName").GetString() == branchA.Name),
                 "only permitted branch, date and action appear in delegation report");
            return items.Select(i => i.GetProperty("action").GetString()!).Order().ToArray();
        }
        Need(await Change(regionalManager, grantId, branchA.Id, true) == HttpStatusCode.OK, "grant");
        await CountDelegations(1);
        Need(await Change(regionalManager, grantId, branchA.Id, true) == HttpStatusCode.OK &&
            await Change(regionalManager, grantId, branchA.Id, false) == HttpStatusCode.Conflict,
            "same command replays and conflicting payload is rejected");
        Need(await Change(regionalManager, revokeId, branchA.Id, false) == HttpStatusCode.OK, "revoke");
        await CountDelegations(0);
        Need(await Change(regionalManager, grantId, branchA.Id, true) == HttpStatusCode.OK, "old successful ID safely replays");
        await CountDelegations(0);
        Need((await DelegationFeed(regionalManager)).SequenceEqual(new[] { "marketerDelegationSubmitted", "marketerRevocationSubmitted" }) &&
             (await DelegationFeed(deniedManager)).Length == 0,
            "actual grant and revoke reach report once, but not a report-only manager");
        var accessCheck = new BranchAccessReader(db);
        Need(await accessCheck.HasScopedPermissionAsync(delegateTarget.Id, branchA.Id, "Offers.Draft") &&
            !await accessCheck.HasScopedPermissionAsync(delegateTarget.Id, branchA.Id, "Commission.Configure") &&
            !await accessCheck.HasScopedPermissionAsync(delegateTarget.Id, branchB.Id, "Commission.Configure") &&
            await db.Set<ScopedRoleAssignment>().AnyAsync(a => a.Id == targetIndependent.Id),
            "no independent grant removed, no old command replay write, no cross-branch grant");
        Need(await db.Set<AuditRecord>().CountAsync(a => a.TargetKind == "Ui13MarketerDelegation" &&
            a.ActorId == regional.Id && a.TargetId == delegateTarget.Id && a.BranchId == branchA.Id &&
            (a.CorrelationId == grantId || a.CorrelationId == revokeId)) == 2, "one audit per command");
        Need(await Change(regionalManager, Guid.NewGuid(), branchA.Id, true) == HttpStatusCode.OK, "grant before eligibility loss");
        db.Remove(targetEligibility); await db.SaveChangesAsync();
        Need(await Change(regionalManager, Guid.NewGuid(), branchA.Id, false) == HttpStatusCode.OK &&
            !await accessCheck.HasScopedPermissionAsync(delegateTarget.Id, branchA.Id, "Commission.Configure"),
            "managed grant remains revocable after marketer loses eligibility");
        db.Remove(regionalAssignments); await db.SaveChangesAsync();
        Need(await Change(regionalManager, Guid.NewGuid(), branchA.Id, false) == HttpStatusCode.NotFound,
            "revoked manager cannot modify roles within old session");
        Need((await DelegationFeed(regionalManager)).Length == 0,
            "removing delegation permission clears its feed without taking away reporting");
        Console.WriteLine("PASS manager grant and revoke, live marketer session, isolated legacy and replay, eligibility loss and audit");
        Console.WriteLine("PASS actual delegation actions reach the redacted manager report once; report-only and revoked scopes cannot see them");
        return;
    }
    if (args is ["--chrome"]) await PrepareNeighborhoods();
    foreach (var actor in managers)
    {
        using var client = Client(app);
        if (args is ["--chrome"])
        {
            string scope = actor == global ? "global" : actor == regional ? "regional" : actor == branch ? "branch" : "none";
            async Task RevokeRegions()
            {
                if (actor == global) db.Remove(globalRegions);
                else if (actor == regional) db.RemoveRange(first, second);
                else throw new InvalidOperationException("Unexpected actor for revocation proof");
                await db.SaveChangesAsync();
            }
            await BrowserRun(client, actor, scope, "tests/Kafe2.Step04Regions/regions.cjs", AppContext.BaseDirectory, RevokeRegions);
            if (scope is "global" or "regional")
            {
                await using var savedGrowth = new KafeGrowthDbContext(
                    new DbContextOptionsBuilder<KafeGrowthDbContext>().UseSqlServer(connection).Options);
                var slug = "map-" + scope;
                var areaRow = await savedGrowth.Set<LocalArea>().AsNoTracking()
                    .SingleAsync(n => n.CityId == cityB.Id && n.Slug == slug);
                using var geometry = JsonDocument.Parse(areaRow.BoundaryGeoJson!);
                Need(areaRow.Kind == LocalAreaKind.Neighborhood &&
                    geometry.RootElement.GetProperty("coordinates").EnumerateArray().Select(p => p.GetDecimal())
                       .SequenceEqual([50.8373m, 28.971m]) &&
                    await db.Set<AuditRecord>().CountAsync(a => a.ActorId == actor.Id && a.TargetId == areaRow.Id &&
                        a.Action == "NeighborhoodCreated") == 1, "map point and audit must match the browser action");
                var manual = await savedGrowth.Set<LocalArea>().AsNoTracking().SingleAsync(n => n.Slug == "manual-" + scope);
                using var manualGeometry = JsonDocument.Parse(manual.BoundaryGeoJson!);
                Need(manual.CityId == (scope == "global" ? cityC.Id : cityA.Id) &&
                    manual.Kind == LocalAreaKind.Neighborhood && manualGeometry.RootElement.GetProperty("coordinates")
                        .EnumerateArray().Select(p => p.GetDecimal()).SequenceEqual([49.123456m, 27.987654m]) &&
                    await db.Set<AuditRecord>().CountAsync(a => a.ActorId == actor.Id && a.TargetId == manual.Id &&
                        a.Action == "NeighborhoodCreated") == 1, "manual point, city and audit must match browser action");
            }
            Console.WriteLine($"PASS Chrome {scope}");
            continue;
        }
        await SignIn(client, area, actor);
        using var gatewayAccess = await client.GetAsync(gateway + "?access");
        Need((int)gatewayAccess.StatusCode == (actor == none ? 403 : 204), "gateway requires dedicated permission");
        await CheckGateway(client, actor == none ? 403 : 200,
            actor == global ? 5 : actor == regional ? 2 : actor == branch ? 1 : 0);
        using var assignmentAccess = await client.GetAsync(assignments + "?access");
        Need((int)assignmentAccess.StatusCode == (actor == none ? 403 : 204), "assignment navigation requires permission");
        await CheckAssignments(client, actor == none ? 403 : 200, actor == global ? 2 : 1);
        if (actor != none)
        {
            foreach (var (suffix, expectedNames) in new (string, string[])[] {
                ("?branch=%20Branch%20A%20", ["Branch A"]),
                ("?branch=Branch%20B", actor == global ? ["Branch B"] : []),
                ("?branch=Missing", []), ("?branch=%25", []) })
            {
                using var filter = await client.GetAsync(assignments + suffix);
                Need(filter.IsSuccessStatusCode && filter.Headers.CacheControl?.NoStore == true, "scoped search");
                using var payload = JsonDocument.Parse(await filter.Content.ReadAsStringAsync());
                Need(payload.RootElement.GetProperty("branches").EnumerateArray().Select(x =>
                    x.GetProperty("name").GetString()).SequenceEqual(expectedNames), "literal prefix and actor scope");
            }
            foreach (var invalid in new[] { "?branch=", "?branch=x&branch=y", "?branch=x&access", "?branch=%09x",
                "?branch=" + new string('x', 81) })
            {
                using var rejected = await client.GetAsync(assignments + invalid);
                Need(rejected.StatusCode == HttpStatusCode.BadRequest &&
                    rejected.Headers.CacheControl?.NoStore == true, "strict branch query");
            }
        }
        using var noMutation = await client.PostAsJsonAsync(assignments, new { });
        Need(noMutation.StatusCode == HttpStatusCode.MethodNotAllowed, "no assignment mutations in read-only route");
        if (actor == regional)
        {
            db.RemoveRange(regionalGateway, regionalAssignments);
            await db.SaveChangesAsync();
            await CheckGateway(client, 403);
            await CheckAssignments(client, 403);
            using var revokedSearch = await client.GetAsync(assignments + "?branch=Branch");
            Need(revokedSearch.StatusCode == HttpStatusCode.Forbidden, "revocation applies to search immediately");
        }
        Console.WriteLine("PASS gateway authorization, row scope, minimal projection, current revisions and live permission");
        if (actor != global)
        {
            using var blockedWrite = await client.PostAsJsonAsync(path + "/cities", new { name = "City Z" });
            Need(blockedWrite.StatusCode == HttpStatusCode.Forbidden, "scoped manager cannot create cities");
            using var blockedList = await client.GetAsync(path + "?edit");
            using var blockedRename = await client.PostAsJsonAsync(path + "/cities/" + cityA.Id + "/rename",
                new { expectedName = currentCityA, name = "Forbidden Rename" });
            Need(blockedList.StatusCode == HttpStatusCode.Forbidden && blockedRename.StatusCode == HttpStatusCode.Forbidden,
                "scoped manager cannot select or rename cities");
        }

        if (actor == global)
        {
            using var early = await client.GetAsync(Neighborhoods(cityA.Id));
            Need(early.StatusCode == HttpStatusCode.ServiceUnavailable, "absence of V2 is not an empty catalog");
            using var missing = await client.GetAsync(Neighborhoods(Guid.NewGuid()));
            Need(missing.StatusCode == HttpStatusCode.NotFound, "unknown city for global manager");
            Need(await AddNeighborhood(client, cityC.Id) == HttpStatusCode.ServiceUnavailable,
                "cannot write on a pre-V2 database");
            await PrepareNeighborhoods();
            await CheckNeighborhoods(client, cityA.Id, 200, 100, true, "Area 000");
            await CheckNeighborhoods(client, cityB.Id, 200, 1, false, "A different city <b>plain</b>");
            await CheckNeighborhoods(client, cityC.Id, 200, 0, false, null);
            Need(await AddNeighborhood(client, cityC.Id, latitude: 90.01m) == HttpStatusCode.BadRequest &&
                await AddNeighborhood(client, cityC.Id, longitude: -180.01m) == HttpStatusCode.BadRequest &&
                await AddNeighborhood(client, cityC.Id, slug: "Wrong Slug") == HttpStatusCode.BadRequest &&
                await AddNeighborhood(client, cityC.Id, name: "123") == HttpStatusCode.BadRequest,
                "reject malformed neighborhood before persistence");
            using (var crossSite = new HttpRequestMessage(HttpMethod.Post, Neighborhoods(cityC.Id)) {
                Content = JsonContent.Create(new { name = "Harbor Area", slug = "harbor-area", latitude = 28.971234m, longitude = 50.837654m })
            })
            {
                crossSite.Headers.TryAddWithoutValidation("Origin", "https://example.invalid");
                using var blocked = await client.SendAsync(crossSite);
                Need(blocked.StatusCode == HttpStatusCode.Forbidden, "other origin cannot write neighborhoods");
            }
            var replay = await Task.WhenAll(AddNeighborhood(client, cityC.Id), AddNeighborhood(client, cityC.Id));
            Need(replay.All(s => s == HttpStatusCode.NoContent), "same neighborhood concurrently and idempotently");
            Need(await AddNeighborhood(client, cityC.Id, longitude: 50.837655m) == HttpStatusCode.Conflict,
                "different map point cannot replace an existing neighborhood");
            await CheckNeighborhoods(client, cityC.Id, 200, 1, false, "Harbor Area");
            await using var check = new KafeGrowthDbContext(
                new DbContextOptionsBuilder<KafeGrowthDbContext>().UseSqlServer(connection).Options);
            var added = await check.Set<LocalArea>().AsNoTracking().SingleAsync(a => a.CityId == cityC.Id);
            using var point = JsonDocument.Parse(added.BoundaryGeoJson!);
            Need(added.Slug == "harbor-area" && added.ParentId is null && added.Kind == LocalAreaKind.Neighborhood &&
                point.RootElement.GetProperty("coordinates").EnumerateArray().Select(c => c.GetDecimal()).SequenceEqual([50.837654m, 28.971234m]) &&
                await db.Set<AuditRecord>().CountAsync(a => a.ActorId == global.Id && a.TargetId == added.Id && a.Action == "NeighborhoodCreated") == 1,
                "single neighborhood and audit, longitude first");
            Console.WriteLine("PASS neighborhood create/replay: exact point, one audit, conflicts, malformed inputs and same origin");
            Console.WriteLine("PASS normal neighborhoods: missing schema, real V2 upgrade, exact city/kind and 100-row cap");
        }
        else if (actor == regional)
        {
            await CheckNeighborhoods(client, cityA.Id, 200, 100, true, "Area 000");
            await CheckNeighborhoods(client, cityC.Id, 403, 0, false, null);
            await CheckNeighborhoods(client, Guid.NewGuid(), 403, 0, false, null);
        }
        else await CheckNeighborhoods(client, cityA.Id, 403, 0, false, null);
        if (actor == global)
        {
            await Check(client, "global", 200, cityA.Name, cityB.Name, cityC.Name);
            using var invalid = await client.PostAsJsonAsync(path + "/cities", new { name = "Invalid 22" });
            Need(invalid.StatusCode == HttpStatusCode.BadRequest, "invalid name");
            using var offOrigin = new HttpRequestMessage(HttpMethod.Post, path + "/cities") { Content = JsonContent.Create(new { name = "City Z" }) };
            offOrigin.Headers.TryAddWithoutValidation("Origin", "https://example.invalid");
            using var rejectedOrigin = await client.SendAsync(offOrigin);
            Need(rejectedOrigin.StatusCode == HttpStatusCode.Forbidden, "other origin cannot create");
            const string canonicalCityName = "کوی آزمایشی";
            const string alternateCityName = "  \u0643و\u064A آزما\u064Aش\u064A  ";
            var posted = await Task.WhenAll(client.PostAsJsonAsync(path + "/cities", new { name = canonicalCityName }),
                client.PostAsJsonAsync(path + "/cities", new { name = alternateCityName }));
            try { Need(posted.All(x => x.StatusCode == HttpStatusCode.NoContent), "creation and replay"); }
            finally { foreach (var response in posted) response.Dispose(); }
            var newCity = await db.Cities.AsNoTracking().SingleAsync(c => c.Name == canonicalCityName);
            Need(newCity.TimeZoneId == "Asia/Tehran" &&
                await db.Set<AuditRecord>().CountAsync(a => a.TargetId == newCity.Id && a.TargetKind == "City" && a.Action == "CityCreated" && a.ActorId == global.Id) == 1,
                "same city once and one audit");
            await Check(client, "global after create", 200, cityA.Name, cityB.Name, cityC.Name, newCity.Name);
            Console.WriteLine("PASS same origin global creation, replay, validation, audit and isolation");

            using var editable = await client.GetAsync(path + "?edit");
            using var editJson = JsonDocument.Parse(await editable.Content.ReadAsStringAsync());
            Need(editable.IsSuccessStatusCode && editJson.RootElement.GetProperty("cities").EnumerateArray().Any(row =>
                row.GetProperty("id").GetGuid() == cityA.Id && row.GetProperty("name").GetString() == cityA.Name),
                "manager edit directory uses actual city identity");
            var url = path + "/cities/" + cityA.Id + "/rename";
            async Task<HttpStatusCode> Rename(string expectedName, string newName)
            {
                using var response = await client.PostAsJsonAsync(url, new { expectedName, name = newName });
                return response.StatusCode;
            }
            Need(await Rename(cityA.Name, "Invalid 22") == HttpStatusCode.BadRequest &&
                await Rename(cityA.Name, cityB.Name) == HttpStatusCode.Conflict &&
                await Rename(cityA.Name, cityA.Name) == HttpStatusCode.NoContent,
                "invalid name, duplicate and no-op");
            using var cross = new HttpRequestMessage(HttpMethod.Post, url) {
                Content = JsonContent.Create(new { expectedName = cityA.Name, name = "Other Origin" })
            };
            cross.Headers.TryAddWithoutValidation("Origin", "https://example.invalid");
            using var crossResult = await client.SendAsync(cross);
            Need(crossResult.StatusCode == HttpStatusCode.Forbidden, "rename is same origin only");
            var simultaneous = await Task.WhenAll(Rename(cityA.Name, "First Rename"), Rename(cityA.Name, "Second Rename"));
            Need(simultaneous.Count(x => x == HttpStatusCode.NoContent) == 1 &&
                simultaneous.Count(x => x == HttpStatusCode.Conflict) == 1, "one rename wins");
            var changedCity = await db.Cities.AsNoTracking().SingleAsync(c => c.Id == cityA.Id);
            currentCityA = changedCity.Name;
            Need((currentCityA is "First Rename" or "Second Rename") && changedCity.TimeZoneId == cityA.TimeZoneId &&
                await db.Branches.AsNoTracking().AnyAsync(b => b.Id == branchA.Id && b.CityId == cityA.Id) &&
                await db.Set<AuditRecord>().CountAsync(a => a.TargetId == cityA.Id && a.TargetKind == "City" && a.Action == "CityRenamed" && a.ActorId == global.Id) == 1 &&
                await Rename(cityA.Name, "Stale Rename") == HttpStatusCode.Conflict,
                "rename preserves city, zone, branch and writes one audit");
            await Check(client, "global after rename", 200, currentCityA, cityB.Name, cityC.Name, newCity.Name);
            Console.WriteLine("PASS one concurrent rename, no-op, duplicate, stale and original branch/zone");
        }
        else if (actor == regional)
        {
            await Check(client, "regional", 200, currentCityA, cityB.Name);
            Need(await AddNeighborhood(client, cityB.Id, "Regional Area", "regional-area") == HttpStatusCode.NoContent &&
                await AddNeighborhood(client, cityC.Id) == HttpStatusCode.Forbidden,
                "regional manager can write only assigned cities");
            db.Remove(second);
            await db.SaveChangesAsync();
            await CheckNeighborhoods(client, cityB.Id, 403, 0, false, null);
            Need(await AddNeighborhood(client, cityB.Id, "After Revoke", "after-revoke") == HttpStatusCode.Forbidden,
                "revoked city cannot receive a write");
            using var reducedDirectory = await client.GetAsync(path + "?directory");
            using var reducedJson = JsonDocument.Parse(await reducedDirectory.Content.ReadAsStringAsync());
            Need(reducedDirectory.IsSuccessStatusCode &&
                reducedJson.RootElement.GetProperty("cities").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).SequenceEqual([cityA.Id]),
                "directory does not retain revoked city");
            await Check(client, "reduced", 200, currentCityA);
            db.Remove(first);
            await db.SaveChangesAsync();
            await Check(client, "revoked", 403);
        }
        else
        {
            Need(await AddNeighborhood(client, cityA.Id) == HttpStatusCode.Forbidden,
                "branch-only and missing permissions cannot create neighborhoods");
            await Check(client, actor == branch ? "branch-only" : "no permission", 403);
        }
    }

    async Task PrepareNeighborhoods() {
        await using var growth = new KafeGrowthDbContext(
            new DbContextOptionsBuilder<KafeGrowthDbContext>().UseSqlServer(connection,
                sql => sql.MigrationsHistoryTable("__GrowthMigrationsHistory", "v2")).Options);
        await growth.Database.MigrateAsync();
        for (var i = 0; i < 101; ++i)
            growth.Set<LocalArea>().Add(new LocalArea { Id = Guid.NewGuid(), CityId = cityA.Id,
                Kind = LocalAreaKind.Neighborhood, Name = $"Area {i:D3}", Slug = $"area-{i:D3}", Enabled = i != 0 });
        growth.Set<LocalArea>().Add(new LocalArea { Id = Guid.NewGuid(), CityId = cityA.Id,
            Kind = LocalAreaKind.District, Name = "A district, not a neighborhood", Slug = "district-a" });
        growth.Set<LocalArea>().Add(new LocalArea { Id = Guid.NewGuid(), CityId = cityB.Id,
            Kind = LocalAreaKind.Neighborhood, Name = "A different city <b>plain</b>", Slug = "other-area" });
        await growth.SaveChangesAsync();
    }

    async Task CheckNeighborhoods(HttpClient client, Guid city, int status, int count, bool truncated, string? first)
    {
        using var request = await client.GetAsync(path + "/cities/" + city + "/neighborhoods");
        Need((int)request.StatusCode == status && request.Headers.CacheControl?.NoStore == true, "neighborhood status and cache");
        var body = await request.Content.ReadAsStringAsync();
        if (status != 200) { Need(body.Length == 0, "denied neighborhood body must be empty"); return; }
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var rows = root.GetProperty("neighborhoods").EnumerateArray().ToArray();
        Need(rows.Length == count && root.GetProperty("truncated").GetBoolean() == truncated &&
            (count == 0 || (rows[0].GetProperty("name").GetString() == first && rows[0].EnumerateObject().Count() == 3)),
            "bounded and scoped neighborhood projection");
        if (first == "Area 000") Need(!rows[0].GetProperty("enabled").GetBoolean() &&
            rows[99].GetProperty("name").GetString() == "Area 099", "management status and deterministic cap");
    }
    async Task Check(HttpClient client, string label, int expected, params string[] names)
    {
        using var probe = await client.GetAsync(path + "?access");
        Need((int)probe.StatusCode == (expected == 200 ? 204 : expected) && (await probe.Content.ReadAsByteArrayAsync()).Length == 0, label+" probe "+probe.StatusCode);
        using var response = await client.GetAsync(path);
        Need((int)response.StatusCode == expected && response.Headers.CacheControl?.NoStore == true, label+" status "+response.StatusCode);
        Need(response.Headers.Contains("X-Kafe2-City-Create") == label.StartsWith("global", StringComparison.Ordinal), label + " create permission header");
        var body = await response.Content.ReadAsStringAsync();
        if (expected != 200) Need(body.Length == 0, label+" leaked body");
        else
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            Need(root.EnumerateObject().Count() == 1 && root.GetProperty("cities").EnumerateArray()
                .Select(x => x.GetString()).Order().SequenceEqual(names.Order()), label+" names");
        }
        Console.WriteLine($"PASS {label} {expected} count={names.Length}");
    }
    ScopedRoleAssignment Grant(Actor actor, Guid? city, Guid? branch, params string[] permissions)
    {
        var role = new IdentityRole<Guid> { Id = Guid.NewGuid() };
        var assignment = new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = actor.Id, RoleId = role.Id, CityId = city, BranchId = branch };
        db.AddRange(role, assignment);
        foreach (var p in permissions) db.Add(new RolePermission { RoleId = role.Id, PermissionKey = p });
        return assignment;
    }

}
finally
{
    // This context uses only the random fixture name which was verified absent before migration.
    await db.Database.EnsureDeletedAsync();
    Need(!await db.Database.CanConnectAsync(), "disposable LocalDB cleanup verified");
    Console.WriteLine("Only this run's generated LocalDB removed.");
}

static async Task BrowserRun(HttpClient client,Actor actor,string scope,string script,string output,Func<Task>? revokeRegions=null)
{
    using var process=new System.Diagnostics.Process{StartInfo=new("node")
    {RedirectStandardInput=true,RedirectStandardOutput=true,UseShellExecute=false,CreateNoWindow=true,
     StandardInputEncoding=new System.Text.UTF8Encoding(false),StandardOutputEncoding=new System.Text.UTF8Encoding(false)}}; // Node bridge is UTF-8, independent of the Windows console.
    var counter = new byte[8];
    BinaryPrimitives.WriteInt64BigEndian(counter,DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30);
    var digest=HMACSHA1.HashData(actor.Key,counter);
    var i=digest[^1]&15;
    var code=((BinaryPrimitives.ReadUInt32BigEndian(digest.AsSpan(i,4))&0x7fffffffu)%1_000_000)
        .ToString("D6",System.Globalization.CultureInfo.InvariantCulture);
    CryptographicOperations.ZeroMemory(digest);
    process.StartInfo.ArgumentList.Add(script);
    process.StartInfo.ArgumentList.Add(output);
    process.Start();
    using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(90));
    try
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{login=actor.Login,password=actor.Password,code,scope}));
        var revoked = false;
        while(await process.StandardOutput.ReadLineAsync(limit.Token) is {} line)
        {
            using var request=JsonDocument.Parse(line);
            var q=request.RootElement;
            var url=q.GetProperty("path").GetString()!;
            if(!url.StartsWith('/')||url.Contains("//")||url.Contains('\\'))throw new InvalidDataException();
            var method=q.GetProperty("method").GetString();
            if(q.TryGetProperty("revokeRegions",out var revoke)&&revoke.ValueKind==JsonValueKind.True)
            {
                Need(!revoked && revokeRegions is not null && method=="GET" &&
                    url=="/ui13/organization/manager/regions?directory","Exact fixture-only grant revocation");
                await revokeRegions!();
                revoked = true;
            }
            using var response=method=="GET"?await client.GetAsync(url,limit.Token):
                await client.PostAsync(url,new StringContent(q.GetProperty("body").GetString()!,
                    System.Text.Encoding.UTF8,"application/json"),limit.Token);
            var result=new { status=(int)response.StatusCode,type=response.Content.Headers.ContentType?.ToString(),
                csp=response.Headers.TryGetValues("Content-Security-Policy",out var c)?c.First():null,
                createCity=response.Headers.TryGetValues("X-Kafe2-City-Create",out var g)?g.First():null,
                body=Convert.ToBase64String(await response.Content.ReadAsByteArrayAsync(limit.Token)) };
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(result));
        }
        await process.WaitForExitAsync(limit.Token);
        if(process.ExitCode!=0) throw new InvalidOperationException("Chrome test failed: "+scope);
    }
    finally{if(!process.HasExited)process.Kill(entireProcessTree:true);}
}
static Actor Fresh() => new(Guid.NewGuid(), Guid.NewGuid().ToString("N").ToUpperInvariant(),
    Convert.ToHexString(RandomNumberGenerator.GetBytes(24)), RandomNumberGenerator.GetBytes(20));
static HttpClient Client(RegionFactory factory)
{
    var client = factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = true
    });
    client.DefaultRequestHeaders.Add("Origin", "https://localhost");
    return client;
}
static async Task SignIn(HttpClient client, string path, Actor actor)
{
    Span<byte> data = stackalloc byte[8];
    BinaryPrimitives.WriteInt64BigEndian(data, DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30);
    var digest = HMACSHA1.HashData(actor.Key,data);
    var index = digest[^1]&15;
    var code = ((BinaryPrimitives.ReadUInt32BigEndian(digest.AsSpan(index,4)) & 0x7fffffffu)%1_000_000)
        .ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    CryptographicOperations.ZeroMemory(digest);
    Need((await client.PostAsJsonAsync(path+"/signin",new { actor.Login, actor.Password, code })).StatusCode == HttpStatusCode.NoContent, "Synthetic sign in");
}
static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed record Actor(Guid Id, string Login, string Password, byte[] Key);
sealed class RegionFactory(string connection, IDataProtectionProvider protector, string contentRoot) : WebApplicationFactory<GoogleMapMarketGate>
{
    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(c => c.AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["NormalPortal:Enabled"] = "true",
            ["ConnectionStrings:NormalPortal"] = connection,
            ["NormalPublicDiscovery:Enabled"] = "false"
        }));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production").UseContentRoot(contentRoot);
        builder.ConfigureLogging(log => log.ClearProviders());
        builder.ConfigureServices(s => s.AddSingleton(protector));
    }
}

