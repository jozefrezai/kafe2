using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.Tokens;

namespace Kafe2.Web;

/// <summary>Optional local-only Google sign-in for the synthetic Marketer fixture, not a hosted login.</summary>
public sealed class LocalMarketerGoogleLogin
{
    internal const string Scheme="kafe2-local-marketer-google";
    private const string DiscardScheme=Scheme+"-unissued";
    public const string CallbackPath="/signin-google-marketer";
    public const string BrowserReturn="/ops.html";
    private const string Issuer="https://accounts.google.com";
    private readonly string clientId,clientSecret,subject;
    internal Func<HttpContext,CancellationToken,Task<bool>>? IssueLocalSession {get;set;}

    private LocalMarketerGoogleLogin(string id,string secret,string sub)
        =>(clientId,clientSecret,subject)=(id,secret,sub);

    public static LocalMarketerGoogleLogin? TryConfigure(Func<string,string?> get,bool sandbox,int port)
    {
        if(!sandbox || port!=5201 || get("KAFE2_LOCAL_MARKETER_ONLY")!="1" ||
           get("KAFE2_LOCAL_MARKETER_GOOGLE")!="1" ||
           !Match(get("KAFE2_LOCAL_MARKETER_PASSWORD_SHA256"),@"\A[0-9a-fA-F]{64}\z",64))
            return null;
        var id=get("KAFE2_LOCAL_MARKETER_GOOGLE_CLIENT_ID");
        var secret=get("KAFE2_LOCAL_MARKETER_GOOGLE_CLIENT_SECRET");
        var sub=get("KAFE2_LOCAL_MARKETER_GOOGLE_SUB");
        return Match(id,@"\A[0-9]+-[A-Za-z0-9_-]+[.]apps[.]googleusercontent[.]com\z",180) &&
               Match(secret,@"\A[A-Za-z0-9_-]{16,256}\z",256) &&
               Match(sub,@"\A[0-9]{1,255}\z",255)
            ? new(id!,secret!,sub!) : null;
    }

    private static bool Match(string? s,string shape,int maximum)
        => s is not null && s.Length<=maximum && Regex.IsMatch(s,shape,RegexOptions.CultureInvariant);

    public bool CanUse(HttpContext http) => LocalMarketerGate.IsLoopbackRequest(http) && http.Request.Host.Port==5201;

    // Accept only the stable subject from an already cryptographically validated Google ID token.
    // Claims from profile, email, the browser, and other providers have no role mapping.
    public bool IsAllowedSubject(ClaimsPrincipal? validated)
    {
        var ids=validated?.FindAll("sub").ToArray();
        return ids is {Length:1} && string.Equals(ids[0].Value,subject,StringComparison.Ordinal);
    }

    internal void Register(IServiceCollection services)
    {
        services.AddSingleton(this);
        services.AddAuthentication()
            .AddCookie(DiscardScheme, options=>options.Cookie.Name="kafe2-local-google-unused")
            .AddOpenIdConnect(Scheme, options=>
            {
                options.Authority=Issuer;
                options.MetadataAddress=Issuer+"/.well-known/openid-configuration";
                options.RequireHttpsMetadata=true;
                options.SignInScheme=DiscardScheme;
                options.ClientId=clientId;
                options.ClientSecret=clientSecret;
                options.CallbackPath=CallbackPath;
                options.ResponseType="code";
                options.ResponseMode="query";
                options.UsePkce=true;
                options.Scope.Clear();
                options.Scope.Add("openid");
                options.SaveTokens=false;
                options.MapInboundClaims=false;
                options.GetClaimsFromUserInfoEndpoint=false;
                options.RemoteAuthenticationTimeout=TimeSpan.FromMinutes(5);
                options.BackchannelTimeout=TimeSpan.FromSeconds(10);
                options.BackchannelHttpHandler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false};
                options.TokenValidationParameters=new TokenValidationParameters{
                    ValidateIssuer=true,ValidIssuers=[Issuer,"accounts.google.com"],
                    ValidateAudience=true,ValidAudience=clientId,
                    RequireSignedTokens=true,ValidateIssuerSigningKey=true,
                    RequireExpirationTime=true,ValidateLifetime=true
                };
                // Query-mode top-level GET returns to HTTP loopback; Lax cookies allow this callback.
                options.CorrelationCookie.SameSite=SameSiteMode.Lax;
                options.CorrelationCookie.SecurePolicy=CookieSecurePolicy.None;
                options.NonceCookie.SameSite=SameSiteMode.Lax;
                options.NonceCookie.SecurePolicy=CookieSecurePolicy.None;
                options.Events.OnTicketReceived=async c=>
                {
                    c.HandleResponse(); // never issue the temporary principal cookie
                    var issue=IssueLocalSession;
                    if(!CanUse(c.HttpContext) || !IsAllowedSubject(c.Principal) || issue is null ||
                       !await issue(c.HttpContext,c.HttpContext.RequestAborted))
                    {
                        ToBrowser(c.HttpContext,false);
                        return;
                    }
                    ToBrowser(c.HttpContext,true);
                };
                options.Events.OnRemoteFailure=c=>
                {
                    c.HandleResponse();
                    ToBrowser(c.HttpContext,false);
                    return Task.CompletedTask;
                };
            });
    }

    private static void ToBrowser(HttpContext http,bool success)
    {
        http.Response.Headers.CacheControl="no-store";
        http.Response.Redirect(BrowserReturn+"?google="+(success?"ok":"denied"));
    }
}
