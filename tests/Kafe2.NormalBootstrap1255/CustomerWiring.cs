using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;
using Microsoft.Extensions.DependencyInjection;

internal static class CustomerWiring
{
    internal static readonly string[] Fields = ["Enabled","Sms:Enabled","Sms:Provider","Sms:ApiKey",
        "Sms:Template","OtpProofKeyBase64","IdentityKeyBase64"];

    static string Key(int size) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(size));
    internal static Dictionary<string,string?> Valid() => new() {
            ["Enabled"]="true",["Sms:Enabled"]="true",["Sms:Provider"]="Kavenegar",
            ["Sms:ApiKey"]="fake-key-only",["Sms:Template"]="login-otp",
            ["OtpProofKeyBase64"]=Key(32),["IdentityKeyBase64"]=Key(48)
        };

    internal static bool IsClosedLogin(string html)
    {
        const string status = """<p role="status">ورود امن در این محیط فعلاً در دسترس نیست. می‌توانید بدون ورود نقشه را ببینید.</p>""";
        const string fallback = """<!doctype html><html lang="fa" dir="rtl"><head><meta charset="utf-8">""" +
            """<meta name="viewport" content="width=device-width, initial-scale=1"><title>ورود | کافه‌یاب</title></head>""" +
            "<body><main><h1>ورود به کافه‌یاب</h1>" + status + "</main></body></html>";
        if(html == fallback)return true;
        if(!html.Contains(status) || html.Contains("<script",StringComparison.OrdinalIgnoreCase) ||
           !html.Contains("<input disabled ") || !html.Contains("<button disabled ") ||
           !html.Contains("</form>"))return false;
        return System.Text.RegularExpressions.Regex.IsMatch(html,
            @"<form id=""portal-(?:form|customer-phone)"" method=""post"">") &&
            !System.Text.RegularExpressions.Regex.IsMatch(html,
                @"(?i)<(?:input|button|select|textarea)\b(?!\s+disabled(?:\s|>))|\son[a-z]+\s*=|javascript:|<(?:iframe|object|embed)\b");
    }

    internal static async Task Verify(string local, bool incompleteOnly)
    {
        var valid=Valid();
        var proof=valid["OtpProofKeyBase64"];
        await using(var off=new BootstrapHost("true",local,valid))
        {
            using var c=off.CreateClient(new(){BaseAddress=new Uri("https://localhost")});
            var registry=off.Services.GetRequiredService<IServiceProviderIsService>();
            if(registry.IsService(typeof(ICustomerCodeSender)) || registry.IsService(typeof(CustomerOtpCodes)) ||
                registry.IsService(typeof(CustomerSessions)) || !CustomerWiring.IsClosedLogin(await c.GetStringAsync("/login")))
                throw new InvalidOperationException("Configuration alone must never activate customer delivery");
            Console.WriteLine("Complete settings without fixture: customer disabled, no sender or OTP services");
        }
        var cases = Fields.Select(k=>(Field:k,Value:(string?)null)).ToList();
        cases.AddRange([
            ("Enabled","false"),("Sms:Enabled","false"),("Sms:Provider","unsupported"),
            ("Sms:ApiKey","unrecognized-test-token"),("Sms:ApiKey","short"),("Sms:ApiKey","invalid key!"),("Sms:ApiKey",new string('x',161)),
            ("Sms:Template","bad/template"),("Sms:Template",new string('x',61)),
            ("OtpProofKeyBase64","invalid!"),("IdentityKeyBase64","invalid!"),
            ("OtpProofKeyBase64",Key(31)),("IdentityKeyBase64",Key(31)),
            ("IdentityKeyBase64",proof),("IdentityKeyBase64"," "+proof)
        ]);
        foreach(var (field,value) in cases)
        {
            var settings=new Dictionary<string,string?>(valid){[field]=value};
            using var fixture=new SmsFixture();
            await using var app=new BootstrapHost("true",local,settings,fixture:fixture);
            using var client=app.CreateClient(new(){BaseAddress=new Uri("https://localhost"),AllowAutoRedirect=false});
            var services=app.Services.GetRequiredService<IServiceProviderIsService>();
            if(!services.IsService(typeof(OrganizationSessions))||services.IsService(typeof(ICustomerCodeSender))||
                services.IsService(typeof(CustomerOtpCodes))||services.IsService(typeof(CustomerSessions))||
                services.IsService(typeof(Ui13CustomerAcceptanceDelivery)))
                throw new InvalidOperationException("Incomplete registration: "+field);
            if(!CustomerWiring.IsClosedLogin(await client.GetStringAsync("/login")) ||
                !(await client.GetStringAsync("/owner/login")).Contains("ui13-organization.js"))
                throw new InvalidOperationException("Incomplete form: "+field);
            using var response=await client.PostAsJsonAsync("/ui13/customer/challenge",new {});
            if(response.StatusCode!=HttpStatusCode.ServiceUnavailable || response.Headers.Contains("Set-Cookie"))
                throw new InvalidOperationException("Incomplete challenge: "+field);
            Console.WriteLine($"Closed {field} {(value==null?"missing":"invalid/disabled")}: customer 503, no cookie, organization active");
        }
        Console.WriteLine($"Incomplete customer configurations: {cases.Count}/{cases.Count} closed");
        if(incompleteOnly)return;
        using var stub=new SmsFixture();
        await using var complete=new BootstrapHost("true",local,valid,fixture:stub);
        _=complete.Server;
        if (!complete.Services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(ICustomerCodeSender)))
        {
            Console.WriteLine("OPEN: no customer sender registered for complete synthetic configuration. No challenge or delivery.");
            Environment.ExitCode=2;
            return;
        }
        using var scope=complete.Services.CreateScope();
        var provider=scope.ServiceProvider;
        if(provider.GetRequiredService<ICustomerCodeSender>() is not KavenegarCodeSender ||
            provider.GetService<Ui13CustomerAcceptanceDelivery>() is not null)
            throw new InvalidOperationException("Unexpected provider");
        _=provider.GetRequiredService<CustomerOtpCodes>();
        _=provider.GetRequiredService<CustomerSessions>();
        _=provider.GetRequiredService<OrganizationSessions>();
        Console.WriteLine("Complete synthetic configuration: provider, OTP, customer and organization sessions resolved only; no challenge or delivery");
    }
}
