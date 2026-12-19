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
