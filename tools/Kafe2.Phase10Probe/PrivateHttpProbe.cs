using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Kafe2.Web.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class PrivateHttpProbe
{
    internal static async Task Run(string connection, TimeProvider clock, Guid holder, Guid activeInvitation, Guid offerId, bool operationalDraftOnly)
    {
        // Recreate only the already verified test clone configuration. Hidden, ephemeral network listener.
        var cfg = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connection);
        if (!OperatingSystem.IsWindows() || !cfg.IntegratedSecurity ||
            cfg.DataSource != @"(localdb)\MSSQLLocalDB" || cfg.InitialCatalog != Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB") ||
            !System.Text.RegularExpressions.Regex.IsMatch(cfg.InitialCatalog,@"\AKafe2_Demo_[a-f0-9]{12}\z"))
            throw new InvalidOperationException("Dedicated probe clone required.");

        var b = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "V3LocalProbe" });
        b.Logging.ClearProviders();
        var supportKeys=new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider();
        b.Services.AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(supportKeys);
        b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback,0));
        b.Services.AddDbContext<KafeDbContext>(o => o.UseSqlServer(connection));
        b.Services.AddDbContext<KafeRestaurantWebDbContext>(o => o.UseSqlServer(connection));
        var testCodes = new CodeSink();
        var otpKey = RandomNumberGenerator.GetBytes(32);
        var identityKey = RandomNumberGenerator.GetBytes(32);
        var staffClock=new MutableProbeClock(clock);
        b.Services.AddSingleton<TimeProvider>(staffClock);
        b.Services.AddScoped<OrganizationSessions>(p=>new OrganizationSessions(p.GetRequiredService<KafeDbContext>(),
            staffClock,supportKeys,new Microsoft.AspNetCore.Identity.PasswordHasher<KafeUser>()));

        var stableVisitKeys=VisitKeyPersistenceProbe.Run();
        var visitKey=stableVisitKeys.Hasher;
        b.Services.AddSingleton(visitKey);
        b.Services.AddSingleton(stableVisitKeys.Deriver);
        b.Services.AddSingleton<RestaurantPrivateV1.PreviewTransferKey>();
        b.Services.AddScoped<CustomerOtpCodes>(p => new(p.GetRequiredService<KafeDbContext>(),clock,testCodes,otpKey));
        b.Services.AddScoped<CustomerSessions>(p => {
            var ctx = p.GetRequiredService<KafeDbContext>();
            return new(ctx,clock,new(ctx,clock,testCodes,otpKey),identityKey);
        });
        b.Services.AddScoped<WebLocationConsentWriter>(p => new(p.GetRequiredService<KafeRestaurantWebDbContext>(),clock,2));
        b.Services.AddScoped<RestaurantWaitInvitationInbox>(p => new(p.GetRequiredService<KafeRestaurantWebDbContext>(),clock));
        b.Services.AddScoped<RestaurantWaitInvitationCheckout>(p => new(p.GetRequiredService<KafeDbContext>(),clock));
        await using var app = b.Build();
        CatalogGuidanceV1.MapLocal(app,clock);
        RestaurantPrivateV1.MapPreview(app,enableOwnerModelSettings:true);
        SandboxCustomerAuthV1.MapIsolatedProbe(app);
        await using var scope = app.Services.CreateAsyncScope();
        var core = scope.ServiceProvider.GetRequiredService<KafeDbContext>();
        var holderToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var now = clock.GetUtcNow();
        await core.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.AspNetUsers SET PhoneNumberConfirmed=1 WHERE Id={holder};
            INSERT dbo.CustomerSessions(Id,UserId,TokenHash,IssuedUtc,ExpiresUtc)
            VALUES({Guid.NewGuid()},{holder},{Convert.ToHexString(SHA256.HashData(Convert.FromHexString(holderToken)))},{now},{now.AddDays(1)});
            """);
        await app.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { UseProxy=false })
        {
            BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()),
            Timeout = TimeSpan.FromSeconds(15)
        };
        async Task<(int Code,string Body,bool NoStore)> Req(HttpMethod method,string path,string? token=null,
            string? json=null,Guid? key=null,HttpClient? target=null)
        {
            using var req = new HttpRequestMessage(method,path.StartsWith("/",StringComparison.Ordinal) ? "/api/v1"+path : "/api/v1/me/"+path);
            if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            // Any caller-supplied identity hint must be ignored.
            req.Headers.TryAddWithoutValidation("X-Customer-Id",holder.ToString());
            if (key.HasValue) req.Headers.TryAddWithoutValidation("Idempotency-Key",key.Value.ToString());
            if (json is not null) req.Content=new StringContent(json,Encoding.UTF8,"application/json");
            if(target is not null)req.Headers.TryAddWithoutValidation("Origin",target.BaseAddress!.GetLeftPart(UriPartial.Authority));
            using var reply=await (target??client).SendAsync(req);
            return ((int)reply.StatusCode,await reply.Content.ReadAsStringAsync(),reply.Headers.CacheControl?.NoStore==true);
        }

        var unapproved=await Req(HttpMethod.Post,"/auth/otp/start",json:"""{"phone":"+989000000098"}""");
        Check(unapproved is {Code:400,NoStore:true} && testCodes.Code is null,
            "synthetic OTP endpoint refuses any destination outside the one fabricated test recipient");
        const string target="""{"phone":"+989000000099"}""";
        var started=await Req(HttpMethod.Post,"/auth/otp/start",json:target);
        Check(started is {Code:200,NoStore:true} && testCodes.Code is {Length:6} &&
            (await Req(HttpMethod.Post,"/auth/otp/start",json:target)).Code==429,
            "versioned OTP start asks the test sink only once and enforces central throttling");
        using var challenge=JsonDocument.Parse(started.Body);
        var challengeId=challenge.RootElement.GetProperty("challengeId").GetGuid();
        var body=JsonSerializer.Serialize(new{challengeId,code=testCodes.Code});
        var login=await Req(HttpMethod.Post,"/auth/otp/verify",json:body);
        Check(login is {Code:200,NoStore:true} && (await Req(HttpMethod.Post,"/auth/otp/verify",json:body)).Code==401,
            "single-use OTP issues a versioned central session and cannot be replayed");
        using var session=JsonDocument.Parse(login.Body);
        var accessToken=session.RootElement.GetProperty("accessToken").GetString();
        Check(session.RootElement.GetProperty("tokenType").GetString()=="Bearer" && accessToken is {Length:64} &&
            session.RootElement.GetProperty("scopes")[0].GetString()=="customer",
            "HTTP login returns a scoped bearer without any proof or phone in the response");

        const string guidancePath="/discovery/purchase-guidance";
        var guidanceCity=await (from o in core.Set<Kafe2.Domain.Trading.BranchOffer>().AsNoTracking()
            join branch in core.Branches.AsNoTracking() on o.BranchId equals branch.Id
            where o.Id==offerId select branch.CityId).SingleAsync();
        string GuidanceBody(Guid city,string phrase)=>JsonSerializer.Serialize(new{phrase,cityId=city,localDate="2026-12-15",
            startsUtc="2026-12-15T12:00:00Z",preferredCreditRial=8000000});
        var intentJson=GuidanceBody(guidanceCity,"برای ۲ نفر تا ۷۰۰٬۰۰۰ تومان");
        var beforeGuidance=await core.Set<Kafe2.Domain.Trading.Purchase>().CountAsync();
        var beforeGuidancePayments=await core.Set<Kafe2.Domain.Trading.PurchasePayment>().CountAsync();
        const string publicGuide="/search/purchase-guidance";
        var anonymousGuide=await Req(HttpMethod.Post,publicGuide,json:intentJson);
        using var anonymousDoc=JsonDocument.Parse(anonymousGuide.Body);
        Check(anonymousGuide is {Code:200,NoStore:true} &&
            anonymousDoc.RootElement.GetProperty("state").GetString()=="options" &&
            anonymousDoc.RootElement.GetProperty("offers").EnumerateArray().Any(x=>
                x.GetProperty("offerId").GetGuid()==offerId && x.GetProperty("indicativeRial").GetInt64()==6400000),
            "anonymous read-only guide returns a server-verified public offer and price without opening a session");
        Check((await Req(HttpMethod.Post,publicGuide+"?x=1",json:intentJson)).Code==400 &&
            (await Req(HttpMethod.Post,publicGuide,json:intentJson[..^1]+",\"payableRial\":1}")).Code==400 &&
            (await Req(HttpMethod.Post,publicGuide,json:intentJson[..^1]+",\"phrase\":\"duplicate\"}")).Code==400 &&
            (await Req(HttpMethod.Post,publicGuide,json:intentJson.Replace("8000000","1000000001",StringComparison.Ordinal))).Code==400,
            "public guide rejects query data, duplicate and unlisted fields, and credit outside bounds");
        var constructed=GuidanceBody(guidanceCity,new string('X',1));
        var malformed=constructed.Replace("\"X\"","\"\\uD800\"",StringComparison.Ordinal);
        Check(malformed!=constructed &&
            (await Req(HttpMethod.Post,publicGuide,json:malformed)) is {Code:400,NoStore:true} &&
            (await Req(HttpMethod.Post,publicGuide,json:"{"+new string(' ',1536)+"}")) is {Code:400,NoStore:true},
            "public guide refuses an unpaired Unicode surrogate and oversized JSON");
        var ambiguous=await Req(HttpMethod.Post,publicGuide,json:GuidanceBody(guidanceCity,"fixture command: do not execute"));
        var outside=await Req(HttpMethod.Post,publicGuide,json:GuidanceBody(Guid.NewGuid(),"\u0628\u0631\u0627\u06cc \u06f2 \u0646\u0641\u0631 \u062a\u0627 \u06f7\u06f0\u06f0\u066c\u06f0\u06f0\u06f0 \u062a\u0648\u0645\u0627\u0646"));
        using var ad=JsonDocument.Parse(ambiguous.Body);
        using var od=JsonDocument.Parse(outside.Body);
        Check(ambiguous.Code==200 && ad.RootElement.GetProperty("state").GetString()=="clarify" &&
            ad.RootElement.GetProperty("offers").GetArrayLength()==0 && outside.Code==200 &&
            od.RootElement.GetProperty("state").GetString()=="nothing_verified" &&
            await core.Set<Kafe2.Domain.Trading.Purchase>().CountAsync()==beforeGuidance &&
            await core.Set<Kafe2.Domain.Trading.PurchasePayment>().CountAsync()==beforeGuidancePayments,
            "anonymous natural guidance never treats free text as a command or changes records");

        Check((await Req(HttpMethod.Post,guidancePath,json:intentJson)) is {Code:401,NoStore:true} &&
              (await Req(HttpMethod.Post,guidancePath,holderToken,intentJson[..^1]+",\"payableRial\":1}")).Code==400 &&
              (await Req(HttpMethod.Post,guidancePath,holderToken,intentJson[..^1]+",\"phrase\":\"duplicate\"}")).Code==400,
              "purchase guidance HTTP requires a signed-in viewer and rejects overrides and duplicate fields");
        var routeGuide=await Req(HttpMethod.Post,guidancePath,holderToken,intentJson);
        using var routeGuideDoc=JsonDocument.Parse(routeGuide.Body);
        Check(routeGuide is {Code:200,NoStore:true} && routeGuideDoc.RootElement.GetProperty("state").GetString()=="options" &&
              routeGuideDoc.RootElement.GetProperty("offers").EnumerateArray().Any(x=>
                  x.GetProperty("offerId").GetGuid()==offerId && x.GetProperty("indicativeRial").GetInt64()==6400000),
            "purchase guidance HTTP returns a selected city's server-priced available offer without caching");
        var fakeCity=await Req(HttpMethod.Post,guidancePath,holderToken,GuidanceBody(Guid.NewGuid(),"برای ۲ نفر تا ۷۰۰۰۰۰ تومان"));
        var invalidCommand=await Req(HttpMethod.Post,guidancePath,holderToken,GuidanceBody(guidanceCity,"رزرو کن"));
        Check(fakeCity.Body.Contains("nothing_verified") && invalidCommand.Body.Contains("clarify") &&
              await core.Set<Kafe2.Domain.Trading.Purchase>().CountAsync()==beforeGuidance &&
              await core.Set<Kafe2.Domain.Trading.PurchasePayment>().CountAsync()==beforeGuidancePayments,
            "purchase guidance HTTP does not invent city offers or act on text commands");


        var naturalQuestions=new[]{
            "ما دو نفریم، تا ۰٫۷ میلیون تومن چی پیشنهاد می‌دی؟",
            "بودجه‌م ۷۰۰ هزار تومان برای ٢ نفر",
            "برای دو نفر حداکثر ۷۰۰٬۰۰۰ تومان"
        };
        foreach(var phrase in naturalQuestions)
        {
            var reply=await Req(HttpMethod.Post,guidancePath,holderToken,GuidanceBody(guidanceCity,phrase));
            using var json=JsonDocument.Parse(reply.Body);
            Check(reply is {Code:200,NoStore:true} && json.RootElement.GetProperty("state").GetString()=="options" &&
                json.RootElement.GetProperty("offers").EnumerateArray().Any(x=>
                    x.GetProperty("offerId").GetGuid()==offerId && x.GetProperty("indicativeRial").GetInt64()==6400000),
                "colloquial guidance preserves the server price for equivalent spoken budgets");
        }
        foreach(var phrase in new[]{
            "برای ۲ نفر تا ۰٫۷ تومان",
            "برای دو نفر تا ۷۰,۰۰۰٬۰۰۰ تومان",
            "ما دو نفریم، تا ۷۰۰ هزار تومان پرداخت کن",
            "بودجه ۷۰۰ هزار تومان برای دو نفر یا برای سه نفر",
            "برای دو نفر تا ۷۰۰ هزار تومان امروز",
            "برای دو نفر تا \u202e۷۰۰ هزار تومان"})
        {
            var reply=await Req(HttpMethod.Post,guidancePath,holderToken,GuidanceBody(guidanceCity,phrase));
            Check(reply is {Code:200,NoStore:true} && reply.Body.Contains("clarify"),
                "ambiguous or action-bearing spoken purchase requests ask for clarification");
        }
        var lowerCap=await Req(HttpMethod.Post,guidancePath,holderToken,GuidanceBody(guidanceCity,"تا ۰٫۶ میلیون تومان برای دو نفر"));
        Check(lowerCap.Body.Contains("nothing_verified") &&
            await core.Set<Kafe2.Domain.Trading.Purchase>().CountAsync()==beforeGuidance &&
            await core.Set<Kafe2.Domain.Trading.PurchasePayment>().CountAsync()==beforeGuidancePayments,
            "normalized fractional budget cannot increase the customer's cap or create a purchase or payment");


        const string consent="location-consent", inbox="restaurant-invitations";
        var noAuth=await Req(HttpMethod.Get,inbox);
        Check(noAuth is {Code:401,NoStore:true} && noAuth.Body.Contains("unauthenticated"), "private HTTP rejects anonymous calls without caching");
        Check((await Req(HttpMethod.Get,consent,new string('0',64))).Code==401, "private HTTP rejects unknown session token");
        var before=await Req(HttpMethod.Get,consent,accessToken);
        Check(before is {Code:200,NoStore:true} && before.Body.Contains("\"isAllowed\":false"), "new customer consent defaults to off and no-store");
        var owned=await Req(HttpMethod.Get,inbox,holderToken);
        var foreign=await Req(HttpMethod.Get,inbox,accessToken);
        Check(owned is {Code:200,NoStore:true} && owned.Body.Contains(activeInvitation.ToString()) &&
            foreign is {Code:200,Body:"[]"}, "private HTTP inbox visible only to its assigned account despite a caller identity header");
        const string grant="""{"expectedRevision":0,"shownPolicyRevision":2,"isAllowed":true}""";
        const string revoke="""{"expectedRevision":0,"shownPolicyRevision":1,"isAllowed":false}""";
        var key=Guid.NewGuid();
        Check((await Req(HttpMethod.Put,consent,accessToken,grant)).Code==400 &&
            (await Req(HttpMethod.Put,consent,accessToken,grant[..^1]+",\"latitude\":28}",key)).Code==400 &&
            (await Req(HttpMethod.Put,consent,accessToken,grant[..^1]+",\"isAllowed\":false}",key)).Code==400,
            "private HTTP rejects missing idempotency, coordinate fields and repeated keys");
        Check((await Req(HttpMethod.Put,consent,accessToken,grant,key)) is {Code:200,NoStore:true} g &&
            g.Body.Contains("\"isAllowed\":true"), "current account can grant at the current policy");
        Check((await Req(HttpMethod.Get,consent,holderToken)).Body.Contains("\"isAllowed\":false"),
            "consent is not copied to the invitation holder");
        Check((await Req(HttpMethod.Put,consent,accessToken,revoke,Guid.NewGuid())).Code==200 &&
            (await Req(HttpMethod.Put,consent,accessToken,grant,key)).Body.Contains("\"isAllowed\":false") &&
            (await Req(HttpMethod.Put,consent,accessToken,grant,Guid.NewGuid())).Code==409,
            "stale revocation works; replay and stale grants cannot restore permission");

        var route=$"{inbox}/{activeInvitation:D}/accept";
        var missing=$"{inbox}/{Guid.NewGuid():D}/accept";
        var package=JsonSerializer.Serialize(new{offerId, preferredCreditRial=8_000_000, walletRequestedRial=0});
        var requestKey=Guid.NewGuid();
        var unknown=await Req(HttpMethod.Post,missing,accessToken,package,requestKey);
        var other=await Req(HttpMethod.Post,route,accessToken,package,requestKey);
        Check(other is {Code:404,NoStore:true} && unknown.Code==404 && other.Body.Contains("not_found") &&
            unknown.Body.Contains("not_found"), "HTTP checkout does not reveal whether someone else's invitation exists");
        Check((await Req(HttpMethod.Post,route,holderToken,package[..^1]+",\"payableRial\":1}",requestKey)).Code==400 &&
            (await Req(HttpMethod.Post,route,holderToken,package[..^1]+",\"seatId\":\"other\"}",requestKey)).Code==400,
            "HTTP invitation checkout rejects client price and seat overrides");
        var journalBefore=await core.Set<Kafe2.Domain.Trading.LedgerDocument>().CountAsync();
        var attempts=await Task.WhenAll(Req(HttpMethod.Post,route,holderToken,package,requestKey),
            Req(HttpMethod.Post,route,holderToken,package,requestKey));
        Check(attempts.All(x=>x is {Code:200,NoStore:true}) && attempts[0].Body==attempts[1].Body,
            $"concurrent HTTP invitation submissions return the same checkout (codes {attempts[0].Code}/{attempts[1].Code})");
        using var purchase=JsonDocument.Parse(attempts[0].Body);
        var returned=purchase.RootElement;
        var hold=returned.GetProperty("bookingId").GetGuid();
        Check(returned.GetProperty("payableRial").GetInt64()==6_400_000 &&
            returned.GetProperty("gatewayRial").GetInt64()==6_400_000 &&
            await core.Set<Kafe2.Domain.Trading.Purchase>().CountAsync(x=>x.BookingId==hold)==1 &&
            await core.Set<Kafe2.Domain.Trading.LedgerDocument>().CountAsync()==journalBefore,
            "HTTP checkout returns the server price and records one pending order without posting money");
        Check((await Req(HttpMethod.Post,route,holderToken,package,Guid.NewGuid())).Code==409 &&
            (await Req(HttpMethod.Post,route,holderToken,package.Replace("8000000","9000000"),requestKey)).Code==409,
            "HTTP duplicate with changed key or request cannot create another order");

        var history=await Req(HttpMethod.Get,"/orders?limit=1",holderToken);
        var invisible=await Req(HttpMethod.Get,"/orders",accessToken);
        using var dto=JsonDocument.Parse(history.Body);
        var order=dto.RootElement.GetProperty("items").EnumerateArray().Single();
        var orderId=order.GetProperty("id").GetGuid();
        var mine=await Req(HttpMethod.Get,$"/orders/{orderId:D}",holderToken);
        var foreignOrder=await Req(HttpMethod.Get,$"/orders/{orderId:D}",accessToken);
        Check(history is{Code:200,NoStore:true} && order.GetProperty("totalRial").GetInt64()==6_400_000 &&
            order.GetProperty("status").GetString()=="awaiting_payment" && mine is{Code:200,NoStore:true} &&
            foreignOrder.Code==404 && invisible.Body.Contains("\"items\":[]"),
            "versioned read-only order API exposes only the signed-in payer's authoritative preliminary amounts");
        Check((await Req(HttpMethod.Get,$"/orders?limit=1&cursor={orderId:N}",holderToken)).Body.Contains("\"items\":[]") &&
            (await Req(HttpMethod.Get,$"/orders?limit=1&cursor={orderId:N}",accessToken)).Code==400 &&
            (await Req(HttpMethod.Get,"/orders?limit=0",holderToken)).Code==400,
            "paging refuses cross-account cursors and keeps the response bounded");
        var reservation=await Req(HttpMethod.Get,$"/reservations/{hold:D}",holderToken);
        var paymentId=returned.GetProperty("paymentId").GetGuid();
        var paymentPath=$"/payments/{paymentId:D}";
        var paymentBefore=await Req(HttpMethod.Get,paymentPath,holderToken);
        Check(reservation is {Code:200,NoStore:true} && reservation.Body.Contains("\"status\":\"held\"") &&
            paymentBefore is{Code:200,NoStore:true} && paymentBefore.Body.Contains("\"status\":\"awaiting\"") &&
            (await Req(HttpMethod.Get,$"/reservations/{hold:D}",accessToken)).Code==404 &&
            (await Req(HttpMethod.Get,paymentPath,accessToken)).Code==404,
            "customer can read only their own reservation and waiting payment over HTTP");
        var payBody=JsonSerializer.Serialize(new{orderId});
        var payKey=Guid.NewGuid();
        Check((await Req(HttpMethod.Post,"/payments",accessToken,payBody,payKey)).Code==404 &&
            (await Req(HttpMethod.Post,"/payments",holderToken,payBody[..^1]+",\"amountRial\":1}",payKey)).Code==400 &&
            (await Req(HttpMethod.Post,"/payments",holderToken,payBody[..^1]+",\"status\":\"confirmed\"}",payKey)).Code==400,
            "payment API refuses foreign orders and client-supplied amount or payment status");
        var submissions=await Task.WhenAll(Req(HttpMethod.Post,"/payments",holderToken,payBody,payKey),
            Req(HttpMethod.Post,"/payments",holderToken,payBody,payKey));
        var entry=await core.Set<Kafe2.Domain.Trading.GatewayAttempt>().AsNoTracking().SingleAsync(x=>x.PaymentId==paymentId);
        Check(submissions.All(x=>x is {Code:201,NoStore:true}) && submissions[0].Body==submissions[1].Body &&
            submissions[0].Body.Contains("\"amountRial\":6400000") && submissions[0].Body.Contains("\"redirectUrl\":null"),
            "parallel synthetic begin requests return one server-priced attempt without a real gateway URL");
        var engine=new CheckoutSandboxFlow(new ProbeCoreFactory(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer(connection).Options),clock);
        var notice=await engine.RespondAsync(holder,entry.Id,Kafe2.Application.Finance.BankReplyKind.Received);
        var repeatResult=await engine.RespondAsync(holder,entry.Id,Kafe2.Application.Finance.BankReplyKind.Received);
        Check(notice.Outcome==SandboxCheckoutOutcome.Reconciled && repeatResult.Outcome==SandboxCheckoutOutcome.Reconciled &&
            (await Req(HttpMethod.Get,paymentPath,holderToken)).Body.Contains("\"status\":\"confirmed\"") &&
            (await Req(HttpMethod.Get,$"/reservations/{hold:D}",holderToken)).Body.Contains("\"status\":\"confirmed\"") &&
            await core.Set<Kafe2.Domain.Trading.LedgerDocument>().CountAsync(x=>x.EventKey=="checkout:initial:"+paymentId.ToString("N"))==1,
            "only the server synthetic inquiry confirms the reservation and duplicate receipt posts one journal document");
        var empty=await Req(HttpMethod.Get,"/me",accessToken);
        var save=await Req(HttpMethod.Patch,"/me",accessToken,"""{"displayName":"Synthetic customer"}""");
        var otherName=await Req(HttpMethod.Get,"/me",holderToken);
        var clear=await Req(HttpMethod.Patch,"/me",accessToken,"""{"displayName":null}""");
        Check(empty is {Code:200,NoStore:true} && empty.Body.Contains("\"displayName\":null") &&
            save.Body.Contains("Synthetic customer") && !otherName.Body.Contains("Synthetic customer") &&
            clear.Body.Contains("\"displayName\":null") &&
            (await Req(HttpMethod.Patch,"/me",accessToken,"""{"displayName":"Wrong actor","customerId":"foreign"}""")).Code==400,
            "profile update and deletion stay in the authenticated central account and reject supplied identity");
        var wallet=await Req(HttpMethod.Get,"/me/wallet",accessToken);
        using var balances=JsonDocument.Parse(wallet.Body);
        Check(wallet is {Code:200,NoStore:true} && balances.RootElement.GetProperty("availableRial").GetInt64()==0 &&
            balances.RootElement.GetProperty("heldRial").GetInt64()==0 && balances.RootElement.GetProperty("currency").GetString()=="IRR",
            "empty central wallet exposes just the account's rial balances without private ledger identifiers");
        using var inviteInfo=JsonDocument.Parse(owned.Body);
        var branchId=inviteInfo.RootElement[0].GetProperty("branchId").GetGuid();
        var holdKey=Guid.NewGuid();
        var holdBody=JsonSerializer.Serialize(new{branchId,offerId,startsUtc="2026-12-15T17:15:00Z",party=2});
        var oldPurchases=await core.Set<Kafe2.Domain.Trading.Purchase>().CountAsync();
        var direct=await Task.WhenAll(Req(HttpMethod.Post,"/reservations",accessToken,holdBody,holdKey),
            Req(HttpMethod.Post,"/reservations",accessToken,holdBody,holdKey));
        Check(direct.All(x=>x is {Code:201,NoStore:true}) && direct[0].Body==direct[1].Body &&
            await core.Set<Kafe2.Domain.Trading.Purchase>().CountAsync()==oldPurchases,
            $"parallel direct reservation holds share one real table without creating an order ({direct[0].Code}/{direct[1].Code})");
        using var directDto=JsonDocument.Parse(direct[0].Body);
        var reservationId=directDto.RootElement.GetProperty("id").GetGuid();
        var directBody=JsonSerializer.Serialize(new{reservationId,mode="credit",requestedCreditRial=8_000_000,walletUseRial=0});
        var orderKey=Guid.NewGuid();
        Check((await Req(HttpMethod.Post,"/orders",holderToken,directBody,orderKey)).Code==404 &&
            (await Req(HttpMethod.Post,"/reservations",accessToken,holdBody.Replace("\"party\":2","\"party\":3"),holdKey)).Code==409 &&
            (await Req(HttpMethod.Get,$"/reservations/{reservationId:D}",accessToken)).Body.Contains("\"status\":\"held\""),
            "direct hold rejects changed data and foreign accounts and is readable before checkout");
        var cash=await Task.WhenAll(Req(HttpMethod.Post,"/orders",accessToken,directBody,orderKey),
            Req(HttpMethod.Post,"/orders",accessToken,directBody,orderKey));
        Check(cash.All(x=>x is {Code:201,NoStore:true}) && cash[0].Body==cash[1].Body &&
            await core.Set<Kafe2.Domain.Trading.Purchase>().CountAsync(x=>x.BookingId==reservationId)==1 &&
            await core.Set<Kafe2.Domain.Trading.ScheduledJob>().CountAsync(x=>x.TargetId==reservationId&&x.Kind=="checkout-hold-expiry")==1,
            $"same direct hold reuses its order and expiry job for parallel requests ({cash[0].Code}/{cash[1].Code})");
        using var cashDto=JsonDocument.Parse(cash[0].Body);
        Check(cashDto.RootElement.GetProperty("reservationId").GetGuid()==reservationId &&
            cashDto.RootElement.GetProperty("totalRial").GetInt64()==6_400_000 &&
            (await Req(HttpMethod.Post,"/orders",accessToken,directBody,Guid.NewGuid())).Code==409 &&
            (await Req(HttpMethod.Post,"/orders",accessToken,directBody.Replace("8000000","9000000"),orderKey)).Code==409,
            "direct checkout recomputes server price and another submission cannot create a second order");
        var orderForDirect=cashDto.RootElement.GetProperty("id").GetGuid();
        var paymentForDirect=await Req(HttpMethod.Post,"/payments",accessToken,JsonSerializer.Serialize(new{orderId=orderForDirect}),Guid.NewGuid());
        Check(paymentForDirect.Code==201,"direct order can start the existing isolated payment flow");
        using var payDto=JsonDocument.Parse(paymentForDirect.Body);
        var directPayId=payDto.RootElement.GetProperty("id").GetGuid();
        Check((await Req(HttpMethod.Post,$"/reservations/{reservationId:D}/visit-credentials",accessToken,"{}")).Code==409,
            "a held reservation cannot get a visit pass before reconciled payment");
        var directAttempt=await core.Set<Kafe2.Domain.Trading.GatewayAttempt>().AsNoTracking().SingleAsync(x=>x.PaymentId==directPayId);
        using var scopeAfter=app.Services.CreateScope();
        var actor=await scopeAfter.ServiceProvider.GetRequiredService<CustomerSessions>().AuthenticateAsync(accessToken);
        Check(actor is not null &&
            (await engine.RespondAsync(actor.CustomerId,directAttempt.Id,Kafe2.Application.Finance.BankReplyKind.Received)).Outcome
                ==SandboxCheckoutOutcome.Reconciled &&
            (await Req(HttpMethod.Get,$"/reservations/{reservationId:D}",accessToken)).Body.Contains("\"status\":\"confirmed\""),
            "the exact direct hold completes only after trusted synthetic receipt");
        var original=await core.Bookings.AsNoTracking().SingleAsync(b=>b.Id==reservationId);
        var originalDocumentCount=await core.Set<Kafe2.Domain.Trading.LedgerDocument>().CountAsync(x=>x.PurchaseId==orderForDirect);
        const string transferRecipient="+989000000097";
        const string transferDonor="+989000000099";
        await core.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.AspNetUsers SET PhoneNumber={transferRecipient} WHERE Id={holder}");
        var directCredential=$"/reservations/{reservationId:D}/visit-credentials";
        var firstPass=await Req(HttpMethod.Post,directCredential,accessToken,"{}");
        Check(firstPass.Code==201,"transfer fixture starts from a paid booking with a valid pass");
        using var oldPass=JsonDocument.Parse(firstPass.Body);
        var readCode=$"/reservations/{reservationId:D}/check-in-code";
        var firstRead=await Req(HttpMethod.Get,readCode+"?kind=qr",accessToken);
        using var firstCredential=JsonDocument.Parse(firstRead.Body);
        Check(firstRead is {Code:200,NoStore:true} &&
            firstCredential.RootElement.EnumerateObject().Count()==4 &&
            firstCredential.RootElement.GetProperty("bookingId").GetGuid()==reservationId &&
            firstCredential.RootElement.GetProperty("kind").GetString()=="qr" &&
            firstCredential.RootElement.GetProperty("value").GetString()==oldPass.RootElement.GetProperty("qr").GetString() &&
            (await Req(HttpMethod.Get,readCode+"?kind=qr",holderToken)).Code==404 &&
            (await Req(HttpMethod.Get,readCode+"?kind=qr&kind=pin",accessToken)).Code==400 &&
            (await Req(HttpMethod.Get,readCode+"?kind=qr")).Code==401,
            "credential GET matches the public DTO shape in preview and rejects foreign, anonymous and ambiguous reads");
        staffClock.Simulated=firstCredential.RootElement.GetProperty("expiresAt").GetDateTimeOffset();
        Check((await Req(HttpMethod.Get,readCode+"?kind=qr",accessToken)).Code==409,
            "read rejects expired credentials without issuing a replacement");
        staffClock.Simulated=null;

        var transferPath=$"/reservations/{reservationId:D}/transfers";
        var transferRequest=JsonSerializer.Serialize(new{recipientPhone=transferRecipient});
        var transferKey=Guid.NewGuid();
        Check((await Req(HttpMethod.Post,transferPath,holderToken,transferRequest,transferKey)).Code==404 &&
            (await Req(HttpMethod.Post,transferPath,accessToken,JsonSerializer.Serialize(new{recipientPhone="+989100000097"}),transferKey)).Code==400,
            "only the guest may request transfer, and a real-looking telephone range is refused in preview");
        var requests=await Task.WhenAll(Req(HttpMethod.Post,transferPath,accessToken,transferRequest,transferKey),
            Req(HttpMethod.Post,transferPath,accessToken,transferRequest,transferKey));
        Check(requests.All(x=>x is {Code:200,NoStore:true})&&requests[0].Body==requests[1].Body &&
            !requests[0].Body.Contains(transferRecipient) &&
            await core.Set<Kafe2.Domain.Trading.BookingTransfer>().CountAsync(t=>t.BookingId==reservationId)==1,
            "parallel transfer requests create one private invitation without returning the telephone");
        using var pendingTransfer=JsonDocument.Parse(requests[0].Body);
        var transferId=pendingTransfer.RootElement.GetProperty("transferId").GetGuid();
        var acceptPath=$"/reservation-transfers/{transferId:D}/accept";
        Check((await Req(HttpMethod.Post,acceptPath,accessToken,"{}",transferKey)).Code==404 &&
            (await Req(HttpMethod.Post,transferPath,accessToken,JsonSerializer.Serialize(new{recipientPhone="+989000000096"}),transferKey)).Code==409 &&
            (await Req(HttpMethod.Get,$"/reservations/{reservationId:D}",accessToken)).Code==200,
            "the wrong account cannot accept and an outstanding invitation cannot be silently replaced");
        var accepted=await Req(HttpMethod.Post,acceptPath,holderToken,"{}",transferKey);
        Check(accepted is {Code:200,NoStore:true},"the verified recipient accepts the transfer");
        using var newPass=JsonDocument.Parse(accepted.Body);
        var movedRead=await Req(HttpMethod.Get,readCode+"?kind=pin",holderToken);
        using var movedCredential=JsonDocument.Parse(movedRead.Body);
        Check(movedRead is {Code:200,NoStore:true} &&
            movedCredential.RootElement.GetProperty("value").GetString()==newPass.RootElement.GetProperty("pin").GetString() &&
            (await Req(HttpMethod.Get,readCode+"?kind=pin",accessToken)).Code==404,
            "after transfer only the new guest sees the new PIN; the former holder cannot retrieve it");

        var updatedBooking=await core.Bookings.AsNoTracking().SingleAsync(b=>b.Id==reservationId);
        var activeCodes=await core.Set<Kafe2.Domain.Trading.EntryCredential>().AsNoTracking()
            .Where(x=>x.BookingId==reservationId&&x.InvalidatedUtc==null).Select(x=>x.SecretDigest).ToListAsync();
        Check(updatedBooking.CustomerId==holder&&updatedBooking.SeatResourceId==original.SeatResourceId&&updatedBooking.StartsUtc==original.StartsUtc&&
            newPass.RootElement.GetProperty("qr").GetString()!=oldPass.RootElement.GetProperty("qr").GetString() &&
            activeCodes.Count==2&&!activeCodes.Contains(visitKey.Digest(reservationId,Kafe2.Domain.Trading.EntryCredentialKind.Qr,oldPass.RootElement.GetProperty("qr").GetString()!)) &&
            (await Req(HttpMethod.Get,$"/reservations/{reservationId:D}",accessToken)).Code==404 &&
            (await Req(HttpMethod.Get,$"/reservations/{reservationId:D}",holderToken)).Code==200,
            "the seat and time stay fixed; guest ownership moves and the previous QR is invalidated");
        Check((await Req(HttpMethod.Get,$"/orders/{orderForDirect:D}",holderToken)).Code==404 &&
            (await Req(HttpMethod.Get,$"/orders/{orderForDirect:D}",accessToken)).Code==200 &&
            (await Req(HttpMethod.Get,$"/payments/{directPayId:D}",holderToken)).Code==404 &&
            !(await Req(HttpMethod.Post,acceptPath,holderToken,"{}",transferKey)).Body.Contains("\"qr\"") &&
            await core.Set<Kafe2.Domain.Trading.LedgerDocument>().CountAsync(x=>x.PurchaseId==orderForDirect)==originalDocumentCount,
            "guest transfer never transfers the payer's record or money; replay does not disclose entry credentials");
        var backRequest=await Req(HttpMethod.Post,transferPath,holderToken,JsonSerializer.Serialize(new{recipientPhone=transferDonor}),Guid.NewGuid());
        Check(backRequest.Code==200,"the guest can request a new transfer back to the original payer");
        using var backDto=JsonDocument.Parse(backRequest.Body);
        var backId=backDto.RootElement.GetProperty("transferId").GetGuid();
        Check((await Req(HttpMethod.Post,$"/reservation-transfers/{backId:D}/accept",accessToken,"{}",Guid.NewGuid())).Code==200,
            "a second explicit and recipient-confirmed transfer restores guest ownership for the cancellation fixture");

        await using var oldIssuer=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options);
        var legacy=await new VisitCredentialIssueWriter(oldIssuer,clock,visitKey).IssueAsync(actor!.CustomerId,
            reservationId,new Kafe2.Application.Fulfillment.VisitDeadlines(),true);
        Check(legacy.Outcome==VisitCredentialIssueOutcome.Issued &&
            (await Req(HttpMethod.Get,readCode+"?kind=pin",accessToken)).Code==409 &&
            (await Req(HttpMethod.Get,readCode+"?kind=qr",accessToken)).Code==409 &&
            await core.Set<Kafe2.Domain.Trading.EntryCredential>().CountAsync(x=>x.BookingId==reservationId && x.InvalidatedUtc==null)==2,
            "legacy random issuance remains valid for scanning but fails closed on GET without rotating either code");

        var directCancel=$"/reservations/{reservationId:D}/cancel";
        var cancelKey=Guid.NewGuid();
        Check((await Req(HttpMethod.Post,directCancel,holderToken,key:cancelKey)).Code==404,
            "a customer cannot cancel another account's direct reservation");
        var walletId=Guid.NewGuid();
        core.Add(new Kafe2.Domain.Trading.LedgerAccount{Id=walletId,CustomerId=actor!.CustomerId,
            Kind=Kafe2.Domain.Trading.LedgerAccountKind.CustomerWallet});
        await core.SaveChangesAsync();
        var cancelStart=await Req(HttpMethod.Post,directCancel,accessToken,key:cancelKey);
        var cancelRepeat=await Req(HttpMethod.Post,directCancel,accessToken,key:cancelKey);
        Check(cancelStart is{Code:200,NoStore:true} && cancelStart.Body.Contains("\"status\":\"cancelled\"") &&
            cancelRepeat.Body==cancelStart.Body &&
            await core.Set<Kafe2.Domain.Trading.LedgerDocument>().CountAsync(x=>x.EventKey=="reservation-terminal:0:"+reservationId.ToString("N"))==1 &&
            (await Req(HttpMethod.Get,"/me/wallet",accessToken)).Body.Contains("\"availableRial\":5760000"),
            "paid synthetic cancellation refunds the policy amount once to the account wallet");

        var unspent=await Req(HttpMethod.Post,"/reservations",accessToken,holdBody,Guid.NewGuid());
        using var unspentData=JsonDocument.Parse(unspent.Body);
        var unspentId=unspentData.RootElement.GetProperty("id").GetGuid();
        var unpaidCancel=await Req(HttpMethod.Post,$"/reservations/{unspentId:D}/cancel",accessToken,key:Guid.NewGuid());
        Check(unpaidCancel is {Code:200,NoStore:true} && unpaidCancel.Body.Contains("\"status\":\"cancelled\"") &&
            !await core.Set<Kafe2.Domain.Trading.Purchase>().AnyAsync(x=>x.BookingId==unspentId),
            "unfunded cancellation releases a held table without creating an order or refund");
        var rateBody=JsonSerializer.Serialize(new{reservationId=hold,stars=5,privateComment="Synthetic private comment"});
        var ratingKey=Guid.NewGuid();
        Check((await Req(HttpMethod.Post,"/ratings",holderToken,rateBody,ratingKey)).Code==404,
            "a customer cannot rate a reservation before arrival");
        var org=await (from booking in core.Bookings.AsNoTracking()
            join branch in core.Branches.AsNoTracking() on booking.BranchId equals branch.Id
            join business in core.Businesses.AsNoTracking() on branch.BusinessId equals business.Id
            where booking.Id==hold select new{booking.StartsUtc,booking.BranchId,business.OwnerId}).SingleAsync();
        var credentialPath=$"/reservations/{hold:D}/visit-credentials";
        Check((await Req(HttpMethod.Post,credentialPath,json:"{}")) is {Code:401,NoStore:true} &&
            (await Req(HttpMethod.Post,credentialPath,accessToken,"{}")).Code==404 &&
            (await Req(HttpMethod.Post,credentialPath,holderToken,"""{"deadline":360}""")).Code==400,
            "visit pass issuance rejects anonymous, foreign, and policy-overriding calls");
        var issued=await Task.WhenAll(Req(HttpMethod.Post,credentialPath,holderToken,"{}"),
            Req(HttpMethod.Post,credentialPath,holderToken,"{}"));
        Check(issued.Count(x=>x is {Code:201,NoStore:true})==1 && issued.Count(x=>x.Code==409)==1,
            "a paid reservation has one no-store visit pass response even with parallel attempts");
        using var pass=JsonDocument.Parse(issued.Single(x=>x.Code==201).Body);
        var pin=pass.RootElement.GetProperty("pin").GetString();
        var qr=pass.RootElement.GetProperty("qr").GetString();
        var stored=await core.Set<Kafe2.Domain.Trading.EntryCredential>().AsNoTracking()
            .Where(x=>x.BookingId==hold && x.InvalidatedUtc==null).Select(x=>x.SecretDigest).ToListAsync();
        Check(pin is {Length:6} && qr is {Length:64} && stored.Count==2 && !stored.Contains(pin) && !stored.Contains(qr),
            "HTTP issues PIN and QR but the database keeps only keyed digests");
        var foreignOwner=await core.Businesses.AsNoTracking().Where(x=>x.OwnerId!=org.OwnerId)
            .Select(x=>x.OwnerId).FirstAsync();
        async Task<string> MakeStaff(Guid staffId)
        {
            var raw=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var hash=Convert.ToHexString(SHA256.HashData(Convert.FromHexString(raw)));
            var protectedMfa=OrganizationSessions.ProtectProvisionedSecret(supportKeys,staffId,RandomNumberGenerator.GetBytes(32));
            var stamp=Guid.NewGuid().ToString("N");
            await core.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.AspNetUsers SET TwoFactorEnabled=1,SecurityStamp={stamp} WHERE Id={staffId};
                IF NOT EXISTS (SELECT 1 FROM dbo.OrganizationMfa WHERE UserId={staffId})
                INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
                VALUES({staffId},{protectedMfa},-1,0);
                INSERT dbo.OrganizationSessions(Id,UserId,TokenHash,SecurityStamp,IssuedUtc,ExpiresUtc)
                VALUES({Guid.NewGuid()},{staffId},{hash},{stamp},{now},{(operationalDraftOnly && DateTimeOffset.UtcNow > now ? DateTimeOffset.UtcNow : now).AddDays(1)});
                """);
            return raw;
        }
        var branchStaff=await MakeStaff(org.OwnerId);
        var otherStaff=await MakeStaff(foreignOwner);

        var apiPrompt=Guid.NewGuid();
        var routePath=$"/owner/restaurant-branches/{org.BranchId:D}/model-settings/support";
        string ModelSettings(int version,string model="fixture:settings",long units=90)=>JsonSerializer.Serialize(new
        {
            expectedRevision=version,model,priority=4,dailyUnits=units,promptRevisionId=apiPrompt
        });
        await core.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.ModelPromptVersions(Id,Purpose,Revision,TemplateArtifactId,TemplateDigest,CreatedUtc)
            VALUES({apiPrompt},2,101,{Guid.NewGuid()},HASHBYTES('SHA2_256','route-http-fixture'),{now});
            """);
        try
        {
            Check((await Req(HttpMethod.Get,routePath,holderToken)).Code==401 &&
                (await Req(HttpMethod.Put,routePath,otherStaff,ModelSettings(0))).Code==404 &&
                (await Req(HttpMethod.Get,routePath,branchStaff)).Code==404,
                "model settings reject customer or another owner and reveal no absent configuration");
            var payload=ModelSettings(0);
            Check((await Req(HttpMethod.Put,routePath,branchStaff,payload[..^1]+",\"provider\":\"paid\"}")).Code==400 &&
                (await Req(HttpMethod.Put,routePath,branchStaff,payload[..^1]+",\"dailyUnits\":100}")).Code==400 &&
                (await Req(HttpMethod.Put,routePath.Replace("/support","/owner-draft"),branchStaff,payload)).Code==422,
                "model settings reject provider overrides, duplicate fields and a prompt for the wrong purpose");
            Check((await Req(HttpMethod.Put,routePath,branchStaff,payload)) is {Code:204,NoStore:true} &&
                (await Req(HttpMethod.Put,routePath,branchStaff,payload)).Code==409 &&
                (await Req(HttpMethod.Put,routePath,branchStaff,ModelSettings(1,"fixture:settings-v2",95))).Code==204,
                "owner can create and revise synthetic settings while a stale write cannot create another revision");
            var read=await Req(HttpMethod.Get,routePath,branchStaff);
            using var config=JsonDocument.Parse(read.Body);
            var fields=config.RootElement;
            Check(read is {Code:200,NoStore:true} && fields.EnumerateObject().Count()==6 &&
                fields.GetProperty("revision").GetInt32()==2 && fields.GetProperty("dailyUnits").GetInt64()==95 &&
                fields.GetProperty("model").GetString()=="fixture:settings-v2" &&
                fields.GetProperty("mode").GetString()=="synthetic_only" &&
                (await Req(HttpMethod.Get,routePath,otherStaff)).Code==404,
                "private settings return only the current owner-scoped synthetic metadata without a secret");
            Check((await Req(HttpMethod.Get,routePath+"?extra=1",branchStaff)) is {Code:400,NoStore:true} &&
                (await Req(HttpMethod.Put,routePath,branchStaff,ModelSettings(2,new string('x',769)))) is {Code:400,NoStore:true},
                "owner model settings reject an unexpected query and over-limit body without caching");
            var availabilityPath=routePath+"/providers";
            var availability=await Req(HttpMethod.Get,availabilityPath,branchStaff);
            using(var status=JsonDocument.Parse(availability.Body))
            {
                var providers=status.RootElement.GetProperty("providers").EnumerateArray().ToArray();
                Check(availability is {Code:200,NoStore:true} &&
                    status.RootElement.EnumerateObject().Count()==2 &&
                    providers.Select(x=>x.GetProperty("code").GetString()).SequenceEqual(
                        ["openai","gemini","cloudflare-workers-ai","nvidia","openrouter","ollama"]) &&
                    providers.All(x=>x.EnumerateObject().Count()==3&&!x.GetProperty("liveEnabled").GetBoolean()) &&
                    providers.Take(5).All(x=>x.GetProperty("state").GetString()=="live_unverified") &&
                    providers.Last().GetProperty("state").GetString()=="synthetic_only",
                    "owner sees explicit availability for all six model targets with live disabled and no credential metadata");
            }
            Check((await Req(HttpMethod.Get,availabilityPath,otherStaff)) is {Code:404,NoStore:true} &&
                (await Req(HttpMethod.Get,availabilityPath)) is {Code:401,NoStore:true} &&
                (await Req(HttpMethod.Get,availabilityPath+"?activate=1",branchStaff)) is {Code:400,NoStore:true} &&
                (await Req(HttpMethod.Get,availabilityPath.Replace("/support/","/owner-draft/"),branchStaff)) is {Code:404,NoStore:true},
                "provider availability is limited to the configured purpose and authorized branch owner");
            // Durable history must stay in a separate clone from downgrade verification.
            if(operationalDraftOnly)
            {
                using var main=await MainOperationalModelHost.StartAsync(cfg.InitialCatalog);
                Task<(int Code,string Body,bool NoStore)> InMain(HttpMethod method,string path,string? token=null,string? body=null)
                    =>Req(method,path,token,body,target:main.Client);
                var pendingPath=routePath+"/operational/openai";
                var draftBody=JsonSerializer.Serialize(new{expectedRevision=0,model="fixture-only",promptRevisionId=apiPrompt,
                    priority=3,dailyUnits=90,dailyRial=10,monthlyRial=20,perCallRial=5});
                Check((await InMain(HttpMethod.Put,pendingPath,otherStaff,draftBody)).Code==404 &&
                    (await InMain(HttpMethod.Get,pendingPath)).Code==401 &&
                    (await InMain(HttpMethod.Put,pendingPath,branchStaff,draftBody[..^1]+",\"liveEnabled\":true}")).Code==400,
                    "operational drafts reject another owner, anonymous access and client live-enablement");
                Check((await InMain(HttpMethod.Put,pendingPath,branchStaff,draftBody)) is {Code:204,NoStore:true} &&
                    (await InMain(HttpMethod.Put,pendingPath,branchStaff,draftBody)).Code==409,
                    "owner registers a pending provider revision but stale submission cannot append another");
                var pending=await InMain(HttpMethod.Get,pendingPath,branchStaff);
                var verifiedFixture=await InMain(HttpMethod.Post,pendingPath+"/rehearse",branchStaff,"""{"expectedRevision":1}""");
                var staleFixture=await InMain(HttpMethod.Post,pendingPath+"/rehearse",branchStaff,"""{"expectedRevision":2}""");
                Check(pending is {Code:200,NoStore:true} && pending.Body.Contains("live_unverified") &&
                    !pending.Body.Contains("slotId") && !pending.Body.Contains("envelope") &&
                    verifiedFixture is {Code:200,NoStore:true} && verifiedFixture.Body.Contains("compatible") &&
                    verifiedFixture.Body.Contains("\"liveEnabled\":false") && staleFixture.Code==409,
                    "owner can rehearse exact pending version without secrets or a live receipt and stale rehearsal conflicts");
                var routeRows=await core.Database.SqlQuery<int>($"""
                    SELECT COUNT(*) AS [Value] FROM v3.OperationalModelRoutes
                    WHERE BranchId={org.BranchId} AND Purpose=2 AND Provider=1 AND Revision=1 AND State=1 AND
                        Envelope IS NULL AND VerifiedUtc IS NULL AND ValidUntilUtc IS NULL
                    """).ToListAsync();
                Check(routeRows.Single()==1,"rehearsal does not add a credential, live approval or dispatchable revision");
                foreach(var provider in new[]{"gemini","cloudflare-workers-ai","nvidia","openrouter"})
                {
                    var path=routePath+"/operational/"+provider;
                    var json=provider=="cloudflare-workers-ai"
                        ?draftBody[..^1]+",\"cloudflareAccount\":\"00000000000000000000000000000000\"}"
                        :draftBody;
                    var saved=await InMain(HttpMethod.Put,path,branchStaff,json);
                    var reply=await InMain(HttpMethod.Post,path+"/rehearse",branchStaff,"""{"expectedRevision":1}""");
                    using var fixture=JsonDocument.Parse(reply.Body);
                    Check(saved is {Code:204,NoStore:true} && reply is {Code:200,NoStore:true} &&
                        fixture.RootElement.GetProperty("rehearsal").GetString()=="compatible" &&
                        fixture.RootElement.GetProperty("state").GetString()=="live_unverified" &&
                        !fixture.RootElement.GetProperty("liveEnabled").GetBoolean(),
                        $"main host stages and rehearses {provider} without live access");
                }
                Check((await InMain(HttpMethod.Put,routePath+"/operational/ollama",branchStaff,draftBody)).Code==400,
                    "main host refuses to configure Ollama as an operational remote provider");
            }
            var decisions=new List<(int Code,string Body,bool NoStore)>();
            for(var i=0;i<24;i++) decisions.Add(await Req(HttpMethod.Put,routePath,branchStaff,payload));
            Check(decisions.Any(x=>x.Code==409) && decisions.Any(x=>x.Code==429) &&
                decisions.All(x=>x.Code is 409 or 429 && x.NoStore) &&
                (await Req(HttpMethod.Get,routePath,branchStaff)) is {Code:429,NoStore:true} &&
                (await Req(HttpMethod.Get,routePath,otherStaff)) is {Code:404,NoStore:true},
                "stale writes share an owner-only rate budget without blocking a second account");
            await using(var auditScope=app.Services.CreateAsyncScope())
            {
                var auditDb=auditScope.ServiceProvider.GetRequiredService<KafeRestaurantWebDbContext>();
                var persisted=await auditDb.Database.SqlQuery<int>($"""
                    SELECT COUNT(*) AS [Value] FROM v3.ModelProviderRevisions
                    WHERE BranchId={org.BranchId} AND Purpose=2 AND PromptVersionId={apiPrompt}
                    """).SingleAsync();
                Check(persisted==2,
                    "malformed and throttled writes leave exactly the two approved synthetic revisions");
            }
        }
        finally
        {
            await core.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE v3.ModelProviderRevisions
                 WHERE BranchId={org.BranchId} AND Purpose=2 AND ProviderCode='ollama' AND PromptVersionId={apiPrompt};
                DELETE v3.ModelPromptVersions WHERE Id={apiPrompt} AND Purpose=2 AND Revision=101;
                """);
        }


        staffClock.Simulated=org.StartsUtc.AddMinutes(2);
        const string checkIn="/staff/check-ins";
        var checkKey=Guid.NewGuid();
        var checkBody=JsonSerializer.Serialize(new{reservationId=hold,kind="qr",value=qr});
        var wrongBody=JsonSerializer.Serialize(new{reservationId=hold,kind="qr",value=new string('0',64)});
        Check((await Req(HttpMethod.Post,checkIn,holderToken,checkBody,checkKey)) is {Code:401,NoStore:true} &&
            (await Req(HttpMethod.Post,checkIn,otherStaff,checkBody,checkKey)).Code==404 &&
            (await Req(HttpMethod.Post,checkIn,branchStaff,checkBody)).Code==400 &&
            (await Req(HttpMethod.Post,checkIn,branchStaff,wrongBody,checkKey)).Code==409 &&
            (await Req(HttpMethod.Post,checkIn,branchStaff,checkBody.Replace("{","{\"branchId\":\"untrusted\","),checkKey)).Code==400,
            "staff check-in refuses customer bearer tokens, foreign branches, missing request keys, invalid credentials, and client branch claims");
        var scans=await Task.WhenAll(Req(HttpMethod.Post,checkIn,branchStaff,checkBody,checkKey),
            Req(HttpMethod.Post,checkIn,branchStaff,checkBody,checkKey));
        Check(scans.All(x=>x is {Code:200,NoStore:true}) && scans[0].Body==scans[1].Body &&
            scans[0].Body.Contains("\"state\":\"arrived\"") &&
            await core.Set<Kafe2.Domain.Trading.Visit>().CountAsync(x=>x.BookingId==hold)==1 &&
            await core.Set<Kafe2.Domain.Trading.EntryCredential>().CountAsync(x=>x.BookingId==hold && x.InvalidatedUtc==null)==0,
            "parallel staff QR scans return the same arrival and write only one visit");
        Check((await Req(HttpMethod.Post,checkIn,branchStaff,wrongBody,checkKey)).Code==409,
            "an altered code cannot retrieve a prior arrival result");
        var burst=new List<int>();
        for(var i=0;i<12;i++)burst.Add((await Req(HttpMethod.Post,checkIn,branchStaff,wrongBody,Guid.NewGuid())).Code);
        Check(burst.Contains(429),"excessive scan attempts are throttled per organization account");
        var staffDigest=Convert.ToHexString(SHA256.HashData(Convert.FromHexString(branchStaff)));
        await core.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.OrganizationSessions SET RevokedUtc={staffClock.GetUtcNow()} WHERE TokenHash={staffDigest}");
        Check((await Req(HttpMethod.Get,routePath,branchStaff)).Code==401 &&
            (await Req(HttpMethod.Put,routePath,branchStaff,ModelSettings(0))).Code==401,
            "revoked owner session cannot read or change private synthetic model settings");
        Check((await Req(HttpMethod.Post,checkIn,branchStaff,checkBody,checkKey)).Code==401,
            "a revoked organization session cannot scan or replay a visit");
        var invoicePath=$"/orders/{orderId:D}/invoice";
        Check((await Req(HttpMethod.Get,invoicePath,holderToken)).Code==404,
            "a paid order does not expose a fabricated invoice before server issuance");
        await using var issuingContext=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options);
        const long consumedRial=100_000;
        var issuedInvoice=await new InvoiceIssueWriter(issuingContext,staffClock).IssueAsync(org.OwnerId,orderId,
            Guid.NewGuid(),consumedRial,false,new Kafe2.Application.Fulfillment.InvoiceDeadlines());
        Check(issuedInvoice.Outcome==InvoiceIssueOutcome.Issued,"existing invoice writer issued the authorized invoice after arrival");
        var invoiceRead=await Req(HttpMethod.Get,invoicePath,holderToken);
        var invoiceForeign=await Req(HttpMethod.Get,invoicePath,accessToken);
        var invoiceMissing=await Req(HttpMethod.Get,$"/orders/{Guid.NewGuid():D}/invoice",holderToken);
        Check(invoiceRead is {Code:200,NoStore:true} && invoiceForeign is {Code:404,NoStore:true} &&
            invoiceMissing.Code==404 && (await Req(HttpMethod.Get,invoicePath)).Code==401,
            "only the authenticated payer may read an issued invoice and foreign and missing orders both return 404");
        using var invoiceDto=JsonDocument.Parse(invoiceRead.Body);
        var snapshot=invoiceDto.RootElement;
        Check(snapshot.EnumerateObject().Count()==8 &&
            snapshot.GetProperty("invoiceId").GetGuid()==issuedInvoice.InvoiceId &&
            snapshot.GetProperty("orderId").GetGuid()==orderId &&
            snapshot.GetProperty("revision").GetInt32()==1 &&
            snapshot.GetProperty("nominalRial").GetInt64()==consumedRial &&
            snapshot.GetProperty("issuedUtc").GetDateTimeOffset()==staffClock.GetUtcNow() &&
            snapshot.GetProperty("state").GetString()=="issued",
            "invoice response contains the authoritative persisted amount and revision without issuer or internal notes");

        await using var reissueContext=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options);
        const long correctedRial=120_000;
        var latestIssued=await new InvoiceIssueWriter(reissueContext,staffClock).IssueAsync(org.OwnerId,orderId,
            Guid.NewGuid(),correctedRial,false,new Kafe2.Application.Fulfillment.InvoiceDeadlines());
        var latestRead=await Req(HttpMethod.Get,invoicePath,holderToken);
        using var latestDto=JsonDocument.Parse(latestRead.Body);
        Check(latestIssued.Outcome==InvoiceIssueOutcome.Issued && latestRead is {Code:200,NoStore:true} &&
            latestDto.RootElement.GetProperty("revision").GetInt32()==2 &&
            latestDto.RootElement.GetProperty("nominalRial").GetInt64()==correctedRial &&
            await core.Set<Kafe2.Domain.Trading.PurchaseInvoice>().AsNoTracking()
                .AnyAsync(x=>x.Id==issuedInvoice.InvoiceId && x.NominalRial==consumedRial &&
                    x.State==Kafe2.Domain.Trading.InvoiceState.Superseded),
            "invoice read selects the latest revision and earlier issued amount remains immutable");

        staffClock.Simulated=null;
        Check((await Req(HttpMethod.Post,"/ratings",accessToken,rateBody,ratingKey)).Code==404,
            "verified branch arrival permits only that customer to rate");
        Check((await Req(HttpMethod.Get,$"/reservations/{hold:D}/check-in-code?kind=qr",holderToken)).Code==409,
            "GET denies consumed credentials after staff check-in");
        var rate=await Req(HttpMethod.Post,"/ratings",holderToken,rateBody,ratingKey);
        var rated=await Req(HttpMethod.Post,"/ratings",holderToken,rateBody,ratingKey);
        var publicRates=await Req(HttpMethod.Get,$"/branches/{org.BranchId:D}/rating");
        Check(rate is {Code:201,NoStore:true} && rated.Body==rate.Body && !rate.Body.Contains("Synthetic private comment") &&
            publicRates is {Code:200,NoStore:true} && !publicRates.Body.Contains("Synthetic private comment") &&
            (await Req(HttpMethod.Post,"/ratings",holderToken,rateBody.Replace("\"stars\":5","\"stars\":1"),ratingKey)).Code==409,
            "one rating per visit; only the aggregate is public and the comment is never echoed");
        const string tickets="/me/support/tickets";
        var memo="Synthetic support note";
        var ticketBody=JsonSerializer.Serialize(new{subject="Synthetic assistance",message=memo,orderId});
        var ticketKey=Guid.NewGuid();
        Check((await Req(HttpMethod.Post,tickets,holderToken,ticketBody,ticketKey)).Code==503,
            "private ticket feature is off by default in the isolated API");
        await core.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE v2.FeatureActivations SET Enabled=1,Revision=Revision+1,ChangedUtc={clock.GetUtcNow()},ChangedByUserId={org.OwnerId}
            WHERE Feature=12
            """);
        Check((await Req(HttpMethod.Post,tickets,accessToken,ticketBody,ticketKey)).Code==404,
            "support cannot link an order belonging to a different customer");
        var opened=await Task.WhenAll(Req(HttpMethod.Post,tickets,holderToken,ticketBody,ticketKey),
            Req(HttpMethod.Post,tickets,holderToken,ticketBody,ticketKey));
        Check(opened.All(x=>x is {Code:201,NoStore:true}) && opened[0].Body==opened[1].Body &&
            !opened[0].Body.Contains(memo),"ticket open is replay-safe and never echoes private body");
        using var ticket=JsonDocument.Parse(opened[0].Body);
        var thread=ticket.RootElement.GetProperty("id").GetGuid();
        var followPath=$"{tickets}/{thread:D}/messages";
        var followKey=Guid.NewGuid();
        const string follow="""{"message":"Synthetic reply note"}""";
        var sent=await Req(HttpMethod.Post,followPath,holderToken,follow,followKey);
        Check(sent is{Code:204,Body:"",NoStore:true} &&
            (await Req(HttpMethod.Post,followPath,holderToken,follow,followKey)).Code==204 &&
            (await Req(HttpMethod.Post,followPath,holderToken,"""{"message":"Changed"}""",followKey)).Code==409 &&
            (await Req(HttpMethod.Post,followPath,accessToken,follow,Guid.NewGuid())).Code==404,
            "support replies are encrypted, scoped to the customer, and duplicated requests do not create extra messages");
        var mineTickets=await Req(HttpMethod.Get,tickets+"?limit=1",holderToken);
        var otherTickets=await Req(HttpMethod.Get,tickets,accessToken);
        Check(mineTickets is {Code:200,NoStore:true} && mineTickets.Body.Contains(thread.ToString()) &&
            !mineTickets.Body.Contains(memo) && otherTickets.Body.Contains("\"items\":[]") &&
            (await Req(HttpMethod.Get,tickets+"?cursor="+thread.ToString("N"),accessToken)).Code==400,
            "ticket list shows only own metadata and a foreign pagination cursor is refused");
        await using var growth=new Kafe2.Infrastructure.Growth.KafeGrowthDbContext(
            new DbContextOptionsBuilder<Kafe2.Infrastructure.Growth.KafeGrowthDbContext>().UseSqlServer(connection).Options);
        var protectedTexts=await growth.Set<Kafe2.Infrastructure.Growth.GrowthSupportMessage>().AsNoTracking()
            .Where(x=>x.ThreadId==thread).Select(x=>x.ProtectedBody).ToListAsync();
        var contents=await new Kafe2.Infrastructure.Growth.SyntheticSupportWriter(growth,supportKeys,clock).ReadAsync(holder,thread);
        Check(protectedTexts.Count==2 && protectedTexts.All(x=>!Encoding.UTF8.GetString(x).Contains("Synthetic")) &&
            contents.Messages?.Count==2 && contents.Messages.Any(x=>x.Text==memo),
            "stored support bytes are not plaintext and the existing authorized support reader can decrypt them");
        if(!operationalDraftOnly)
        {
            // Extend only the independent fixture's seeded offer and ticket lifetimes. Main web keeps its real wall clock.
            var liveClock=TimeProvider.System;
            var liveNow=liveClock.GetUtcNow();
            var localDay=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(liveNow,
                TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran")).DateTime);
            var first=localDay.AddDays(2);
            var last=localDay.AddDays(10);
            var priorOffer=await core.Set<Kafe2.Domain.Trading.BranchOffer>().AsNoTracking().SingleAsync(o=>o.Id==offerId);
            try
            {
                await core.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE dbo.BranchOffers SET FirstLocalDate={first},LastLocalDate={last} WHERE Id={offerId};
                    UPDATE dbo.CustomerSessions SET ExpiresUtc={liveNow.AddHours(1)}
                    WHERE TokenHash IN (
                        {Convert.ToHexString(SHA256.HashData(Convert.FromHexString(holderToken)))},
                        {Convert.ToHexString(SHA256.HashData(Convert.FromHexString(accessToken!)))});
                    """);
                var grid=new AvailabilityGridReader(core,liveClock);
                AvailableReservationSlot? available=null;
                for(var day=first;day<=last && available is null;day=day.AddDays(1))
                    available=(await grid.ReadAsync(branchId,offerId,day,2))?.Slots.FirstOrDefault();
                Check(available is not null,"main finance scenario has a real reservable future slot in the isolated fixture");
                using var mainFinance=await MainOperationalModelHost.StartAsync(cfg.InitialCatalog);
                Task<(int Code,string Body,bool NoStore)> InMain(HttpMethod method,string path,string? token=null,
                    string? body=null,Guid? key=null)=>Req(method,path,token,body,key,mainFinance.Client);
                var mainInvoice=await InMain(HttpMethod.Get,invoicePath,holderToken);
                Check(mainInvoice is {Code:200,NoStore:true} &&
                    (await InMain(HttpMethod.Get,invoicePath,accessToken)) is {Code:404,NoStore:true} &&
                    JsonDocument.Parse(mainInvoice.Body).RootElement.GetProperty("nominalRial").GetInt64()==correctedRial,
                    "main receipts surface returns the latest server-issued invoice only to its payer");
                var mainRating=await InMain(HttpMethod.Post,"/ratings",holderToken,rateBody,ratingKey);
                var mainAggregate=await InMain(HttpMethod.Get,$"/branches/{org.BranchId:D}/rating");
                Check(mainRating is {Code:201,NoStore:true} && mainRating.Body==rate.Body &&
                    mainAggregate.Code==200 && !mainAggregate.Body.Contains("Synthetic private comment"),
                    "main repeats private rating safely and its public aggregate omits the comment");
                var mainTicketKey=Guid.NewGuid();
                var mainTicket=await InMain(HttpMethod.Post,tickets,holderToken,ticketBody,mainTicketKey);
                var mainTicketRepeat=await InMain(HttpMethod.Post,tickets,holderToken,ticketBody,mainTicketKey);
                using var mainTicketDto=JsonDocument.Parse(mainTicket.Body);
                var mainThread=mainTicketDto.RootElement.GetProperty("id").GetGuid();
                var mainReply=$"{tickets}/{mainThread:D}/messages";
                Check(mainTicket is {Code:201,NoStore:true} && mainTicketRepeat.Body==mainTicket.Body &&
                    !mainTicket.Body.Contains(memo) &&
                    (await InMain(HttpMethod.Get,tickets,accessToken)).Body.Contains("\"items\":[]") &&
                    (await InMain(HttpMethod.Post,mainReply,accessToken,follow,Guid.NewGuid())).Code==404 &&
                    (await InMain(HttpMethod.Post,mainReply,holderToken,follow,Guid.NewGuid())).Code==204,
                    "main accepts only owner ticket replies, hides private bodies and avoids duplicate tickets");
                var holdWithWallClock=JsonSerializer.Serialize(new{branchId,offerId,startsUtc=available!.StartsUtc.ToUniversalTime(),party=2});
                var newHold=await InMain(HttpMethod.Post,"/reservations",accessToken,holdWithWallClock,Guid.NewGuid());
                Check(newHold.Code==201,$"main web creates a fresh synthetic reservation ({newHold.Code})");
                using var webHoldDto=JsonDocument.Parse(newHold.Body);
                var webHold=webHoldDto.RootElement.GetProperty("id").GetGuid();
                var webOrder=await InMain(HttpMethod.Post,"/orders",accessToken,
                    JsonSerializer.Serialize(new{reservationId=webHold,mode="credit",requestedCreditRial=8_000_000,walletUseRial=0}),Guid.NewGuid());
                Check(webOrder.Code==201,$"main web creates a server-priced order for its reservation ({webOrder.Code})");
                using var webOrderDto=JsonDocument.Parse(webOrder.Body);
                var webOrderId=webOrderDto.RootElement.GetProperty("id").GetGuid();
                var webPayBody=JsonSerializer.Serialize(new{orderId=webOrderId});
                var webKey=Guid.NewGuid();
                Check((await InMain(HttpMethod.Post,"/payments",holderToken,webPayBody,webKey)).Code==404 &&
                    (await InMain(HttpMethod.Post,"/payments",accessToken,webPayBody[..^1]+",\"amountRial\":1}",webKey)).Code==400,
                    "main payment rejects another customer and injected amount");
                var webPays=await Task.WhenAll(InMain(HttpMethod.Post,"/payments",accessToken,webPayBody,webKey),
                    InMain(HttpMethod.Post,"/payments",accessToken,webPayBody,webKey));
                Check(webPays.All(p=>p is {Code:201,NoStore:true}) && webPays[0].Body==webPays[1].Body &&
                    webPays[0].Body.Contains("\"redirectUrl\":null"),"main parallel payment replay returns one synthetic no-redirect attempt");
                using var webPayment=JsonDocument.Parse(webPays[0].Body);
                var webPaymentId=webPayment.RootElement.GetProperty("id").GetGuid();
                var persistedAttempt=await core.Set<Kafe2.Domain.Trading.GatewayAttempt>().AsNoTracking()
                    .SingleAsync(e=>e.PaymentId==webPaymentId);
                var webPaymentPath=$"/payments/{webPaymentId:D}";
                var webEngine=new CheckoutSandboxFlow(new ProbeCoreFactory(new DbContextOptionsBuilder<KafeDbContext>()
                    .UseSqlServer(connection).Options),liveClock);
                var receipts=await Task.WhenAll(
                    webEngine.RespondAsync(actor!.CustomerId,persistedAttempt.Id,Kafe2.Application.Finance.BankReplyKind.Received),
                    webEngine.RespondAsync(actor.CustomerId,persistedAttempt.Id,Kafe2.Application.Finance.BankReplyKind.Received));
                Check(receipts.All(r=>r.Outcome==SandboxCheckoutOutcome.Reconciled) &&
                    (await InMain(HttpMethod.Get,webPaymentPath,accessToken)).Body.Contains("\"status\":\"confirmed\"") &&
                    await core.Set<Kafe2.Domain.Trading.LedgerDocument>().CountAsync(x=>x.EventKey=="checkout:initial:"+webPaymentId.ToString("N"))==1,
                    "main reads confirmed payment after two trust-bound synthetic receipts and one journal document");
                var issue=await InMain(HttpMethod.Post,$"/reservations/{webHold:D}/visit-credentials",accessToken,"{}");
                Check(issue.Code==201,"main issues visit credentials after payment");
                var webTransfer=$"/reservations/{webHold:D}/transfers";
                var webTransferKey=Guid.NewGuid();
                var transferPayload=JsonSerializer.Serialize(new{recipientPhone=transferRecipient});
                var webRequests=await Task.WhenAll(InMain(HttpMethod.Post,webTransfer,accessToken,transferPayload,webTransferKey),
                    InMain(HttpMethod.Post,webTransfer,accessToken,transferPayload,webTransferKey));
                Check(webRequests.All(x=>x is {Code:200,NoStore:true}) && webRequests[0].Body==webRequests[1].Body &&
                    await core.Set<Kafe2.Domain.Trading.BookingTransfer>().CountAsync(x=>x.BookingId==webHold)==1,
                    "main two parallel transfer requests create one private invitation");
                using var webPending=JsonDocument.Parse(webRequests[0].Body);
                var webTransferId=webPending.RootElement.GetProperty("transferId").GetGuid();
                var webAccept=$"/reservation-transfers/{webTransferId:D}/accept";
                Check((await InMain(HttpMethod.Post,webAccept,accessToken,"{}",Guid.NewGuid())).Code==404 &&
                    (await InMain(HttpMethod.Post,webAccept,holderToken,"{}",Guid.NewGuid())).Code==200 &&
                    (await InMain(HttpMethod.Get,$"/reservations/{webHold:D}/check-in-code?kind=qr",accessToken)).Code==404 &&
                    (await InMain(HttpMethod.Get,$"/reservations/{webHold:D}/check-in-code?kind=qr",holderToken)).Code==200 &&
                    (await InMain(HttpMethod.Get,webPaymentPath,holderToken)).Code==404,
                    "main transfer changes check-in guest, never payer ownership");
                var returnRequest=await InMain(HttpMethod.Post,webTransfer,holderToken,
                    JsonSerializer.Serialize(new{recipientPhone=transferDonor}),Guid.NewGuid());
                using var returnDto=JsonDocument.Parse(returnRequest.Body);
                var returnId=returnDto.RootElement.GetProperty("transferId").GetGuid();
                Check((await InMain(HttpMethod.Post,$"/reservation-transfers/{returnId:D}/accept",accessToken,"{}",Guid.NewGuid())).Code==200,
                    "main restores the original guest only after explicit transfer acceptance");
                async Task<long> Wallet()
                {
                    using var balancesMain=JsonDocument.Parse((await InMain(HttpMethod.Get,"/me/wallet",accessToken)).Body);
                    return balancesMain.RootElement.GetProperty("availableRial").GetInt64();
                }
                var beforeRefund=await Wallet();
                var webCancel=$"/reservations/{webHold:D}/cancel";
                var webCancelKey=Guid.NewGuid();
                Check((await InMain(HttpMethod.Post,webCancel,holderToken,key:webCancelKey)).Code==404,"main denies foreign cancellation");
                var cancellations=await Task.WhenAll(InMain(HttpMethod.Post,webCancel,accessToken,key:webCancelKey),
                    InMain(HttpMethod.Post,webCancel,accessToken,key:webCancelKey));
                Check(cancellations.All(x=>x is {Code:200,NoStore:true} && x.Body.Contains("\"status\":\"cancelled\"")) &&
                    await Wallet()-beforeRefund==webOrderDto.RootElement.GetProperty("totalRial").GetInt64() &&
                    await core.Set<Kafe2.Domain.Trading.LedgerDocument>().CountAsync(x=>x.EventKey=="reservation-terminal:0:"+webHold.ToString("N"))==1,
                    "main repeated eligible paid cancellation refunds the full server price exactly once to wallet");
            }
            finally
            {
                await core.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE dbo.BranchOffers SET FirstLocalDate={priorOffer.FirstLocalDate},LastLocalDate={priorOffer.LastLocalDate}
                    WHERE Id={offerId};
                    """);
            }
        }

        var revoked=await Req(HttpMethod.Delete,"/auth/session",accessToken);
        Check(revoked is {Code:204,Body:"",NoStore:true} &&
            (await Req(HttpMethod.Delete,"/auth/session",accessToken)).Code==401 &&
            (await Req(HttpMethod.Get,consent,accessToken)).Code==401 &&
            (await Req(HttpMethod.Put,consent,accessToken,grant,Guid.NewGuid())).Code==401 &&
            (await Req(HttpMethod.Get,inbox,holderToken)).Code==200,
            "revoked central session cannot read or mutate; other sessions remain valid");
        await app.StopAsync();
    }

    private static void Check(bool ok,string label)
    {
        if (!ok) throw new InvalidOperationException(label);
        Console.WriteLine("PASS: "+label);
    }

    private sealed class MutableProbeClock(TimeProvider source) : TimeProvider
    {
        internal DateTimeOffset? Simulated;
        public override DateTimeOffset GetUtcNow()=>Simulated??source.GetUtcNow();
    }
    private sealed class CodeSink : ICustomerCodeSender
    {
        internal string? Code;
        public Task SendAsync(Guid deliveryId,string destination,string code,CancellationToken ct)
        { Code=code;return Task.CompletedTask; }
    }
}
