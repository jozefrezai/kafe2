using System.Buffers.Binary;
using System.Globalization;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Kafe2.Application.RestaurantWeb;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Kafe2.Web.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class PlanHttpsProof
{
    private sealed record SupportProofRow(Guid Id, byte[] ProtectedBody);
    internal static async Task Run(KafeRestaurantWebDbContext fixture, Guid branch, Guid hall, Guid owner,
        PlanFloorInput[] floors, PlanPlacementInput[] clear, long oldBookings, Action<bool,string> check)
    {
        var clock=TimeProvider.System;
        var protection=new EphemeralDataProtectionProvider();
        var hasher=new PasswordHasher<KafeUser>();
        var alternate=await fixture.Database.SqlQuery<Guid>($"""
            SELECT TOP(1) u.Id AS [Value] FROM dbo.AspNetUsers u WHERE u.Id<>{owner}
            AND (EXISTS(SELECT 1 FROM dbo.AspNetUserRoles r WHERE r.UserId=u.Id)
              OR EXISTS(SELECT 1 FROM dbo.Businesses b WHERE b.OwnerId=u.Id OR b.RecruitedById=u.Id))
            ORDER BY u.Id
            """).SingleAsync();
        var connection=fixture.Database.GetConnectionString()!;
        using var key=RSA.Create(2048);
        var certRequest=new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(IPAddress.Loopback);
        certRequest.CertificateExtensions.Add(san.Build());
        certRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        using var ephemeral=certRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddMinutes(20));
        var pfxPassword=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var bytes=ephemeral.Export(X509ContentType.Pkcs12,pfxPassword);
        using var cert=X509CertificateLoader.LoadPkcs12(bytes,pfxPassword,X509KeyStorageFlags.UserKeySet);
        CryptographicOperations.ZeroMemory(bytes);
        var pin=cert.GetCertHash(HashAlgorithmName.SHA256);
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{EnvironmentName="Phase11PlanProof", Args=[]});
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0, l=>l.UseHttps(cert)));
        builder.Services.AddSingleton(clock);
        builder.Services.AddSingleton<IDataProtectionProvider>(protection);
        builder.Services.AddSingleton<IPasswordHasher<KafeUser>>(hasher);
        builder.Services.AddDbContext<KafeDbContext>(o=>o.UseSqlServer(connection));
        builder.Services.AddDbContext<KafeRestaurantWebDbContext>(o=>o.UseSqlServer(connection));
        builder.Services.AddScoped<OrganizationSessions>();
        await using var app=builder.Build();
        app.MapPrivatePlanDraft(branch,hall);
        app.MapLocalCustomerPlan(branch,hall);
        app.MapLocalCustomerWait(branch);
        app.MapLocalRestaurantOfferGuide(branch);
        app.MapLocalRestaurantOfferSupport(branch);
        app.MapLocalRestaurantReviewedCheckout(branch);
        QuietSlotTarget? selectedOwnerTarget=null;
        app.MapLocalRestaurantOwnerSuggestion(branch,()=>Volatile.Read(ref selectedOwnerTarget),new OfferLimits(1000,5000));
        app.MapLocalRestaurantManagerModel(branch);
        app.MapLocalRestaurantExpenses(branch);
        app.MapLocalRestaurantFinanceReport(branch);
        var assets=Path.GetFullPath("src/Kafe2.Web");
        app.MapGet("/restaurant-finance",async (HttpContext http,OrganizationSessions sessions,
            KafeRestaurantWebDbContext db,CancellationToken ct)=>
        {
            if(!RestaurantPlanDraftHttp.IsPrivateRequest(http)||http.Request.Query.Count!=0)return Results.NotFound();
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers.ContentSecurityPolicy="default-src 'self'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'";
            var actor=await sessions.AuthenticateAsync(http.Request.Cookies[RestaurantPlanDraftHttp.CookieName],ct);
            if(actor is null)return Results.Unauthorized();
            if(await new RestaurantFinanceDashboardReader(db,clock).ReadAsync(actor,branch,false,null,null,ct) is null)
                return Results.NotFound();
            return Results.Content(await File.ReadAllTextAsync(Path.Combine(assets,"PreviewAssets/restaurant-finance.html"),ct),
                "text/html; charset=utf-8");
        });
        app.MapGet("/restaurant-expenses",async (HttpContext http,OrganizationSessions sessions,
            KafeRestaurantWebDbContext db,CancellationToken ct)=>
        {
            if(!RestaurantPlanDraftHttp.IsPrivateRequest(http)||http.Request.Query.Count!=0)return Results.NotFound();
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers.ContentSecurityPolicy="default-src 'self'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'";
            var actor=await sessions.AuthenticateAsync(http.Request.Cookies[RestaurantPlanDraftHttp.CookieName],ct);
            if(actor is null)return Results.Unauthorized();
            if(await new RestaurantExpenseWorkspaceReader(db,clock).ReadAsync(actor,branch,ct) is null)return Results.NotFound();
            return Results.Content(await File.ReadAllTextAsync(Path.Combine(assets,"PreviewAssets/restaurant-expenses.html"),ct),
                "text/html; charset=utf-8");
        });
        app.MapGet("/manager-models",async (HttpContext http,OrganizationSessions sessions,
            KafeRestaurantWebDbContext db,CancellationToken ct)=>
        {
            if(!RestaurantPlanDraftHttp.IsPrivateRequest(http)||http.Request.Query.Count!=0)return Results.NotFound();
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers.ContentSecurityPolicy="default-src 'self'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'";
            var actor=await sessions.AuthenticateAsync(http.Request.Cookies[RestaurantPlanDraftHttp.CookieName],ct);
            if(actor is null)return Results.Unauthorized();
            if(await new RestaurantManagerModelUsageReader(db,clock)
                .ReadAsync(actor,branch,RestaurantModelPurpose.Discovery,ct) is null)return Results.NotFound();
            return Results.Content(await File.ReadAllTextAsync(Path.Combine(assets,"PreviewAssets/restaurant-manager-models.html"),ct),
                "text/html; charset=utf-8");
        });
        app.MapGet("/",async (HttpContext http,OrganizationSessions sessions,KafeRestaurantWebDbContext db,CancellationToken ct)=>
        {
            if(!RestaurantPlanDraftHttp.IsPrivateRequest(http))return Results.NotFound();
            var actor=await sessions.AuthenticateAsync(http.Request.Cookies[RestaurantPlanDraftHttp.CookieName],ct);
            if(actor is null)return Results.Unauthorized();
            if((await new RestaurantPlanSnapshotReader(db).ReadAsync(actor.UserId,branch,hall,ct)).Status!=RestaurantPlanSnapshotStatus.Found)
                return Results.NotFound();
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers.ContentSecurityPolicy="default-src 'self'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'";
            var html=await File.ReadAllTextAsync(Path.Combine(assets,"PreviewAssets/restaurant-plan-editor.html"),ct);
            html=html.Replace("<html ","<html data-plan-mode=\"private\" ",StringComparison.Ordinal);
            if(Volatile.Read(ref selectedOwnerTarget) is not null)
                html=html.Replace("</head>","<script type=\"module\" src=\"/restaurant-owner-suggestion.js\"></script></head>",StringComparison.Ordinal)
                    .Replace("</main>","""
                        <section id="owner-suggestion" class="card" hidden aria-labelledby="owner-suggestion-title">
                        <h2 id="owner-suggestion-title">دلیل پیشنهاد این بازه</h2>
                        <p id="owner-suggestion-slot"></p><p id="owner-suggestion-reason"></p><p id="owner-suggestion-stats"></p>
                        <p>این گزارش برای تصمیم شماست و تخفیفی منتشر نمی‌کند.</p>
                        <button id="owner-suggestion-edit" type="button" hidden>تنظیم پیش‌نویس</button>
                        <form id="owner-suggestion-form" hidden>
                          <p><label>ساعت پایان به وقت شعبه <input name="ends" type="time" required></label></p>
                          <p><label>درصد تخفیف <input name="discount" type="number" inputmode="decimal" step="0.01" required></label></p>
                          <p><label>ظرفیت فروش <input name="quota" type="number" inputmode="numeric" min="1" max="1000" required></label></p>
                          <button type="submit">ذخیرهٔ پیش‌نویس</button> <button type="button" id="owner-suggestion-cancel">انصراف</button>
                        </form>
                        <p id="owner-suggestion-draft" tabindex="-1" hidden></p>
                        <button id="owner-suggestion-reject" type="button" hidden>رد پیش‌نویس</button>
                        <p id="owner-suggestion-status" role="status" aria-live="polite"></p>
                        <button id="owner-suggestion-refresh" type="button" hidden>بررسی دوبارهٔ وضعیت</button>
                        <dialog id="owner-suggestion-confirm" aria-labelledby="owner-suggestion-confirm-title">
                          <h3 id="owner-suggestion-confirm-title">پیش‌نویس رد شود؟</h3>
                          <p>پیش‌نویس از روند بررسی خارج می‌شود و تخفیف منتشر نمی‌شود.</p>
                          <form method="dialog"><button value="keep" autofocus>نگه دار</button> <button value="reject" id="owner-suggestion-confirm-reject">رد پیش‌نویس</button></form>
                        </dialog>
                        </section></main>
                        """,StringComparison.Ordinal);
            return Results.Content(html,"text/html; charset=utf-8");
        });
        app.MapGet("/customer-plan",async (HttpContext http,CancellationToken ct)=>
        {
            if(!RestaurantPlanDraftHttp.IsPrivateRequest(http))return Results.NotFound();
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers.ContentSecurityPolicy="default-src 'self'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'";
            return Results.Content(await File.ReadAllTextAsync(Path.Combine(assets,"PreviewAssets/restaurant-customer-plan.html"),ct),"text/html; charset=utf-8");
        });
        (string Route,string File,string Mime)[] files=[
            ("/restaurant-finance-print.css","PreviewAssets/restaurant-finance-print.css","text/css"),
            ("/restaurant-finance-print.js","PreviewAssets/restaurant-finance-print.js","text/javascript"),
            ("/restaurant-finance.css","PreviewAssets/restaurant-finance.css","text/css"),
            ("/restaurant-finance.js","PreviewAssets/restaurant-finance.js","text/javascript"),
            ("/restaurant-expenses.js","PreviewAssets/restaurant-expenses.js","text/javascript"),
            ("/restaurant-manager-models.js","PreviewAssets/restaurant-manager-models.js","text/javascript"),
            ("/restaurant-owner-suggestion.js","PreviewAssets/restaurant-owner-suggestion.js","text/javascript"),
            ("/restaurant-offer-cards.mjs","PreviewAssets/restaurant-offer-cards.mjs","text/javascript"),
            ("/restaurant-offer-guide.js","PreviewAssets/restaurant-offer-guide.js","text/javascript"),
            ("/restaurant-offer-guide.css","PreviewAssets/restaurant-offer-guide.css","text/css"),
            ("/restaurant-customer-wait.js","PreviewAssets/restaurant-customer-wait.js","text/javascript"),
            ("/restaurant-wait-invitation-clock.mjs","PreviewAssets/restaurant-wait-invitation-clock.mjs","text/javascript"),
            ("/restaurant-customer-wait.css","PreviewAssets/restaurant-customer-wait.css","text/css"),
            ("/restaurant-customer-plan.js","PreviewAssets/restaurant-customer-plan.js","text/javascript"),
            ("/restaurant-customer-plan.css","PreviewAssets/restaurant-customer-plan.css","text/css"),
            ("/restaurant-plan-editor.js","PreviewAssets/restaurant-plan-editor.js","text/javascript"),
            ("/restaurant-plan-editor.css","PreviewAssets/restaurant-plan-editor.css","text/css"),
            ("/restaurant-plan-geometry.js","wwwroot/restaurant-plan-geometry.js","text/javascript"),
            ("/fonts/Vazirmatn.woff2","wwwroot/fonts/Vazirmatn.woff2","font/woff2")
        ];
        foreach(var asset in files)app.MapGet(asset.Route,(HttpContext http)=>
            RestaurantPlanDraftHttp.IsPrivateRequest(http)?Results.File(Path.Combine(assets,asset.File),asset.Mime):Results.NotFound());
        await app.StartAsync();
        var uri=new Uri(app.Urls.Single());
        var origin=uri.GetLeftPart(UriPartial.Authority);
        if(uri.Scheme!="https"||uri.Host!="127.0.0.1")throw new InvalidOperationException("Expected private proof host.");

        HttpClient Client(string? token=null, string cookieName=RestaurantPlanDraftHttp.CookieName)
        {
            var handler=new HttpClientHandler
            {
                UseProxy=false, AllowAutoRedirect=false,
                ServerCertificateCustomValidationCallback=(r,c,_,_)=>r.RequestUri?.GetLeftPart(UriPartial.Authority)==origin &&
                    c is not null && CryptographicOperations.FixedTimeEquals(pin,c.GetCertHash(HashAlgorithmName.SHA256))
            };
            if(token is not null)handler.CookieContainer.Add(uri,new Cookie(cookieName,token,"/"){HttpOnly=true,Secure=true});
            return new(handler){BaseAddress=uri,Timeout=TimeSpan.FromSeconds(10)};
        }
        async Task<string> SignIn(Guid uid)
        {
            await using var scope=app.Services.CreateAsyncScope();
            var db=scope.ServiceProvider.GetRequiredService<KafeDbContext>();
            var identity=await db.Users.AsNoTracking().SingleAsync(u=>u.Id==uid);
            var name="PHASE11-"+Guid.NewGuid().ToString("N").ToUpperInvariant();
            var password=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            var hash=hasher.HashPassword(identity,password);
            var stamp=Guid.NewGuid().ToString("N");
            var secret=RandomNumberGenerator.GetBytes(20);
            try
            {
                var protectedSecret=OrganizationSessions.ProtectProvisionedSecret(protection,uid,secret);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE dbo.OrganizationSessions WHERE UserId={uid};
                    DELETE dbo.OrganizationMfa WHERE UserId={uid};
                    UPDATE dbo.AspNetUsers SET NormalizedUserName={name},PasswordHash={hash},SecurityStamp={stamp},TwoFactorEnabled=1,LockoutEnd=NULL WHERE Id={uid};
                    INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount) VALUES({uid},{protectedSecret},-1,0);
                    """);
                var block=new byte[8];
                BinaryPrimitives.WriteInt64BigEndian(block,clock.GetUtcNow().ToUnixTimeSeconds()/30);
                var mac=HMACSHA1.HashData(secret,block);
                var offset=mac[^1]&15;
                var code=((BinaryPrimitives.ReadInt32BigEndian(mac.AsSpan(offset,4))&int.MaxValue)%1_000_000).ToString("D6",CultureInfo.InvariantCulture);
                var signIn=await scope.ServiceProvider.GetRequiredService<OrganizationSessions>().SignInAsync(name,password,code);
                if(signIn is not { Outcome:OrganizationSignInOutcome.Issued, Bearer:not null })
                    throw new InvalidOperationException("Synthetic MFA sign-in did not issue an organization session.");
                return signIn.Bearer;
            }
            finally{CryptographicOperations.ZeroMemory(secret);}
        }

        const string path=RestaurantPlanDraftHttp.DraftPath;
        using var anon=Client();
        using var invalid=Client("not-an-org-session");
        check((await anon.GetAsync(path)).StatusCode==HttpStatusCode.Unauthorized &&
              (await invalid.GetAsync(path)).StatusCode==HttpStatusCode.Unauthorized,"HTTPS denies missing and invalid organization session cookies");
        var token=await SignIn(owner);
        using var authorized=Client(token);
        using var denied=Client(await SignIn(alternate));
        async Task<HttpStatusCode> Post(HttpClient client,object data,string? site,string route=path)
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,route){Content=JsonContent.Create(data)};
            if(site is not null)request.Headers.Add("Origin",site);
            using var response=await client.SendAsync(request);
            return response.StatusCode;
        }
        object Body(int revision,PlanPlacementInput[] placed)=>new{expectedLatestRevision=revision,floors,placements=placed};
        check((await denied.GetAsync(path)).StatusCode==HttpStatusCode.NotFound &&
            await Post(denied,Body(2,clear),origin)==HttpStatusCode.NotFound,"HTTPS rejects another independently signed-in organization user for both reads and writes");
        using var ok=await authorized.GetAsync(path);
        var before=await ok.Content.ReadFromJsonAsync<RestaurantPlanSnapshot>();
        check(ok.IsSuccessStatusCode && ok.Headers.CacheControl?.NoStore==true &&
            before is {LatestRevision:2,PublishedRevision:1},"HTTPS owner snapshot is served only with no-store");
        check(await Post(authorized,Body(2,clear),null)==HttpStatusCode.Forbidden &&
            await Post(authorized,Body(2,clear),"https://example.invalid")==HttpStatusCode.Forbidden,
            "HTTPS write rejects absent or mismatched origin without submitting draft");
        check(await Post(authorized,new{expectedLatestRevision=2,floors,placements=clear,owner},origin)==HttpStatusCode.BadRequest &&
            await Post(authorized,Body(2,[clear[0] with{Xmm=5},clear[1]]),origin)==HttpStatusCode.UnprocessableEntity,
            "HTTPS rejects client-supplied owner or impossible placement");
        check(await Post(authorized,Body(2,clear),origin)==HttpStatusCode.OK,"HTTPS valid owner draft is saved into the independent database");
        check(await Post(authorized,Body(2,clear),origin)==HttpStatusCode.Conflict,"HTTPS replay at an older revision cannot overwrite draft");
        var after=await authorized.GetFromJsonAsync<RestaurantPlanSnapshot>(path);
        check(after is {LatestRevision:3,PublishedRevision:1} &&
            (await fixture.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS [Value] FROM dbo.Bookings").SingleAsync())==oldBookings,
            "HTTPS reload returns saved draft while published plan and existing reservations remain unchanged");
        const string publication=RestaurantPlanDraftHttp.PublicationPath;
        object Command(string action,int target,int? expected)=>new{action,targetRevision=target,expectedPublishedRevision=expected};
        var staged=await authorized.GetFromJsonAsync<RestaurantPlanSnapshot>(publication+"?revision=3");
        check(staged is {ViewingRevision:3,PublishedRevision:1} &&
            staged.History!.Any(v=>v is {Revision:3,Status:"draft"}) &&
            (await denied.GetAsync(publication+"?revision=3")).StatusCode==HttpStatusCode.NotFound,
            "publication preview is owner-only and labels the saved draft without promoting it");
        check(await Post(denied,Command("publish",3,1),origin,publication)==HttpStatusCode.NotFound &&
            await Post(authorized,Command("publish",3,1),null,publication)==HttpStatusCode.Forbidden &&
            await Post(authorized,Command("publish",3,2),origin,publication)==HttpStatusCode.Conflict,
            "publication rejects wrong owner, missing origin and outdated expected live version");
        var wait = await WaitHttpsProof.Issue(fixture,branch,clock);
        const string waitPath = RestaurantCustomerWaitHttp.Path;
        using var customerClient = Client(wait.Token,RestaurantCustomerWaitHttp.CookieName);
        object WaitBody()=>new{requestKey=Guid.NewGuid(),fromLocal=wait.FromLocal,toLocal=wait.ToLocal,partySize=2};
        check(await Post(anon,WaitBody(),origin,waitPath)==HttpStatusCode.Unauthorized &&
            await Post(authorized,WaitBody(),origin,waitPath)==HttpStatusCode.Unauthorized &&
            await Post(customerClient,WaitBody(),null,waitPath)==HttpStatusCode.Forbidden &&
            await Post(customerClient,WaitBody(),"https://example.invalid",waitPath)==HttpStatusCode.Forbidden,
            "wait registration rejects anonymous or staff sessions and non-matching origins");
        check(await Post(customerClient,new{requestKey=Guid.NewGuid(),customerId=wait.Customer,fromLocal=wait.FromLocal,toLocal=wait.ToLocal,partySize=2},origin,waitPath)==HttpStatusCode.BadRequest &&
            await Post(customerClient,new{requestKey=Guid.NewGuid(),fromLocal=wait.FromLocal+"Z",toLocal=wait.ToLocal,partySize=2},origin,waitPath)==HttpStatusCode.BadRequest &&
            await Post(customerClient,new{requestKey=Guid.NewGuid(),fromLocal=wait.FromLocal,toLocal=wait.ToLocal,partySize=101},origin,waitPath)==HttpStatusCode.BadRequest,
            "wait registration rejects injected account fields, client time offsets and invalid party sizing");
        async Task BrowserProof(string customerToken, bool invitationOnly=false, string? guideTime=null, bool ownerSuggestion=false,string? managerToken=null,string? expenseToken=null,bool expenseReview=false,string? financeToken=null,bool financePlatform=false)
        {
        var browserOrg=financeToken??expenseToken??managerToken??token;
        var start=new ProcessStartInfo("node")
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true
        };
        start.ArgumentList.Add("tools/Test-RestaurantPlanEditorBrowser.cjs");
        start.ArgumentList.Add("--live-proof");
        if(invitationOnly) start.ArgumentList.Add("--invitation-only");
        if(guideTime is not null) start.ArgumentList.Add("--guide-only");
        if(ownerSuggestion) start.ArgumentList.Add("--owner-suggestion");
        if(managerToken is not null) start.ArgumentList.Add("--manager-usage");
        if(financeToken is not null) start.ArgumentList.Add(financePlatform?"--finance-platform":"--finance-report");
        if(expenseToken is not null) start.ArgumentList.Add(expenseReview?"--expense-review":"--expenses");
        start.Environment["KAFE2_PLAN_BROWSER_URL"]=origin;
        start.Environment["KAFE2_PLAN_BROWSER_PIN"]=Convert.ToBase64String(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));
        using(var node=Process.Start(start)??throw new InvalidOperationException("Browser test could not start."))
        {
            var output=node.StandardOutput.ReadToEndAsync();
            var error=node.StandardError.ReadToEndAsync();
            await node.StandardInput.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(new
                {owner=browserOrg,customer=customerToken,from=guideTime??wait.FromLocal,to=wait.ToLocal}));
            node.StandardInput.Close();
            try{await node.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));}
            catch{if(!node.HasExited)node.Kill(entireProcessTree:true);throw;}
            foreach(var line in (await output).Split('\n',StringSplitOptions.RemoveEmptyEntries))
                if(line.StartsWith("PASS: Browser ",StringComparison.Ordinal) && !line.Contains(browserOrg,StringComparison.Ordinal) && !line.Contains(customerToken,StringComparison.Ordinal))
                    Console.WriteLine(line.TrimEnd());
            if(node.ExitCode!=0)
            {
                var cause=(await error).Replace(browserOrg,"[redacted]",StringComparison.Ordinal).Replace(customerToken,"[redacted]",StringComparison.Ordinal);
                throw new InvalidOperationException("Browser HTTPS proof failed: "+cause[..Math.Min(cause.Length,1200)]);
            }
        }
        }
        await BrowserProof(wait.Token);
        var registration = await fixture.Database.SqlQuery<Guid>($"""
            SELECT RequestKey AS [Value] FROM v3.RestaurantWaitEntries WHERE BranchId={branch} AND CustomerId={wait.Customer}
                AND WindowStartUtc={wait.FromUtc} AND WindowEndUtc={wait.ToUtc} AND PartySize=2 AND State=1 AND IsOpen=1
            """).ToListAsync();
        check(registration.Count==1 &&
            (await fixture.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS [Value] FROM dbo.Bookings").SingleAsync())==oldBookings,
            "browser admission persists one entry with branch-local times converted to UTC and makes no booking");
        var replay = new{requestKey=registration.Single(),fromLocal=wait.FromLocal,toLocal=wait.ToLocal,partySize=2};
        check(await Post(customerClient,replay,origin,waitPath)==HttpStatusCode.OK &&
            await Post(customerClient,WaitBody(),origin,waitPath)==HttpStatusCode.Conflict,
            "wait replay is safe and a new request cannot create a duplicate open entry");
        check((await fixture.Database.SqlQuery<long>($"""
            SELECT COUNT_BIG(*) AS [Value] FROM v3.RestaurantWaitEntries WHERE BranchId={branch} AND CustomerId={wait.Customer}
                AND State=3 AND IsOpen=0
            """).SingleAsync())==1,"browser withdrew its first entry and rejoining created exactly one open entry");
        var reader = new RestaurantCustomerWaitStatusReader(fixture,clock);
        var status = await reader.ReadAsync(wait.Customer,branch);
        var otherWait = await WaitHttpsProof.Issue(fixture,branch,clock,184);
        using var otherCustomer = Client(otherWait.Token,RestaurantCustomerWaitHttp.CookieName);
        object Withdraw(Guid id)=>new{entryId=id};
        const string withdraw = RestaurantCustomerWaitHttp.WithdrawPath;
        if (status is null) throw new InvalidOperationException("Missing open entry after browser join.");
        check(status is {Position:1,PartySize:2} && status.WindowStartUtc==wait.FromUtc &&
            (await reader.ReadAsync(otherWait.Customer,branch)) is null,
            "customer sees own queue rank, party and branch-time window; second customer has no entry");
        using (var own=System.Text.Json.JsonDocument.Parse(await customerClient.GetStringAsync(waitPath)))
        using (var other=System.Text.Json.JsonDocument.Parse(await otherCustomer.GetStringAsync(waitPath)))
        {
            check(own.RootElement.GetProperty("waiting").GetProperty("entryId").GetGuid() == status.EntryId &&
                other.RootElement.GetProperty("waiting").ValueKind == System.Text.Json.JsonValueKind.Null &&
                !(await anon.GetStringAsync(waitPath)).Contains(status.EntryId.ToString(),StringComparison.OrdinalIgnoreCase),
                "HTTPS queue response does not return the entry to a different or anonymous customer");
        }
        check(await Post(otherCustomer,Withdraw(status.EntryId),origin,withdraw)==HttpStatusCode.Conflict &&
            await Post(customerClient,Withdraw(status.EntryId),null,withdraw)==HttpStatusCode.Forbidden &&
            await Post(customerClient,new{entryId=status.EntryId,customerId=wait.Customer},origin,withdraw)==HttpStatusCode.BadRequest &&
            (await reader.ReadAsync(wait.Customer,branch)) is {Position:1},
            "withdrawal rejects a foreign entry, missing origin and surplus fields without mutating");
        check(await Post(otherCustomer,WaitBody(),origin,waitPath)==HttpStatusCode.Created &&
            (await reader.ReadAsync(otherWait.Customer,branch)) is {Position:2},
            "a customer behind another waiting customer sees position two");
        check(await Post(customerClient,Withdraw(status.EntryId),origin,withdraw)==HttpStatusCode.NoContent &&
            (await reader.ReadAsync(otherWait.Customer,branch)) is {Position:1} &&
            (await reader.ReadAsync(wait.Customer,branch)) is null &&
            await Post(customerClient,Withdraw(status.EntryId),origin,withdraw)==HttpStatusCode.Conflict,
            "valid withdrawal closes the waiting entry and replay cannot close it twice");
        check(await Post(customerClient,WaitBody(),origin,waitPath)==HttpStatusCode.Created &&
            await Post(customerClient,Withdraw(status.EntryId),origin,withdraw)==HttpStatusCode.Conflict &&
            (await reader.ReadAsync(wait.Customer,branch)) is {Position:2} replacement && replacement.EntryId!=status.EntryId,
            "stale withdrawal cannot cancel a later waitlist entry");
        await using (var waitScope = app.Services.CreateAsyncScope())
        {
            var waitCore = waitScope.ServiceProvider.GetRequiredService<KafeDbContext>();
            check(await CustomerSessions.RevokeStoredAsync(waitCore,clock,wait.Token) &&
                await Post(customerClient,replay,origin,waitPath)==HttpStatusCode.Unauthorized,
                "revoked central customer cannot write to the queue");
        }
        var fromBrowser=await authorized.GetFromJsonAsync<RestaurantPlanSnapshot>(path);
        var archived=await authorized.GetFromJsonAsync<RestaurantPlanSnapshot>(publication+"?revision=4");
        check(fromBrowser is {LatestRevision:4,PublishedRevision:1} &&
            fromBrowser.Placements.Single(p=>p.SeatId==clear[0].SeatId).Xmm==clear[0].Xmm &&
            archived is {ViewingRevision:4,PublishedRevision:1} &&
            archived.Placements.Single(p=>p.SeatId==clear[0].SeatId).Xmm==clear[0].Xmm+200 &&
            (await fixture.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS [Value] FROM dbo.Bookings").SingleAsync())==oldBookings,
            "browser restore preserved older live coordinates, newer archived geometry and all existing reservations");
        check(await Post(authorized,Command("publish",4,1),origin,publication)==HttpStatusCode.Conflict,
            "archived version cannot be published using the draft action after restore");
        var publicJson=await anon.GetStringAsync(RestaurantCustomerPlanHttp.LayoutPath);
        using var wire=System.Text.Json.JsonDocument.Parse(publicJson);
        var publicFields=wire.RootElement.EnumerateObject().Select(x=>x.Name).Order().ToArray();
        var publicTableFields=wire.RootElement.GetProperty("floors")[0].GetProperty("tables")[0].EnumerateObject().Select(x=>x.Name).Order().ToArray();
        check(publicFields.SequenceEqual(new[]{"floors","hallLabel"}) &&
              publicTableFields.SequenceEqual(new[]{"capacity","depthMm","label","rotationDegrees","widthMm","xmm","ymm"}) &&
              (await anon.GetAsync(RestaurantCustomerPlanHttp.LayoutPath+"?revision=4")).StatusCode==HttpStatusCode.NotFound,
              "customer HTTPS response excludes internal IDs and refuses requested draft revisions without requiring login");
        var competing=await Task.WhenAll(
            Post(authorized,Command("restore",2,1),origin,publication),
            Post(authorized,Command("restore",4,1),origin,publication));
        check(competing.Count(x=>x==HttpStatusCode.OK)==1&&competing.Count(x=>x==HttpStatusCode.Conflict)==1&&
            await Post(authorized,Command("restore",1,competing[0]==HttpStatusCode.OK?2:4),origin,publication)==HttpStatusCode.OK,
            "two concurrent restore attempts against the same live revision allow only one winner");
        // Dispatch through the real writer after the original plan/booking count assertions.
        var appointment = wait.FromUtc;
        var zoneId = (await new RestaurantWaitEntryEligibility(fixture,clock).ReadAsync(branch))!.TimeZoneId;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var local = TimeZoneInfo.ConvertTime(appointment,zone);
        var opens = TimeOnly.FromDateTime(local.AddMinutes(-1).DateTime);
        var closes = TimeOnly.FromDateTime(local.AddHours(2).DateTime);
        var day = (int)local.AddMinutes(-1).DayOfWeek;
        var dispatchSeat = Guid.NewGuid();
        await fixture.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.SeatResources(Id,BranchId,Label,Seats,OnlineSeats,DefaultVisitMinutes,CleanupMinutes,MinimumKind,MinimumRial)
                VALUES({dispatchSeat},{branch},{dispatchSeat.ToString("N")},2,2,60,10,0,0);
            IF NOT EXISTS(SELECT 1 FROM dbo.OperatingHours WHERE BranchId={branch} AND Weekday={day} AND OpensAt={opens})
                INSERT dbo.OperatingHours(Id,BranchId,Weekday,OpensAt,ClosesAt)
                    VALUES({Guid.NewGuid()},{branch},{day},{opens},{closes});
            """);
        await using var dispatchScope=app.Services.CreateAsyncScope();
        var dispatch=await new RestaurantWaitInvitationWriter(dispatchScope.ServiceProvider.GetRequiredService<KafeDbContext>(),clock,2)
            .TryOfferAsync(branch,dispatchSeat,appointment);
        check(dispatch is {Result:WaitInvitationResult.Offered, InvitationId:not null, BookingHoldId:not null},
            "actual wait dispatch holds a table for the first eligible customer: "+dispatch.Result);
        var notices=new RestaurantCustomerInvitationReader(fixture,clock);
        var notice=await notices.ReadAsync(otherWait.Customer,branch);
        check(notice is { MayStartPayment:true } && notice.StartsUtc==appointment &&
            notice.ExpiresUtc>notice.ServerUtc && await notices.ReadAsync(wait.Customer,branch) is null &&
            await notices.ReadAsync(otherWait.Customer,Guid.NewGuid()) is null,
            "invitation reader scopes the countdown to the selected branch and exact customer");
        using (var invited=System.Text.Json.JsonDocument.Parse(await otherCustomer.GetStringAsync(waitPath)))
        using (var outside=System.Text.Json.JsonDocument.Parse(await anon.GetStringAsync(waitPath)))
        using (var revoked=System.Text.Json.JsonDocument.Parse(await customerClient.GetStringAsync(waitPath)))
        {
            check(invited.RootElement.GetProperty("invitation").EnumerateObject().Select(x=>x.Name).Order()
                    .SequenceEqual(new[]{"expiresUtc","mayStartPayment","serverUtc","startsUtc"}) &&
                  outside.RootElement.GetProperty("invitation").ValueKind==System.Text.Json.JsonValueKind.Null &&
                  revoked.RootElement.GetProperty("invitation").ValueKind==System.Text.Json.JsonValueKind.Null,
                  "HTTPS invitation exposes only the time window to a current authorized customer");
        }
        await BrowserProof(otherWait.Token,invitationOnly:true);
        var futureClock=new FixedClock(notice!.ExpiresUtc.AddSeconds(1));
        check(await new RestaurantCustomerInvitationReader(fixture,futureClock).ReadAsync(otherWait.Customer,branch)
                is {MayStartPayment:false} &&
            (await fixture.Database.SqlQuery<bool>($"""
                SELECT CAST(CASE WHEN State=1 AND IsActive=1 THEN 1 ELSE 0 END AS bit) AS [Value]
                    FROM v3.RestaurantWaitInvitations WHERE Id={dispatch.InvitationId}
                """).SingleAsync()),
            "past deadline is visible even before the expiry worker runs; reading does not release the hold");
        await using(var expiryScope=app.Services.CreateAsyncScope())
        {
            check(await new RestaurantWaitInvitationExpiryWriter(expiryScope.ServiceProvider.GetRequiredService<KafeDbContext>(),futureClock)
                .TryExpireAsync(dispatch.InvitationId!.Value)==WaitInvitationExpiry.Closed &&
                await new RestaurantCustomerInvitationReader(fixture,futureClock).ReadAsync(otherWait.Customer,branch)
                    is {MayStartPayment:false},
                "the expiry worker alone closes the invitation and the ended message remains readable");
        }
        check(await Post(otherCustomer,WaitBody(),origin,waitPath)==HttpStatusCode.Created &&
            await notices.ReadAsync(otherWait.Customer,branch) is null,
            "a newly joined entry suppresses the old expired invitation");
        // A genuine approved offer and online seat, in the same disposable fixture.
        var slotUtc=DateTimeOffset.FromUnixTimeSeconds((appointment.ToUnixTimeSeconds()+899)/900*900);
        var slot=TimeZoneInfo.ConvertTime(slotUtc,zone).DateTime;
        var localDay=DateOnly.FromDateTime(slot);
        var spanStart=TimeOnly.FromDateTime(slot);
        var spanEnd=spanStart.AddHours(1);
        var offerId=Guid.NewGuid();
        await using var guideScope=app.Services.CreateAsyncScope();
        var guideCore=guideScope.ServiceProvider.GetRequiredService<KafeDbContext>();
        guideCore.Add(new BranchOffer
        {
            Id=offerId, BranchId=branch, DraftedById=owner, DiscountBasisPoints=2000,
            FirstLocalDate=localDay, LastLocalDate=localDay, StartsAtLocal=spanStart, EndsAtLocal=spanEnd,
            QuotaPerWindow=2, OwnerApproval=ReviewState.Accepted, ManagerApproval=ReviewState.Accepted
        });
        await guideCore.SaveChangesAsync();
        var reservationCount=await guideCore.Bookings.CountAsync();
        var orderCount=await guideCore.Set<Purchase>().CountAsync();
        var paymentCount=await guideCore.Set<PurchasePayment>().CountAsync();
        var visit=slot.ToString("yyyy-MM-dd'T'HH:mm",CultureInfo.InvariantCulture);
        var query=new{phrase="برای دو نفر تا ۷۰۰ هزار تومان",visitLocal=visit,preferredCreditToman=800_000L};
        const string guide=RestaurantOfferCardHttp.Path;
        check(await Post(anon,query,null,guide)==HttpStatusCode.Forbidden &&
            await Post(anon,new{query.phrase,query.visitLocal,query.preferredCreditToman,price=1},origin,guide)==HttpStatusCode.BadRequest &&
            await Post(anon,query with {visitLocal=visit+"Z"},origin,guide)==HttpStatusCode.BadRequest,
            "offer preview rejects cross-origin query, a client-confirmed price and client-supplied UTC offset");
        using(var request=new HttpRequestMessage(HttpMethod.Post,guide) {Content=JsonContent.Create(query)})
        {
            request.Headers.Add("Origin",origin);
            using var response=await anon.SendAsync(request);
            using var offerJson=System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore==true &&
                offerJson.RootElement.GetProperty("state").GetString()=="options" &&
                offerJson.RootElement.GetProperty("offers").EnumerateArray().Any(o=>
                    o.GetProperty("offerId").GetGuid()==offerId && o.GetProperty("indicativeRial").GetInt64()==6_400_000 &&
                    o.GetProperty("startsUtc").GetDateTimeOffset()==slotUtc) &&
                offerJson.RootElement.GetProperty("checkedAtUtc").GetDateTimeOffset()<=clock.GetUtcNow(),
                "offer card receives server-confirmed price, availability and an authoritative check timestamp");
        }
        using(var request=new HttpRequestMessage(HttpMethod.Post,RestaurantOfferCardHttp.RecheckPath)
        {
            Content=JsonContent.Create(new{query.phrase,query.visitLocal,query.preferredCreditToman,offerId})
        })
        {
            request.Headers.Add("Origin",origin);
            using var response=await anon.SendAsync(request);
            using var body=System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            check(response.IsSuccessStatusCode && body.RootElement.GetProperty("offers").GetArrayLength()==1 &&
                body.RootElement.GetProperty("offers")[0].GetProperty("offerId").GetGuid()==offerId &&
                body.RootElement.GetProperty("reviewReceipt").ValueKind==System.Text.Json.JsonValueKind.Null,
                "anonymous review reads the selected offer only and is never issued a private price receipt");
        }
        check(await Post(anon,query,origin,RestaurantOfferCardHttp.RecheckPath)==HttpStatusCode.BadRequest &&
            await Post(anon,new{query.phrase,query.visitLocal,query.preferredCreditToman,offerId=Guid.NewGuid()},
                origin,RestaurantOfferCardHttp.RecheckPath)==HttpStatusCode.Conflict,
            "offer recheck without a current matching offer fails closed");
        async Task SetFixtureDiscount(int rate)
        {
            var changed=await guideCore.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.BranchOffers SET DiscountBasisPoints={rate}
                WHERE Id={offerId} AND BranchId={branch} AND DraftedById={owner}
                """);
            if(changed!=1)throw new InvalidOperationException("Expected exactly one synthetic offer.");
        }
        try
        {
            await SetFixtureDiscount(2500);
            using var request=new HttpRequestMessage(HttpMethod.Post,RestaurantOfferCardHttp.RecheckPath)
            {
                Content=JsonContent.Create(new{query.phrase,query.visitLocal,query.preferredCreditToman,offerId})
            };
            request.Headers.Add("Origin",origin);
            using var response=await anon.SendAsync(request);
            using var body=System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            check(response.IsSuccessStatusCode && body.RootElement.GetProperty("offers").GetArrayLength()==1 &&
                body.RootElement.GetProperty("offers")[0].GetProperty("offerId").GetGuid()==offerId &&
                body.RootElement.GetProperty("offers")[0].GetProperty("indicativeRial").GetInt64()==6_000_000,
                "same offer recheck after a real isolated SQL discount change returns 6000000 instead of the original 6400000 rial");
            await SetFixtureDiscount(1000);
            check(await Post(anon,new{query.phrase,query.visitLocal,query.preferredCreditToman,offerId},
                origin,RestaurantOfferCardHttp.RecheckPath)==HttpStatusCode.Conflict,
                "same offer repriced over the original budget is no longer eligible for review");
        }
        finally { await SetFixtureDiscount(2000); }
        string? receipt;
        using(var request=new HttpRequestMessage(HttpMethod.Post,RestaurantOfferCardHttp.RecheckPath)
        {
            Content=JsonContent.Create(new{query.phrase,query.visitLocal,query.preferredCreditToman,offerId})
        })
        {
            request.Headers.Add("Origin",origin);
            using var response=await otherCustomer.SendAsync(request);
            using var json=System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            receipt=json.RootElement.GetProperty("reviewReceipt").GetString();
            var receiptReader=new RestaurantOfferReviewReceipt(protection,clock);
            var customer=new CustomerSessionPrincipal(otherWait.Customer,clock.GetUtcNow().AddMinutes(5));
            check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore==true &&
                receiptReader.Read(customer,branch,receipt) is {Guests:2,ReviewedTotalRial:6_400_000,CreditRial:8_000_000} reviewed &&
                reviewed.OfferId==offerId && reviewed.StartsUtc==slotUtc &&
                receiptReader.Read(customer with {CustomerId=wait.Customer},branch,receipt) is null,
                "authorized HTTPS recheck issues only the customer-bound narrow receipt for the server-derived quote");
        }
        // Owner suggestion: aggregate comparable first-party observations, never a generated claim.
        var target=new QuietSlotTarget(localDay.AddDays(7),spanStart,false);
        for(var i=1;i<=5;i++)
        {
            var dayOfSample=target.LocalDate.AddDays(-7*i);
            await guideCore.Database.ExecuteSqlInterpolatedAsync($"""
                IF NOT EXISTS(SELECT 1 FROM v3.RestaurantQuietSlotObservations
                    WHERE BranchId={branch} AND LocalDate={dayOfSample} AND LocalStart={target.LocalStart})
                INSERT v3.RestaurantQuietSlotObservations
                    VALUES({branch},{dayOfSample},{target.LocalStart},0,600,120,4,700000,2,1);
                """);
        }
        var adviceReader=new RestaurantOwnerSuggestionReader(guideCore,clock);
        var ownerActor=new OrganizationSessionPrincipal(owner,clock.GetUtcNow().AddMinutes(5));
        check(await adviceReader.ReadAsync(ownerActor,branch,target) is
                {Advice:{Decision:QuietSlotDecision.Candidate,SampleCount:5,OccupancyRate:0.2m,MedianDemand:4,WeatherUsed:false}},
            "owner rationale uses comparable first-party restaurant observations rather than model guesses");
        check(await adviceReader.ReadAsync(ownerActor with{UserId=alternate},branch,target) is null &&
            await adviceReader.ReadAsync(ownerActor with{ExpiresUtc=clock.GetUtcNow()},branch,target) is null &&
            await adviceReader.ReadAsync(ownerActor,branch,target with{LocalDate=target.LocalDate.AddDays(90)}) is null,
            "owner rationale rejects foreign or expired owner and dates outside the trusted horizon");
        check(await adviceReader.ReadAsync(ownerActor,branch,target with{IsHoliday=true}) is
                {Advice:{Decision:QuietSlotDecision.InsufficientHistory,OccupancyRate:null}} &&
            await guideCore.Set<BranchOffer>().CountAsync(o=>o.Id==offerId)==1,
            "insufficient matching history exposes no occupancy estimate and analysis does not change the offer");
        Volatile.Write(ref selectedOwnerTarget,target);
        const string suggestionPath=RestaurantOwnerSuggestionHttp.Path;
        check((await anon.GetAsync(suggestionPath)).StatusCode==HttpStatusCode.Unauthorized &&
            (await denied.GetAsync(suggestionPath)).StatusCode==HttpStatusCode.NotFound &&
            (await otherCustomer.GetAsync(suggestionPath)).StatusCode==HttpStatusCode.Unauthorized &&
            (await authorized.GetAsync(suggestionPath+"?isHoliday=true")).StatusCode==HttpStatusCode.NotFound,
            "rationale endpoint isolates owner role and refuses browser-supplied scheduling context");
        Guid targetKey;
        using(var response=await authorized.GetAsync(suggestionPath))
        using(var body=System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            var root=body.RootElement;
            check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore==true &&
                root.GetProperty("decision").GetString()=="candidate" && root.GetProperty("sampleCount").GetInt32()==5 &&
                root.GetProperty("occupancyRate").GetDecimal()==0.2m && root.GetProperty("medianDemand").GetDecimal()==4 &&
                root.GetProperty("draft").ValueKind==System.Text.Json.JsonValueKind.Null && root.EnumerateObject().Count()==10,
                "owner HTTPS rationale returns only the scheduled aggregate basis and scoped action metadata");
            targetKey=root.GetProperty("targetKey").GetGuid();
        }
        var draftPath=suggestionPath+"/draft";
        var rejectPath=suggestionPath+"/reject";
        var endsAtLocal=spanStart.AddMinutes(45);
        var draftInput=new{targetKey,endsAtLocal,basisPoints=2300,quota=7};
        check(await Post(anon,draftInput,origin,draftPath)==HttpStatusCode.Unauthorized &&
            await Post(denied,draftInput,origin,draftPath)==HttpStatusCode.NotFound &&
            await Post(authorized,draftInput,"https://outside.invalid",draftPath)==HttpStatusCode.Forbidden &&
            await Post(authorized,new{targetKey,endsAtLocal,basisPoints=2300,quota=7,branch},origin,draftPath)==HttpStatusCode.BadRequest &&
            await Post(authorized,new{targetKey=Guid.NewGuid(),endsAtLocal,basisPoints=2300,quota=7},origin,draftPath)==HttpStatusCode.Conflict &&
            await Post(authorized,new{targetKey,endsAtLocal,basisPoints=900,quota=7},origin,draftPath)==HttpStatusCode.UnprocessableEntity,
            "quiet-slot draft enforces the exact owner, origin, current target, field set and discount policy");
        check(await Post(authorized,new{targetKey},origin,rejectPath)==HttpStatusCode.NotFound &&
            !await guideCore.Set<BranchOffer>().AnyAsync(o=>o.BranchId==branch&&o.FirstLocalDate==target.LocalDate),
            "no offer exists just from reading, invalid inputs or trying to reject an unsaved suggestion");
        await BrowserProof(otherWait.Token,ownerSuggestion:true);
        check(await Post(authorized,draftInput,origin,draftPath)==HttpStatusCode.NoContent &&
            await Post(authorized,new{targetKey,endsAtLocal,basisPoints=2400,quota=7},origin,draftPath)==HttpStatusCode.Conflict &&
            await Post(authorized,new{targetKey},origin,rejectPath)==HttpStatusCode.NoContent,
            "identical retries of draft and reject cannot create a new offer or rewrite the rejected offer");
        var rejected=await guideCore.Set<BranchOffer>().AsNoTracking()
            .SingleAsync(o=>o.BranchId==branch&&o.FirstLocalDate==target.LocalDate);
        check(rejected.OwnerApproval==ReviewState.Rejected && rejected.ManagerApproval==ReviewState.Pending &&
            rejected.DiscountBasisPoints==2300 && rejected.QuotaPerWindow==7 && rejected.EndsAtLocal==endsAtLocal &&
            await guideCore.Set<AuditRecord>().CountAsync(a=>a.TargetId==rejected.Id&&a.Action=="OfferOwnerRejected")==1,
            "saved owner edits and one audited rejection persist without approving or publishing the restaurant offer");
        const string confirmPath=RestaurantReviewedCheckoutHttp.Path;
        check(await Post(anon,new{receipt},origin,confirmPath)==HttpStatusCode.Unauthorized &&
            await Post(otherCustomer,new{receipt},null,confirmPath)==HttpStatusCode.Forbidden &&
            await Post(otherCustomer,new{receipt,price=1},origin,confirmPath)==HttpStatusCode.BadRequest &&
            await Post(otherCustomer,new{receipt="invalid"},origin,confirmPath)==HttpStatusCode.Conflict,
            "confirmation requires a current central session, correct origin, and a protected receipt without injected price");
        var financeNow=clock.GetUtcNow();
        if(!await guideCore.Set<CommissionSchedule>().AnyAsync(s=>s.BranchId==branch &&
            s.EffectiveFromUtc<=financeNow && (s.EffectiveUntilUtc==null||s.EffectiveUntilUtc>financeNow)))
        {
            var schedule=Guid.NewGuid();
            var nextRevision=1+(await guideCore.Set<CommissionSchedule>().Where(s=>s.BranchId==branch)
                .Select(s=>(int?)s.Revision).MaxAsync()??0);
            guideCore.AddRange(new CommissionSchedule{Id=schedule,BranchId=branch,Revision=nextRevision,
                    EffectiveFromUtc=financeNow.AddSeconds(-1)},
                new CommissionTier{Id=Guid.NewGuid(),ScheduleId=schedule,RateBasisPoints=500,MinimumRialInclusive=0});
            await guideCore.SaveChangesAsync();
        }
        try
        {
            await SetFixtureDiscount(2500);
            using var stale=new HttpRequestMessage(HttpMethod.Post,confirmPath){Content=JsonContent.Create(new{receipt})};
            stale.Headers.Add("Origin",origin);
            using var response=await otherCustomer.SendAsync(stale);
            using var message=System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            check(response.StatusCode==HttpStatusCode.Conflict && message.RootElement.GetProperty("code").GetString()=="price_changed" &&
                await guideCore.Bookings.CountAsync()==reservationCount && await guideCore.Set<PurchasePayment>().CountAsync()==paymentCount,
                "SQL price change after customer review is rejected in checkout transaction without any hold or payment record");
        }
        finally { await SetFixtureDiscount(2000); }
        const string supportPath=RestaurantOfferSupportHttp.Path;
        var supportInput=new{requestKey=Guid.NewGuid(),message="پیام مستقل برای راهنمای رزرو"};
        check((await anon.GetAsync(supportPath)).StatusCode==HttpStatusCode.Unauthorized &&
              await Post(authorized,supportInput,origin,supportPath)==HttpStatusCode.Unauthorized &&
              await Post(customerClient,supportInput,origin,supportPath)==HttpStatusCode.Unauthorized &&
              await Post(otherCustomer,supportInput,null,supportPath)==HttpStatusCode.Forbidden,
              "only an unrevoked central customer at the authorized origin may contact support");
        async Task SetFixtureSupport(bool enabled)
        {
            if(await guideCore.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE v2.FeatureActivations
                SET Enabled={enabled}, Revision=Revision+1, ChangedUtc={clock.GetUtcNow()}, ChangedByUserId={owner}
                WHERE Feature={(int)GrowthFeature.SupportChat}
                """)!=1)throw new InvalidOperationException("Expected one synthetic support setting.");
        }
        await SetFixtureSupport(false);
        check((await otherCustomer.GetAsync(supportPath)).StatusCode==HttpStatusCode.NotFound &&
            await Post(otherCustomer,supportInput,origin,supportPath)==HttpStatusCode.NotFound,
            "disabled support neither reveals its UI nor records a message");
        await SetFixtureSupport(true);
        var priorTickets=await guideCore.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM v2.GrowthSupportThreads WHERE CustomerId={otherWait.Customer}
            """).SingleAsync();
        check((await otherCustomer.GetAsync(supportPath)).StatusCode==HttpStatusCode.NoContent &&
            await Post(otherCustomer,new{supportInput.requestKey,supportInput.message,orderId=Guid.NewGuid()},origin,supportPath)==HttpStatusCode.BadRequest &&
            await Post(otherCustomer,supportInput with {message=new string('x',501)},origin,supportPath)==HttpStatusCode.BadRequest,
            "support eligibility does not return tickets and writes reject order references and oversized messages");
        check(await Post(otherCustomer,supportInput,origin,supportPath)==HttpStatusCode.Created &&
            await Post(otherCustomer,supportInput,origin,supportPath)==HttpStatusCode.OK &&
            await Post(otherCustomer,supportInput with{message="پیام متفاوت"},origin,supportPath)==HttpStatusCode.Conflict,
            "ticket creation allows exact retries but rejects altered input with the same request key");
        await BrowserProof(otherWait.Token,guideTime:visit);
        var recorded=await guideCore.Database.SqlQuery<SupportProofRow>($"""
            SELECT t.Id, m.ProtectedBody FROM v2.GrowthSupportThreads t JOIN v2.GrowthSupportMessages m ON m.ThreadId=t.Id
            WHERE t.CustomerId={otherWait.Customer} AND m.AuthorId=t.CustomerId
              AND t.Subject={RestaurantOfferSupportHttp.Subject} AND NOT EXISTS
                  (SELECT 1 FROM v3.CentralTicketOrders o WHERE o.ThreadId=t.Id)
            """).ToListAsync();
        var ticketCount=await guideCore.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM v2.GrowthSupportThreads WHERE CustomerId={otherWait.Customer}
            """).SingleAsync();
        const string browserMessage="برای زمان مراجعه راهنمایی می‌خواهم.";
        check(ticketCount==priorTickets+2 && recorded.Count==2 &&
            recorded.All(r=>!r.ProtectedBody.AsSpan().SequenceEqual(System.Text.Encoding.UTF8.GetBytes(browserMessage))) &&
            recorded.Select(r=>System.Text.Encoding.UTF8.GetString(protection
                .CreateProtector("Kafe2.Growth.Support.v1",r.Id.ToString("N")).Unprotect(r.ProtectedBody)))
                .ToHashSet().SetEquals([supportInput.message,browserMessage]),
            "the two explicit referrals are encrypted, tied to the customer, unlinked to any order, and contain exactly the typed messages");
        await SetFixtureSupport(false);
        var browserOrder=await guideCore.Set<Purchase>().AsNoTracking()
            .SingleAsync(o=>o.OfferId==offerId && o.PayerId==otherWait.Customer);
        var browserPayment=await guideCore.Set<PurchasePayment>().AsNoTracking()
            .SingleAsync(p=>p.PurchaseId==browserOrder.Id);
        check(await guideCore.Set<Purchase>().CountAsync()==orderCount+1 &&
            await guideCore.Bookings.CountAsync()==reservationCount+1 &&
            await guideCore.Set<PurchasePayment>().CountAsync()==paymentCount+1 &&
            browserOrder.PayableRial==6_400_000 && browserPayment.TotalRial==6_400_000 &&
            browserPayment.State==PaymentState.Created &&
            !await guideCore.Set<GatewayAttempt>().AnyAsync(g=>g.PaymentId==browserPayment.Id),
            "browser confirmation and retry create one synthetic hold and unpaid order at the acknowledged amount without a gateway attempt");
        await ManagerModelProof.Run(guideCore,branch,SignIn,id=>Client(id),anon,authorized,otherCustomer,clock,
            managerToken=>BrowserProof(otherWait.Token,managerToken:managerToken),check);
        await ManualExpenseProof.Run(guideCore,fixture,branch,owner,clock,check,SignIn,id=>Client(id),anon,authorized,
            (expenseToken,review)=>BrowserProof(otherWait.Token,expenseToken:expenseToken,expenseReview:review),
            (financeToken,platform)=>BrowserProof(otherWait.Token,financeToken:financeToken,financePlatform:platform));
        await using var revokeScope=app.Services.CreateAsyncScope();
        check(await revokeScope.ServiceProvider.GetRequiredService<OrganizationSessions>().RevokeAsync(token) &&
            (await authorized.GetAsync(path)).StatusCode==HttpStatusCode.Unauthorized,"HTTPS revocation takes effect on the next request");
    }

    private sealed class FixedClock(DateTimeOffset utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utc;
    }
}
