using System.Security.Claims;
using System.Net;
using Kafe2.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

internal static class LocalMarketerGoogleProbe
{
    internal static void Run()
    {
        const string prefix="KAFE2_LOCAL_MARKETER_";
        var variables=new Dictionary<string,string>{
            [prefix+"ONLY"]="1",[prefix+"GOOGLE"]="1",[prefix+"PASSWORD_SHA256"]=new string('A',64),
            [prefix+"GOOGLE_CLIENT_ID"]="999999-syntheticonly.apps.googleusercontent.com",
            [prefix+"GOOGLE_CLIENT_SECRET"]="synthetic_value_not_live",
            [prefix+"GOOGLE_SUB"]="9876543210"
        };
        LocalMarketerGoogleLogin? Config(bool sandbox=true,int port=5201)
            =>LocalMarketerGoogleLogin.TryConfigure(n=>variables.GetValueOrDefault(n),sandbox,port);
        var options=Config();
        Check(options is not null && Config(false) is null && Config(port:5202) is null,
            "Google sign-in config requires dedicated synthetic loopback port and both opt-ins");
        foreach(var key in variables.Keys.ToArray())
        {
            var before=variables[key];
            variables[key]="invalid";
            Check(Config() is null,"malformed or incomplete Google test setting fails closed");
            variables[key]=before;
        }
        var services=new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        typeof(LocalMarketerGoogleLogin).GetMethod("Register",
            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(options,[services]);
        using var provider=services.BuildServiceProvider();
        var monitor=provider.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<
            Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>>();
        var oidc=monitor.Get("kafe2-local-marketer-google");
        Check(oidc.Authority=="https://accounts.google.com" && oidc.RequireHttpsMetadata &&
              oidc.CallbackPath==LocalMarketerGoogleLogin.CallbackPath && oidc.ResponseType=="code" &&
              oidc.ResponseMode=="query" && oidc.UsePkce && oidc.Scope.SequenceEqual(["openid"]) &&
              !oidc.MapInboundClaims && !oidc.SaveTokens && !oidc.GetClaimsFromUserInfoEndpoint &&
              oidc.CorrelationCookie.SameSite==SameSiteMode.Lax && oidc.NonceCookie.SameSite==SameSiteMode.Lax &&
              oidc.TokenValidationParameters.ValidateIssuer && oidc.TokenValidationParameters.ValidateAudience &&
              oidc.TokenValidationParameters.RequireSignedTokens && oidc.TokenValidationParameters.ValidateLifetime,
              "real registered middleware uses signed fresh ID tokens, code+PKCE, nonce/correlation cookies and only openid without token storage");

        var context=new DefaultHttpContext();
        context.Request.Scheme="http";context.Request.Host=new HostString("127.0.0.1",5201);
        context.Connection.RemoteIpAddress=IPAddress.Loopback;
        Check(options!.CanUse(context),"fixed callback host is accepted on local loopback");
        context.Connection.RemoteIpAddress=IPAddress.Parse("192.0.2.1");
        Check(!options.CanUse(context),"remote socket cannot trigger the Google flow");
        context.Connection.RemoteIpAddress=IPAddress.Loopback;
        context.Request.Host=new HostString("127.0.0.1",5202);
        Check(!options.CanUse(context),"all-role loopback demo cannot trigger the Google flow");
        ClaimsPrincipal Claims(params Claim[] claims)=>new(new ClaimsIdentity(claims,"validated-test"));
        Check(options.IsAllowedSubject(Claims(new Claim("sub","9876543210"))) &&
              !options.IsAllowedSubject(Claims(new Claim("sub","1"),new Claim("email","owner@example.test"))) &&
              !options.IsAllowedSubject(Claims(new Claim("sub","9876543210"),new Claim("sub","9876543210"))) &&
              !options.IsAllowedSubject(Claims(new Claim("email","owner@example.test"))),
              "only one exact stable subject maps to the local marketer role; email never grants access");
    }
    private static void Check(bool ok,string label) { if(!ok)throw new Exception(label);Console.WriteLine("PASS: "+label); }
}
