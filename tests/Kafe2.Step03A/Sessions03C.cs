using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Net.Http.Headers;

sealed class SessionTestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; }
    public override DateTimeOffset GetUtcNow() => Now;
}

static class Sessions03C
{
    public static async Task VerifySharedClient(NormalFactory host, Actor[] actors, TestSender sender,
        Func<byte[], string> code)
    {
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = true
        });
        client.DefaultRequestHeaders.Add("Origin","https://localhost");
        (string Role, string Route)[] areas = [
            ("admin","/ui13/organization/manager"), ("marketer","/ui13/organization/marketer"),
            ("owner","/ui13/organization/owner"), ("customer","/ui13/customer")
        ];
        var active = new HashSet<string>();
        async Task VerifySessions(string stage)
        {
            foreach (var (role, route) in areas)
            {
                using var response = await client.GetAsync(route+"/sessions");
                var expected = active.Contains(role) ? HttpStatusCode.OK : HttpStatusCode.Unauthorized;
                if(response.StatusCode!=expected) throw new CheckFailed($"{stage}: {role} {response.StatusCode}, expected {expected}");
            }
            Console.WriteLine("PASS shared HTTPS client: "+stage);
        }
        await VerifySessions("no active role before login");
        foreach (var (role, route) in areas)
        {
            HttpResponseMessage response;
            if (role=="customer")
            {
                var mobile=TestSender.Mobile;
                using var request=await client.PostAsJsonAsync(route+"/challenge",new { mobile });
                if(request.StatusCode!=HttpStatusCode.OK)throw new CheckFailed("customer synthetic challenge");
                var id=(await request.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("challengeId").GetGuid();
                if(sender.Id!=id || sender.Code is null)throw new CheckFailed("synthetic fixture provider");
                response=await client.PostAsJsonAsync(route+"/signin",new { mobile, challengeId=id, code=sender.Code, rememberBrowser=false });
            }
            else
            {
                var actor=actors.Single(x=>x.Path==role);
                response=await client.PostAsJsonAsync(route+"/signin",new { actor.Login, actor.Password, code=code(actor.Secret), rememberBrowser=false });
            }
            using (response)
                if(response.StatusCode!=HttpStatusCode.NoContent)throw new CheckFailed(role+" sign-in "+response.StatusCode);
            active.Add(role);
            await VerifySessions("after sign-in of "+role);
        }
        foreach (var (role, route) in areas.Reverse())
        {
            using var response=await client.PostAsJsonAsync(route+"/signout",new {});
            if(response.StatusCode!=HttpStatusCode.NoContent)throw new CheckFailed(role+" signout "+response.StatusCode);
            active.Remove(role);
            await VerifySessions("after sign-out of "+role);
        }
        Console.WriteLine("PASS 9/9 shared-cookie states, 36 endpoint assertions. TestServer; not a browser.");
    }

    public static async Task Verify(NormalFactory host, Actor[] actors, TestSender sender,
        SessionTestClock clock, Func<byte[],DateTimeOffset,string> generate)
    {
        // TestServer only. Keep the final issuance near real UTC for the web cookie's Max-Age.
        _ = host.Server;
        var total=0;
        foreach(var role in new[]{"admin","marketer","owner","customer"})
        {
            bool customer=role=="customer";
            var area=customer?"/ui13/customer":"/ui13/organization/"+(role=="admin"?"manager":role);
            var ttl=customer?TimeSpan.FromDays(7):TimeSpan.FromHours(8);
            void Check(bool ok,string step){if(!ok)throw new CheckFailed(role+" "+step);}
            void Pass(string result){total++;Console.WriteLine($"PASS {role} {result}");}
            HttpClient Client()
            {
                var c=host.CreateClient(new WebApplicationFactoryClientOptions {
                    BaseAddress=new Uri("https://localhost"),AllowAutoRedirect=false,HandleCookies=true});
                c.DefaultRequestHeaders.Add("Origin","https://localhost");
                return c;
            }
            async Task Anonymous(HttpClient c)
            {
                using var r=await c.GetAsync(area+"/sessions");
                Check(r.StatusCode==HttpStatusCode.Unauthorized,"expected anonymous 401");
            }
            async Task Login(HttpClient c,bool remember)
            {
                await Anonymous(c);
                HttpResponseMessage response;
                if(customer)
                {
                    var mobile=TestSender.Mobile;
                    using var issued=await c.PostAsJsonAsync(area+"/challenge",new {mobile});
                    Check(issued.StatusCode==HttpStatusCode.OK,"challenge "+issued.StatusCode);
                    var id=(await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("challengeId").GetGuid();
                    Check(sender.Id==id&&sender.Code!=null,"test delivery");
                    response=await c.PostAsJsonAsync(area+"/signin",new {mobile,challengeId=id,code=sender.Code,rememberBrowser=remember});
                }
                else
                {
                    var a=actors.Single(x=>x.Path==role);
                    response=await c.PostAsJsonAsync(area+"/signin",new {a.Login,a.Password,code=generate(a.Secret,clock.Now),rememberBrowser=remember});
                }
                using var signed=response;
                Check(signed.StatusCode==HttpStatusCode.NoContent,"signin "+signed.StatusCode);
                var cookie=SetCookieHeaderValue.Parse(signed.Headers.GetValues("Set-Cookie").Single());
                Check(cookie.Secure&&cookie.HttpOnly&&cookie.SameSite==Microsoft.Net.Http.Headers.SameSiteMode.Strict,"cookie flags");
                if(!remember)Check(cookie.MaxAge==null&&cookie.Expires==null,"session cookie");
                else
                {
                    var remaining=clock.Now+ttl-DateTimeOffset.UtcNow;
                    Check(cookie.MaxAge is { } duration && duration>TimeSpan.Zero && duration<=ttl &&
                        Math.Abs((duration-remaining).TotalSeconds)<5,"remember TTL");
                }
            }
            async Task State(HttpClient c,DateTimeOffset current,DateTimeOffset latest,int count)
            {
                using var r=await c.GetAsync(area+"/sessions");
                Check(r.StatusCode==HttpStatusCode.OK,"sessions "+r.StatusCode);
                var summary=await r.Content.ReadFromJsonAsync<JsonElement>();
                var items=summary.GetProperty("sessions");
                Check(items.GetArrayLength()==count,"active count");
                var own=items.EnumerateArray().Single(x=>x.GetProperty("isCurrent").GetBoolean());
                Check(own.GetProperty("issuedUtc").GetDateTimeOffset()==current &&
                    own.GetProperty("expiresUtc").GetDateTimeOffset()==current+ttl,"issued and expires");
                Check(summary.GetProperty("lastSuccessfulLoginUtc").GetDateTimeOffset()==latest,"last login");
            }
            using var first=Client();
            using var second=Client();
            using var third=Client();
            var now=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var t1=now.AddMinutes(-4);
            var t2=now.AddMinutes(-2);
            clock.Now=t1;
            await Login(first,false);
            await State(first,t1,t1,1);
            Pass("anonymous 401 -> sign-in 204 -> current session 200; remember off, first login timestamp");
            clock.Now=t2;
            await Login(second,true);
            await State(first,t1,t2,2);
            await State(second,t2,t2,2);
            Pass("remember on, bounded Max-Age; both clients see second login and distinct current sessions");
            using var revoke=await second.PostAsJsonAsync(area+"/revoke-others",new {});
            Check(revoke.StatusCode==HttpStatusCode.OK && (await revoke.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revoked").GetInt32()==1,"revoke others");
            await Anonymous(first);
            await State(second,t2,t2,1);
            Pass("other session revoked 401; caller retained 200");
            using var logout=await second.PostAsJsonAsync(area+"/signout",new {});
            Check(logout.StatusCode==HttpStatusCode.NoContent,"signout");
            await Anonymous(second);
            Pass("sign-out 204 -> anonymous 401");
            clock.Now=now;
            await Login(third,true);
            await State(third,now,now,1);
            clock.Now=now+ttl-TimeSpan.FromSeconds(1);
            await State(third,now,now,1);
            clock.Now=now+ttl;
            await Anonymous(third);
            Pass($"server expiry {ttl.TotalHours}h: T-1s 200, T 401 (test clock)");
        }
        Console.WriteLine($"TestServer HTTPS: {total}/20 scenarios, four roles. No browser.");
    }
}
