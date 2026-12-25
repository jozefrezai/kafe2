using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Kafe2.Domain.Trading;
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
if (args.Contains("--owner-offer"))
{
    var hasFutureEnd = typeof(GoogleMapMarketGate).Assembly.GetType("Kafe2.Web.Ui13OwnerOperations", throwOnError: true)!
        .GetMethod("HasFutureOfferEnd", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
        .CreateDelegate<Func<DateOnly, TimeOnly, TimeOnly, DateTime, bool>>();
    var lastStart = new DateOnly(2026, 12, 31);
    var evening = new TimeOnly(20, 30);
    var end = new TimeOnly(1, 30);
    var cutoff = new DateTime(2027, 1, 1, 1, 30, 0);
    Need(hasFutureEnd(lastStart, evening, end, lastStart.ToDateTime(new TimeOnly(12, 0))), "Overnight offer later today");
    Need(hasFutureEnd(lastStart, evening, end, cutoff.AddTicks(-1)), "Overnight end crosses year");
    Need(!hasFutureEnd(lastStart, evening, end, cutoff), "Exclusive overnight end");
    Need(!hasFutureEnd(lastStart, end, evening, lastStart.ToDateTime(evening)), "Same-day end stays exclusive");
    Need(!hasFutureEnd(DateOnly.MaxValue, evening, end, cutoff), "Reject unrepresentable overnight end");
    Need(hasFutureEnd(DateOnly.MaxValue, end, evening, cutoff), "Same-day end on maximum date");
}

var name = "Kafe2_Demo_" + Guid.NewGuid().ToString("N")[..12];
var connection = $@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;Encrypt=True";
var options = new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options;
await using var db = new KafeDbContext(options);
Need(!await db.Database.CanConnectAsync(), "Only a fresh synthetic database may be used");

try
{
    await db.Database.MigrateAsync();
    var provider = new EphemeralDataProtectionProvider();
    var hashes = new PasswordHasher<KafeUser>();
    const string area = "/ui13/organization/owner";
    var city = new City { Id = Guid.NewGuid(), Name = "Synthetic city" };
    db.Add(city);
    var a = Fresh();
    var b = Fresh();
    var manager = Fresh();
    var ids = new Dictionary<Guid, Guid>();
    foreach (var actor in new[] { a, b, manager })
    {
        var user = new KafeUser { Id = actor.Id, UserName = actor.Login, NormalizedUserName = actor.Login,
            TwoFactorEnabled = true, SecurityStamp = Guid.NewGuid().ToString("N") };
        user.PasswordHash = hashes.HashPassword(user, actor.Password);
        db.Add(user);
        if (actor == manager)
        {
            const string key = "Branch.Admission";
            if (!await db.Set<Permission>().AnyAsync(x => x.Key == key)) db.Add(new Permission { Key = key });
            var role = new IdentityRole<Guid> { Id = Guid.NewGuid() };
            db.AddRange(role, new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = user.Id, RoleId = role.Id, CityId = city.Id },
                new RolePermission { RoleId = role.Id, PermissionKey = key });
        }
        else
        {
            var business = new Business { Id = Guid.NewGuid(), OwnerId = user.Id, Type = VenueType.Cafe };
            var review = actor == b ? ReviewState.Accepted : ReviewState.Pending;
            var branch = new Branch { Id = Guid.NewGuid(), BusinessId = business.Id, CityId = city.Id,
                Name = actor == a ? "Cafe A" : "Cafe B", OwnerAcceptance = ReviewState.Accepted,
                Latitude = 28m, Longitude = 50m, BusinessReview = review, MapReview = review };
            ids.Add(actor.Id, branch.Id);
            db.AddRange(business, branch);
        }
        await db.SaveChangesAsync();
        var secret = OrganizationSessions.ProtectProvisionedSecret(provider, actor.Id, actor.Key);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
            VALUES ({actor.Id},{secret},-1,0)
            """);
    }

    if (args is ["--customer-route"])
    {
        var branch = ids[b.Id];
        var offer = Guid.NewGuid();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
            TimeZoneInfo.FindSystemTimeZoneById(city.TimeZoneId)).DateTime);
        db.Add(new BranchOffer { Id = offer, BranchId = branch, DraftedById = b.Id,
            DiscountBasisPoints = 2000, FirstLocalDate = today.AddDays(-1), LastLocalDate = today.AddDays(2),
            StartsAtLocal = TimeOnly.MinValue, EndsAtLocal = new TimeOnly(23,59,59), QuotaPerWindow = 10,
            OwnerApproval = ReviewState.Accepted, ManagerApproval = ReviewState.Accepted });
        var otherCity = new City { Id=Guid.NewGuid(),Name="Synthetic other city" };
        var otherBusiness = new Business { Id=Guid.NewGuid(),OwnerId=b.Id,Type=VenueType.Cafe };
        var foreign = new Branch { Id=Guid.NewGuid(),CityId=otherCity.Id,BusinessId=otherBusiness.Id,Name="Other City Cafe",
            BusinessReview=ReviewState.Accepted,OwnerAcceptance=ReviewState.Accepted,MapReview=ReviewState.Accepted,
            Latitude=29m,Longitude=51m };
        var foreignOffer=Guid.NewGuid();
        var hiddenOffer=Guid.NewGuid();
        var ended=Guid.NewGuid();
        db.AddRange(otherCity,otherBusiness,foreign,Offer(foreignOffer,foreign.Id,today.AddDays(-1),today.AddDays(2)),
            Offer(hiddenOffer,ids[a.Id],today.AddDays(-1),today.AddDays(2)),Offer(ended,branch,today.AddDays(-2),today.AddDays(-1)));
        await db.SaveChangesAsync();
        var search = new PublicOfferSearch(db, TimeProvider.System);
        Need((await search.BrowseAsync(new OfferSearch(city.Id, null, OfferSort.Name, null, null))).Single().OfferId == offer,
            "Eligible public offer required");
        await using var host = new CustomerRouteHost(connection, provider, city.Id);
        using var owner = Client(host);
        using var guest = Client(host);
        await using(var off=new CustomerRouteHost(connection,provider))
        using(var disabled=Client(off)){
            using var disabledListing=await disabled.GetAsync("/api/discovery");
            var disabledJson=await disabledListing.Content.ReadFromJsonAsync<JsonElement>();
            Need(disabledListing.IsSuccessStatusCode&&!disabledJson.GetProperty("preview").GetBoolean()&&
                 !disabledJson.GetProperty("catalogEnabled").GetBoolean()&&disabledJson.GetProperty("offers").GetArrayLength()==0 &&
                (await disabled.GetAsync($"/api/discovery/branch/{branch}?offerId={offer}")).StatusCode==HttpStatusCode.NotFound,
                "Disabled gate stays dark despite normal portal connection");
        }
        await using(var invalid=new CustomerRouteHost(connection,provider,Guid.NewGuid()))
        using(var unknown=Client(invalid)){
            var payload=await unknown.GetFromJsonAsync<JsonElement>("/api/discovery");
            Need(!payload.GetProperty("catalogEnabled").GetBoolean()&&payload.GetProperty("offers").GetArrayLength()==0 &&
                (await unknown.GetAsync($"/api/discovery/branch/{branch}?offerId={offer}")).StatusCode==HttpStatusCode.NotFound,
                "Unknown configured city stays dark");
        }
        var all=await guest.GetFromJsonAsync<JsonElement>("/api/discovery");
        Need(!all.GetProperty("preview").GetBoolean() && all.GetProperty("catalogEnabled").GetBoolean() &&
            all.GetProperty("offers").EnumerateArray().Single().GetProperty("branchId").GetGuid()==branch,
            "Only eligible approved branch of configured city appears");
        foreach(var url in new[]{
            $"/api/discovery/branch/{foreign.Id}?offerId={foreignOffer}",
            $"/api/discovery/branch/{ids[a.Id]}?offerId={hiddenOffer}",
            $"/api/discovery/branch/{branch}?offerId={foreignOffer}",
            $"/api/discovery/branch/{branch}?offerId={ended}",
            "/api/discovery/preview/session" })
            Need((await guest.GetAsync(url)).StatusCode==HttpStatusCode.NotFound,"Private/cross-city or preview route must remain unavailable");
        Need((await guest.GetAsync($"/api/discovery/branch/{branch}?offerId={offer}&date={today.AddDays(7):yyyy-MM-dd}")).StatusCode ==
            HttpStatusCode.BadRequest,"Dates outside seven local days rejected");
        Console.WriteLine("PASS default-off and unknown city, city/branch/offer scope, expired offer, ordinary path without preview");
        await SignIn(owner, area, b);
        var path = area + "/branches/" + branch;
        using var create = await owner.PostAsJsonAsync(path + "/menu-drafts",
            new OwnerMenuDraft("Drinks", "Tea06", "Cup", 500000, 5, 10, null));
        create.EnsureSuccessStatusCode();
        var itemId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("itemId").GetGuid();
        var passed = true;
        foreach (var phase in new[] { "draft", "published", "withdrawn" })
        {
            var visible = phase == "published";
            if (phase != "draft")
            {
                using var change = await owner.PostAsJsonAsync(path + "/menu-publication/" + itemId, new { publish = visible });
                change.EnsureSuccessStatusCode();
                Need((await change.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("changed").GetBoolean(), "Publication transition");
            }
            var menuRead = await new VersionedMenuPrices(db, TimeProvider.System).PublicMenuAsync(branch);
            Need(visible ? menuRead.Count == 1 && menuRead[0].ItemId == itemId && menuRead[0].InStock : menuRead.Count == 0, "Public projection");
            var listing = await guest.GetFromJsonAsync<JsonElement>("/api/discovery?q=Cafe%20B&sort=name");
            var listed = listing.GetProperty("offers").EnumerateArray().Any(x => x.GetProperty("branchId").GetGuid() == branch);
            using var detail = await guest.GetAsync($"/api/discovery/branch/{branch}?offerId={offer}&party=2");
            var payload = await detail.Content.ReadFromJsonAsync<JsonElement>();
            var publicMenu = payload.GetProperty("menu").EnumerateArray().ToArray();
            var shown = publicMenu.Any(x=>x.GetProperty("name").GetString()=="Tea06");
            Need(detail.IsSuccessStatusCode && detail.Headers.CacheControl is {NoStore:true} && !detail.Headers.Contains("Set-Cookie") &&
                !payload.GetProperty("preview").GetBoolean() && payload.GetProperty("catalogEnabled").GetBoolean() &&
                payload.GetProperty("catalogOnly").GetBoolean() &&
                payload.GetProperty("slots").GetArrayLength()==0 && publicMenu.Length==(visible?1:0),
                "Ordinary response has no cookie, preview or slots; published menu only");
            if(visible)
            {
                Need(publicMenu[0].EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(
                    new[]{"categoryName","inStock","name","priceRial","size","variantId"}) &&
                    publicMenu[0].GetProperty("priceRial").GetInt64()==500000 &&
                    publicMenu[0].GetProperty("categoryName").GetString()=="Drinks",
                    "Exact limited menu DTO with owner's category name and stored Rial amount");
            }
            Console.WriteLine($"{phase}: public reader={menuRead.Count}, listing={listed}, preview={listing.GetProperty("preview")}, detail={(int)detail.StatusCode}, HTTP item={shown}");
            passed &= listed && detail.IsSuccessStatusCode && shown == visible;
            foreach(var width in new[]{390,1366}) await OwnerBrowser.Run(guest, width, phase);
        }
        // Additional category/ordering regression in this same fresh Windows-only synthetic catalog.
        // The original owner publication/withdrawal browser scenario above remains unchanged.
        var drinks = await db.Set<MenuCategory>().AsNoTracking().SingleAsync(x => x.BranchId == branch && x.Name == "Drinks");
        const string visibleCategoryName = "Cold <b>literal</b>";
        var cold = new MenuCategory { Id = Guid.NewGuid(), BranchId = branch, Name = visibleCategoryName };
        var hiddenCategory = new MenuCategory { Id = Guid.NewGuid(), BranchId = branch, Name = "Draft-only category" };
        var futureCategory = new MenuCategory { Id = Guid.NewGuid(), BranchId = branch, Name = "Future-price-only category" };
        var foreignCategory = new MenuCategory { Id = Guid.NewGuid(), BranchId = foreign.Id, Name = "Drinks" };
        var foreignOnly = new MenuCategory { Id = Guid.NewGuid(), BranchId = foreign.Id, Name = "Foreign-only category" };
        db.AddRange(cold, hiddenCategory, futureCategory, foreignCategory, foreignOnly);
        var now = DateTimeOffset.UtcNow;
        var categoryByVariant = new Dictionary<Guid,string>();
        var expectedCurrentPrice = new Dictionary<Guid,long>();
        var approvedInBranch = 0;
        for (var i = 0; i < 42; i++)
        {
            var group = i % 2 == 0 ? drinks : cold;
            // Same name and size on two different items exercises the existing final variant-id sort.
            var nameKey = i < 2 ? "A tie" : $"B item {i:D2}";
            var id = AddSyntheticVariant(branch, group, nameKey, true, now.AddMinutes(-5), i == 0 ? 0 : null, 123_400 + i);
            if (i == 0)
            {
                // An expired, current and future revision on the same variant must not duplicate or overwrite the row.
                var currentRevision = db.ChangeTracker.Entries<MenuVariantPrice>().Single(x => x.Entity.VariantId == id).Entity;
                currentRevision.EffectiveUntilUtc = now.AddDays(1);
                db.AddRange(new MenuVariantPrice { Id = Guid.NewGuid(), VariantId = id,
                    EffectiveFromUtc = now.AddHours(-1), EffectiveUntilUtc = currentRevision.EffectiveFromUtc, PriceRial = 10 },
                    new MenuVariantPrice { Id = Guid.NewGuid(), VariantId = id,
                    EffectiveFromUtc = currentRevision.EffectiveUntilUtc.Value, PriceRial = 999_999 });
            }
            categoryByVariant[id] = group.Name;
            expectedCurrentPrice[id] = 123_400 + i;
            approvedInBranch++;
        }
        var draftOnly = AddSyntheticVariant(branch, hiddenCategory, "000 hidden", false, now.AddMinutes(-5), 1, 200_000);
        var futureOnly = AddSyntheticVariant(branch, futureCategory, "000 future", true, now.AddDays(1), 1, 250_000);
        var foreignA = AddSyntheticVariant(foreign.Id, foreignCategory, "000 foreign same category name", true, now.AddMinutes(-5), 1, 100_000);
        var foreignB = AddSyntheticVariant(foreign.Id, foreignOnly, "000 foreign category name", true, now.AddMinutes(-5), 1, 100_000);
        await db.SaveChangesAsync();
        var legacy = await new VersionedMenuPrices(db, TimeProvider.System).PublicMenuAsync(branch);
        Need(legacy.Count == approvedInBranch, "Exactly 42 eligible variants before normal catalog cap");
        using (var categorized = await guest.GetAsync($"/api/discovery/branch/{branch}?offerId={offer}"))
        {
            var payload = await categorized.Content.ReadFromJsonAsync<JsonElement>();
            var rows = payload.GetProperty("menu").EnumerateArray().ToArray();
            Need(categorized.IsSuccessStatusCode && categorized.Headers.CacheControl is { NoStore: true } &&
                !categorized.Headers.Contains("Set-Cookie") && !payload.GetProperty("preview").GetBoolean() &&
                payload.GetProperty("catalogOnly").GetBoolean() && payload.GetProperty("slots").GetArrayLength()==0,
                "Categorization does not change ordinary route flags or cache/auth side effects");
            Need(rows.Length == 40 && rows.Select(r=>r.GetProperty("variantId").GetGuid()).SequenceEqual(legacy.Take(40).Select(x=>x.VariantId)),
                "Preserve exactly the previous ordered 40-item window, including the name/size tie");
            foreach (var (row, before) in rows.Zip(legacy.Take(40)))
            {
                var id = row.GetProperty("variantId").GetGuid();
                Need(row.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(
                    new[]{"categoryName","inStock","name","priceRial","size","variantId"}) &&
                    row.GetProperty("categoryName").GetString()==categoryByVariant[id] &&
                    row.GetProperty("priceRial").GetInt64()==expectedCurrentPrice[id] &&
                    row.GetProperty("priceRial").GetInt64()==before.PriceRial &&
                    row.GetProperty("name").GetString()==before.Name && row.GetProperty("size").GetString()==before.Size &&
                    row.GetProperty("inStock").GetBoolean()==before.InStock,
                    "Only matching public category name is added to each unchanged ordinary row");
            }
            Need(rows.Any(x=>x.GetProperty("categoryName").GetString()==visibleCategoryName) &&
                rows.Any(x=>x.GetProperty("categoryName").GetString()=="Drinks") &&
                rows.Any(x=>!x.GetProperty("inStock").GetBoolean()) &&
                rows.All(x=>x.GetProperty("variantId").GetGuid()!=draftOnly && x.GetProperty("variantId").GetGuid()!=futureOnly &&
                    x.GetProperty("variantId").GetGuid()!=foreignA && x.GetProperty("variantId").GetGuid()!=foreignB),
                "Literal categories retained; zero stock remains visible; draft, future and foreign variants excluded");
        }
        Need((await guest.GetAsync($"/api/discovery/branch/{foreign.Id}?offerId={foreignOffer}")).StatusCode==HttpStatusCode.NotFound,
            "Foreign category-bearing branch stays out of configured-city scope");
        Console.WriteLine("PASS category name, scope, effective price, original order/cap and exact limited DTO");

        Guid AddSyntheticVariant(Guid ownerBranch, MenuCategory group, string nameKey, bool active,
            DateTimeOffset startsUtc, int? stock, long amount)
        {
            var item = new MenuItem { Id = Guid.NewGuid(), BranchId = ownerBranch, CategoryId = group.Id,
                IsActive = active, Kind = MenuItemKind.Product, Name = nameKey };
            var variant = new MenuVariant { Id = Guid.NewGuid(), BranchId = ownerBranch, ItemId = item.Id,
                SizeName = "Cup", StockOnHand = stock };
            db.AddRange(item, variant, new MenuVariantPrice { Id = Guid.NewGuid(), VariantId = variant.Id,
                EffectiveFromUtc = startsUtc, PriceRial = amount });
            return variant.Id;
        }
        Console.WriteLine(passed ? "HTTP transitions verified" : "FAIL customer discovery must expose an eligible branch and show the item only while published");
        Environment.ExitCode = passed ? 0 : 2;
        return;

        BranchOffer Offer(Guid id,Guid branchId,DateOnly first,DateOnly last) => new(){
            Id=id,BranchId=branchId,DraftedById=b.Id,DiscountBasisPoints=2000,FirstLocalDate=first,LastLocalDate=last,
            StartsAtLocal=TimeOnly.MinValue,EndsAtLocal=new TimeOnly(23,59,59),QuotaPerWindow=10,
            OwnerApproval=ReviewState.Accepted,ManagerApproval=ReviewState.Accepted
        };
    }

    await using var app = new OwnerFactory(connection, provider);
    using var anon = Client(app);
    Need((await anon.GetStringAsync("/owner/login")).Contains("ui13-organization.js"), "Owner page");
    // Assert the exact predicate used before UseStaticFiles in AuthorizedClientAcceptance,
    // separately from the ordinary Production TestServer transport below.
    var routeGate = typeof(GoogleMapMarketGate).Assembly.GetType("Kafe2.Web.Ui13OrganizationPortal", throwOnError: true)!
        .GetMethod("IsBrowserRoute", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    bool InProof(string value) => (bool)routeGate.Invoke(null, new object[] { new Microsoft.AspNetCore.Http.PathString(value) })!;
    foreach (var script in new[] { "/ui13-owner-operations.js", "/ui13-owner-plan-readonly.js" })
    {
        Need(InProof(script), "Owner import accepted by actual guarded route predicate");
        foreach (var adjacent in new[] { script + ".bak", script + ".map", "/nested" + script, script.ToUpperInvariant() })
            Need(!InProof(adjacent), "Unknown or neighboring script stays guarded");
        using var asset = await anon.GetAsync(script);
        Need(asset.IsSuccessStatusCode &&
             asset.Content.Headers.ContentType?.MediaType is "application/javascript" or "text/javascript" &&
             (await asset.Content.ReadAsStringAsync()).Length > 100, "Ordinary host serves bundled JavaScript");
    }
    Need(InProof("/ui13-organization.js") && InProof("/ui13-marketer-operations.js") &&
         InProof("/ui13-manager-ratings.js") && InProof("/ui13-manager-no-show-refunds.js") &&
         !InProof("/ui13-organization.html") && !InProof("/ops.html") && !InProof("/ops.js"),
        "Guard admits existing role assets without exposing raw shell or sandbox files");
    Console.WriteLine("PASS exact guarded owner import predicate, adjacent denial, ordinary static JavaScript MIME/content");
    const string theme = "/ui13-ocean.css";
    Need(InProof(theme) && !InProof(theme + ".bak") && !InProof("/nested" + theme) &&
         !InProof(theme.ToUpperInvariant()), "Only the exact shared role theme asset is allowed");
    Need((await anon.GetStringAsync("/typography.css")).Contains(theme + "?v=1", StringComparison.Ordinal),
        "Role typography actually imports the theme");
    using (var css = await anon.GetAsync(theme + "?v=1"))
    {
        Need(css.IsSuccessStatusCode && css.Content.Headers.ContentType?.MediaType == "text/css" &&
             (await css.Content.ReadAsStringAsync()).Contains(".ops-form", StringComparison.Ordinal),
             "Ordinary host serves the intended CSS through the cache-busted URL");
    }
    Console.WriteLine("PASS exact guarded role theme CSS, adjacent denial, transitive import and MIME");
    Need((await anon.GetAsync(area+"/branches")).StatusCode == HttpStatusCode.Unauthorized, "Anonymous access");
    Console.WriteLine("PASS /owner/login 200, anonymous branches 401");
    using var admin = Client(app);
    await SignIn(admin, "/ui13/organization/manager", manager);
    if (args.Contains("--browser")) await OwnerBrowser.Run(admin, 390, "manager");
    var seat = new OwnerSeat("T1", 4, 2, 60, 100000);
    var menu = new OwnerMenuDraft("Drinks", "Tea", "Cup", 500000, 5, 10, null);
    foreach (var actor in new[] { a, b })
    {
        using var client = Client(app);
        await SignIn(client, area, actor);
        var own = ids[actor.Id];
        var other = ids[actor == a ? b.Id : a.Id];
        var list = await client.GetFromJsonAsync<JsonElement>(area+"/branches");
        Need(list.EnumerateArray().Single().GetProperty("id").GetGuid() == own, "Branch isolation");
        var profile = await client.GetFromJsonAsync<JsonElement>(area+"/branches/"+own);
        Need(profile.GetProperty("isPublic").GetBoolean() == (actor == b), "Initial visibility");
        Need((await client.GetAsync(area+"/branches/"+other)).StatusCode == HttpStatusCode.NotFound, "Foreign profile");
        foreach (var (suffix, valid, invalid) in new (string, object, object)[] {
            ("seats", seat, seat with { OnlineSeats = 5 }),
            ("menu-drafts", menu, menu with { PriceRial = -1 })
        })
        {
            string Url(Guid id) => $"{area}/branches/{id}/{suffix}";
            async Task<int> Post(HttpClient caller, Guid id, object body)
            {
                using var response = await caller.PostAsJsonAsync(Url(id), body);
                if (response.IsSuccessStatusCode)
                {
                    var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
                    Need(payload.GetProperty(suffix == "seats" ? "seatId" : "itemId").GetGuid() != Guid.Empty, "Created ID");
                    if (suffix != "seats") Need(!payload.GetProperty("published").GetBoolean(), "Draft response");
                }
                return (int)response.StatusCode;
            }
            Need(await Post(anon, own, valid) == 401, "Anonymous");
            Need(await Post(admin, own, valid) == 401, "Manager");
            Need(await Post(client, other, valid) == 404, "Peer");
            client.DefaultRequestHeaders.Remove("Origin");
            Need(await Post(client, own, valid) == 403, "Missing origin");
            client.DefaultRequestHeaders.Add("Origin", "https://localhost");
            Need(await Post(client, own, invalid) == 400, "Validation");
            var pair = await Task.WhenAll(Post(client, own, valid), Post(client, own, valid));
            Need(pair.Order().SequenceEqual(new[] { 200, 409 }), "Concurrent results "+string.Join(",", pair));
            Need(await Post(client, own, valid) == 409, "Repeat");
            Console.WriteLine($"PASS {(actor == a ? "A" : "B")} {suffix} anonymous/manager 401 peer 404 origin 403 invalid 400 concurrent 200+409 repeat 409");
        }
        var table = await db.SeatResources.SingleAsync(x => x.BranchId == own);
        var item = await db.Set<MenuItem>().SingleAsync(x => x.BranchId == own);
        var variant = await db.Set<MenuVariant>().SingleAsync(x => x.ItemId == item.Id && x.BranchId == own);
        var price = await db.Set<MenuVariantPrice>().SingleAsync(x => x.VariantId == variant.Id);
        Need(table.Label == seat.Label && table.OnlineSeats == 2 && table.MinimumRial == 100000 &&
            item.Name == menu.Title && !item.IsActive && variant.StockOnHand == 10 && price.PriceRial == menu.PriceRial, "Persistence");
        Need(await db.Set<AuditRecord>().CountAsync(x => x.ActorId == actor.Id && x.BranchId == own &&
            ((x.TargetId == table.Id && x.Action == "SeatResourceCreated") ||
             (x.TargetId == item.Id && x.Action == "MenuItemDrafted"))) == 2, "Audit");
        Need((await new PublicBranchReader(db).FindAsync(own) != null) == (actor == b), "Branch public state");
        Need((await new VersionedMenuPrices(db, TimeProvider.System).PublicMenuAsync(own)).Count == 0, "Draft visibility");
        Console.WriteLine($"PASS persisted seat and inactive priced variant, two audits, public branch={actor == b}, public menu empty");
        var publication = area + "/branches/" + own + "/menu-publication";
        var peerPublication = area + "/branches/" + other + "/menu-publication";
        var publish = new { publish = true };
        var target = publication + "/" + item.Id;
        var reader = new VersionedMenuPrices(db, TimeProvider.System);
        foreach (var (caller, url, code) in new[] { (anon, publication, 401), (admin, publication, 401), (client, peerPublication, 404) })
        {
            Need((int)(await caller.GetAsync(url)).StatusCode == code, "Menu list scope");
            Need((int)(await caller.PostAsJsonAsync(url + "/" + item.Id, publish)).StatusCode == code, "Publish scope");
        }
        client.DefaultRequestHeaders.Remove("Origin");
        Need((await client.PostAsJsonAsync(target, publish)).StatusCode == HttpStatusCode.Forbidden, "Publish origin");
        client.DefaultRequestHeaders.Add("Origin", "https://localhost");
        Need((await client.PostAsJsonAsync(target, new {})).StatusCode == HttpStatusCode.BadRequest, "Missing intention");
        if (actor == a)
        {
            Need((await client.PostAsJsonAsync(target, publish)).StatusCode == HttpStatusCode.Conflict, "Pending branch");
            Need(!await db.Set<MenuItem>().AnyAsync(x => x.Id == item.Id && x.IsActive) &&
                !await db.Set<AuditRecord>().AnyAsync(x => x.TargetId == item.Id && x.Action == "MenuItemPublished"), "Pending mutated");
            Console.WriteLine("PASS pending branch 409, inactive and no publish audit");
        }
        else
        {
            var peerItem = await db.Set<MenuItem>().Where(x => x.BranchId == other && x.Name == "Tea").Select(x => x.Id).SingleAsync();
            Need((await client.PostAsJsonAsync(publication + "/" + peerItem, publish)).StatusCode == HttpStatusCode.NotFound, "Peer item");
            var incomplete = new MenuItem { Id = Guid.NewGuid(), BranchId = own, Name = "Incomplete",
                CategoryId = item.CategoryId, Kind = MenuItemKind.Product, IsActive = false, Ingredients = "" };
            db.Add(incomplete);
            await db.SaveChangesAsync();
            Need((await client.PostAsJsonAsync(publication + "/" + incomplete.Id, publish)).StatusCode == HttpStatusCode.Conflict, "Missing price");
            // The owner loaded an eligible draft before the manager suspended the branch.
            var beforeSuspend = await client.GetFromJsonAsync<JsonElement>(publication);
            Need(beforeSuspend.GetProperty("isPublic").GetBoolean() &&
                beforeSuspend.GetProperty("items").EnumerateArray().Any(row =>
                    row.GetProperty("id").GetGuid() == item.Id && !row.GetProperty("isActive").GetBoolean()),
                "Expected a public branch with the priced draft");
            async Task SetSuspension(bool suspended)
            {
                using var transition = await admin.PostAsJsonAsync("/ui13/organization/manager/admission/" + own + "/suspension",
                    new { suspended, expectedSuspended = !suspended, reason = suspended ? "temporary-review" : "operations-resumed" });
                Need(transition.StatusCode == HttpStatusCode.OK &&
                    (await transition.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString() == "changed",
                    "Manager suspension transition");
            }
            await SetSuspension(true);
            using var blockedPublish = await client.PostAsJsonAsync(target, publish);
            Need(blockedPublish.StatusCode == HttpStatusCode.Conflict &&
                (await blockedPublish.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reason").GetString() == "branch",
                "Suspension must block publication from the earlier owner view");
            Need(await db.Set<MenuItem>().AnyAsync(x => x.Id == item.Id && !x.IsActive) &&
                !await db.Set<AuditRecord>().AnyAsync(x => x.TargetId == item.Id && x.Action == "MenuItemPublished") &&
                (await reader.PublicMenuAsync(own)).Count == 0, "Suspended draft changed or became visible");
            await SetSuspension(false);
            // Publish the same draft with the same owner session after resumption.
            foreach (var active in new[] { true, false })
            {
                foreach (var change in new[] { true, false })
                {
                    using var result = await client.PostAsJsonAsync(target, new { publish = active });
                    Need(result.StatusCode == HttpStatusCode.OK &&
                        (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("changed").GetBoolean() == change, "Publication replay");
                }
                var visible = await reader.PublicMenuAsync(own);
                Need(active ? visible.Count == 1 && visible[0].ItemId == item.Id && visible[0].PriceRial == 500000 &&
                    visible[0].InStock : visible.Count == 0, "Public projection");
                var action = active ? "MenuItemPublished" : "MenuItemUnpublished";
                Need(await db.Set<AuditRecord>().CountAsync(x => x.ActorId == actor.Id && x.BranchId == own &&
                    x.TargetId == item.Id && x.Action == action) == 1, "Publication audit");
            }
            Console.WriteLine("PASS peer item 404, unpriced 409, public reader 0 -> 1 priced in stock -> 0, replays and audits");
        }
        Console.WriteLine("PASS publication list and writes anonymous/manager 401 peer 404 origin 403 missing intent 400");
        var blocks = area + "/branches/" + own + "/table-blocks";
        var foreign = area + "/branches/" + other + "/table-blocks";
        var schedule = await client.GetFromJsonAsync<JsonElement>(blocks);
        var tomorrow = schedule.GetProperty("days")[1].Deserialize<DateOnly>();
        if (args.Contains("--owner-offer"))
        {
            var urlOffer = area + "/branches/" + own + "/offers";
            var payload = new { first = tomorrow, last = tomorrow, start = "11:00:00", end = "12:00:00", percent = 10m, quota = 3 };
            Need((await client.GetFromJsonAsync<JsonElement>(urlOffer)).GetProperty("minimumPercent").GetDecimal() == 10m, "Offer floor");
            Need((await anon.PostAsJsonAsync(urlOffer, payload)).StatusCode == HttpStatusCode.Unauthorized &&
                 (await client.PostAsJsonAsync(area + "/branches/" + other + "/offers", payload)).StatusCode == HttpStatusCode.NotFound, "Offer isolation");
            foreach (var rate in new[] { 9.99m, 100.01m, 10.001m, 10m, 100m })
            {
                using var res = await client.PostAsJsonAsync(urlOffer, payload with { percent = rate });
                Need(res.StatusCode == (rate is 10m or 100m ? HttpStatusCode.OK : HttpStatusCode.BadRequest), "Offer rate " + rate);
            }
            Need(await db.Set<BranchOffer>().CountAsync(o => o.BranchId == own && o.DraftedById == actor.Id &&
                o.ManagerApproval == ReviewState.Pending && o.OwnerApproval == ReviewState.Accepted &&
                (o.DiscountBasisPoints == 1000 || o.DiscountBasisPoints == 10000)) == 2, "Pending owner submissions");
            await OwnerBrowser.Run(client, actor == a ? 390 : 1366, "owner-offer");
            if (actor == b)
            {
                const string floorUrl = "/ui13/organization/manager/offer-floor";
                Need((await anon.GetAsync(floorUrl)).StatusCode == HttpStatusCode.Unauthorized &&
                    (await client.GetAsync(floorUrl)).StatusCode == HttpStatusCode.Unauthorized &&
                    (await admin.GetAsync(floorUrl)).StatusCode == HttpStatusCode.Forbidden, "Global floor scope isolation");
                const string permission = GlobalOfferFloor.Permission;
                if (!await db.Set<Permission>().AnyAsync(x => x.Key == permission)) db.Add(new Permission { Key = permission });
                var global = new IdentityRole<Guid> { Id = Guid.NewGuid() };
                db.AddRange(global, new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = manager.Id, RoleId = global.Id },
                    new RolePermission { RoleId = global.Id, PermissionKey = permission });
                await db.SaveChangesAsync();
                var initial = await admin.GetFromJsonAsync<JsonElement>(floorUrl);
                Need(initial.GetProperty("revision").GetInt32() == 0 && initial.GetProperty("minimumPercent").GetDecimal() == 10m, "Default global floor");
                var update = new { requestId = Guid.NewGuid(), expectedRevision = 0, minimumPercent = 12.75m };
                using var changed = await admin.PostAsJsonAsync(floorUrl, update);
                Need(changed.StatusCode == HttpStatusCode.OK, "Global floor update");
                using var replayed = await admin.PostAsJsonAsync(floorUrl, update);
                Need(replayed.StatusCode == HttpStatusCode.OK && (await replayed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString() == "replayed", "Global floor replay");
                Need((await admin.PostAsJsonAsync(floorUrl, update with { requestId = Guid.NewGuid() })).StatusCode == HttpStatusCode.Conflict &&
                    (await admin.PostAsJsonAsync(floorUrl, update with { minimumPercent = 15m })).StatusCode == HttpStatusCode.Conflict, "Stale and changed request conflict");
                Need((await client.GetFromJsonAsync<JsonElement>(urlOffer)).GetProperty("minimumPercent").GetDecimal() == 12.75m, "Owner sees new floor");
                Need((await client.PostAsJsonAsync(urlOffer, payload with { percent = 12.74m })).StatusCode == HttpStatusCode.BadRequest &&
                     (await client.PostAsJsonAsync(urlOffer, payload with { percent = 12.75m })).StatusCode == HttpStatusCode.OK, "Owner cannot submit below updated floor");
                Need(await db.Set<BranchOffer>().CountAsync(o => o.BranchId == own && o.DiscountBasisPoints == 1000 &&
                    o.ManagerApproval == ReviewState.Pending) == 1, "Prior pending offer is not rewritten");
                Console.WriteLine("PASS manager floor authorization, update/replay/conflict, new owner floor and unchanged prior offer");
            }
        }
        var begins = new DateTimeOffset(tomorrow.ToDateTime(new TimeOnly(12,0)), TimeSpan.FromMinutes(210)).ToUniversalTime();
        var customer = new KafeUser { Id = Guid.NewGuid() };
        var booking = new Booking { Id = Guid.NewGuid(), CustomerId = customer.Id, BranchId = own, SeatResourceId = table.Id,
            StartsUtc = begins, VisitEndsUtc = begins.AddMinutes(30), BlocksUntilUtc = begins.AddMinutes(40),
            PartySize = 2, State = BookingState.Confirmed };
        db.AddRange(customer, booking);
        await db.SaveChangesAsync();
        var request = new { seatId = table.Id, day = tomorrow, start = "13:00:00", end = "14:00:00" };
        foreach (var (caller, url, code) in new[] { (anon, blocks, 401), (admin, blocks, 401), (client, foreign, 404) })
        {
            Need((int)(await caller.GetAsync(url)).StatusCode == code, "Schedule read isolation");
            Need((int)(await caller.PostAsJsonAsync(url, request)).StatusCode == code, "Schedule write isolation");
        }
        foreach (var (start, end, code) in new[] { ("12:00:00", "12:10:00",409), ("12:30:00","12:35:00",409),
            ("13:00:00","12:00:00",400), ("13:00:00","13:00:00",400) })
            Need((int)(await client.PostAsJsonAsync(blocks, request with { start = start, end = end })).StatusCode == code, "Calendar refusal");
        Need((await client.PostAsJsonAsync(blocks, new { request.seatId, request.day, request.end })).StatusCode ==
            HttpStatusCode.BadRequest, "Missing start must not default to midnight");
        Need((await client.PostAsJsonAsync(blocks, request with { day = tomorrow.AddDays(7) })).StatusCode ==
            HttpStatusCode.BadRequest, "Outside scheduling horizon");
        client.DefaultRequestHeaders.Remove("Origin");
        Need((await client.PostAsJsonAsync(blocks, request)).StatusCode == HttpStatusCode.Forbidden, "Calendar origin");
        client.DefaultRequestHeaders.Add("Origin", "https://localhost");
        if (actor == b)
        {
            var peerSeat = await db.SeatResources.Where(x => x.BranchId == other && x.Label == "T1").Select(x => x.Id).SingleAsync();
            Need((await client.PostAsJsonAsync(blocks, request with { seatId = peerSeat })).StatusCode == HttpStatusCode.NotFound, "Foreign seat");
            Console.WriteLine("PASS foreign seat on own branch 404");
        }
        Console.WriteLine("PASS missing start and outside horizon 400, missing origin 403");
        var race = await Task.WhenAll(client.PostAsJsonAsync(blocks, request), client.PostAsJsonAsync(blocks, request));
        Need(race.Select(x => (int)x.StatusCode).Order().SequenceEqual(new[] {200,409}), "Overlapping blocks");
        Need(await db.Set<BranchClosure>().AnyAsync(x => x.BranchId == own && x.SeatResourceId == table.Id &&
            x.StartsUtc == begins.AddHours(1) && x.EndsUtc == begins.AddHours(2)), "Local conversion");
        Console.WriteLine("PASS calendar read/write anonymous manager 401 peer 404, booking and cleanup 409, invalid 400, race 200+409, UTC conversion");
        if (args.Contains("--owner-imports"))
            await OwnerBrowser.Run(client, actor == a ? 390 : 1366, "owner-imports");
        if (args.Contains("--browser"))
        {
            await OwnerBrowser.Run(client, actor == a ? 390 : 1366, "owner");
            Need(await db.SeatResources.AnyAsync(x => x.BranchId == own && x.Label == "پنجره" && x.OnlineSeats == 2 && x.Seats == 4), "Browser seat");
            var browserItem = await db.Set<MenuItem>().SingleAsync(x => x.BranchId == own && x.Name == "قهوه");
            Need(browserItem.IsActive == (actor == b) && await (from v in db.Set<MenuVariant>() join p in db.Set<MenuVariantPrice>()
                on v.Id equals p.VariantId where v.ItemId == browserItem.Id && v.StockOnHand == 8 && p.PriceRial == 650000 select p.Id).AnyAsync(), "Browser draft");
            var projected = await reader.PublicMenuAsync(own);
            Need(actor == a ? projected.Count == 0 : projected.Count == 1 && projected[0].ItemId == browserItem.Id &&
                projected[0].PriceRial == 650000 && projected[0].InStock, "Browser publication");
            Console.WriteLine($"PASS Chrome owner publication, public reader count={projected.Count}");
        }
        var expected = args.Contains("--browser") ? 2 : 1;
        Need(await db.Set<BranchClosure>().CountAsync(x => x.BranchId == own) == expected &&
            await db.Set<AuditRecord>().CountAsync(x => x.ActorId == actor.Id && x.BranchId == own &&
                x.Action == "CapacityClosureRecorded") == expected, "Closure audit");
        var preserved = await db.Bookings.AsNoTracking().SingleAsync(x => x.BranchId == own);
        Need(preserved.Id == booking.Id && preserved.State == BookingState.Confirmed && preserved.SeatResourceId == table.Id &&
            preserved.StartsUtc == begins && preserved.BlocksUntilUtc == begins.AddMinutes(40), "Reservation changed");
        Need((await new PublicBranchReader(db).FindAsync(own) != null) == (actor == b), "Review changed");
        Console.WriteLine("PASS closure counts, audit, reservation and visibility preserved");
    }
}
finally
{
    await db.Database.EnsureDeletedAsync();
    Need(!await db.Database.CanConnectAsync(), "Cleanup failed");
    Console.WriteLine("CLEAN synthetic LocalDB removed");
}
static Actor Fresh() => new(Guid.NewGuid(), Guid.NewGuid().ToString("N").ToUpperInvariant(),
    Convert.ToHexString(RandomNumberGenerator.GetBytes(24)), RandomNumberGenerator.GetBytes(20));
static HttpClient Client(WebApplicationFactory<GoogleMapMarketGate> factory)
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
sealed class OwnerFactory(string connection, IDataProtectionProvider protector) : WebApplicationFactory<GoogleMapMarketGate>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production").UseContentRoot(Path.GetFullPath("src/Kafe2.Web"));
        builder.ConfigureLogging(l => l.ClearProviders());
        builder.ConfigureServices(s =>
        {
            s.AddDbContext<KafeDbContext>(o => o.UseSqlServer(connection));
            s.AddSingleton(protector);
            s.AddSingleton(TimeProvider.System);
            s.AddScoped<IPasswordHasher<KafeUser>, PasswordHasher<KafeUser>>();
            s.AddScoped<OrganizationSessions>();
        });
    }
}


