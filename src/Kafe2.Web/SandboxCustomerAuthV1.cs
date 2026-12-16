using System.Net;
using System.Text.Json;
using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;

namespace Kafe2.Web.Api;

/// <summary>Contract check only: one fabricated recipient, no external sender, never registered on the normal app.</summary>
public static class SandboxCustomerAuthV1
{
    internal const string FixturePhone="+989000000099";
    public static void MapIsolatedProbe(WebApplication app)
    {
        if(!app.Environment.IsEnvironment("V3LocalProbe"))
            throw new InvalidOperationException("Synthetic OTP routes can only be used by the local probe.");
        var routes=app.MapGroup("/api/v1/auth/otp");
        routes.AddEndpointFilter(async (call,next)=>{
            var http=call.HttpContext;
            http.Response.Headers.CacheControl="no-store";
            return Equals(http.Connection.RemoteIpAddress,IPAddress.Loopback) && http.Request.Host.Host=="127.0.0.1"
                ? await next(call):RestaurantPrivateV1.Error(403,"forbidden");
        });
        routes.MapPost("/start",async (HttpContext http,CustomerOtpCodes codes,TimeProvider clock,CancellationToken ct)=>{
            var fields=await RestaurantPrivateV1.ReadFields(http.Request,ct);
            if(fields?.Count!=1 || !fields.TryGetValue("phone",out var phone)||phone.ValueKind!=JsonValueKind.String ||
                !string.Equals(phone.GetString(),FixturePhone,StringComparison.Ordinal))
                return RestaurantPrivateV1.Error(400,"invalid_request");
            var result=await codes.IssueAsync(FixturePhone,ct);
            return result.Outcome switch
            {
                CustomerCodeSendOutcome.Sent => Results.Ok(new{result.ChallengeId,expiresAt=clock.GetUtcNow().AddMinutes(5).UtcDateTime}),
                CustomerCodeSendOutcome.Throttled => RestaurantPrivateV1.Error(429,"rate_limited"),
                _=>RestaurantPrivateV1.Error(503,"catalog_unavailable")
            };
        });
        routes.MapPost("/verify",async (HttpContext http,CustomerSessions sessions,CancellationToken ct)=>{
            var fields=await RestaurantPrivateV1.ReadFields(http.Request,ct);
            if(fields?.Count!=2 || !fields.TryGetValue("challengeId",out var c)||c.ValueKind!=JsonValueKind.String||
                !c.TryGetGuid(out var id)||id==Guid.Empty||!fields.TryGetValue("code",out var code)||
                code.ValueKind!=JsonValueKind.String||code.GetString() is not {Length:6} text||!text.All(char.IsAsciiDigit))
                return RestaurantPrivateV1.Error(400,"invalid_request");
            var issue=await sessions.SignInAsync(id,FixturePhone,text,ct);
            if(issue.Outcome!=CustomerSessionOutcome.Issued ||
               await sessions.AuthenticateAsync(issue.BearerToken,ct) is not { } principal)
                return RestaurantPrivateV1.Error(401,"unauthenticated");
            return Results.Ok(new{accessToken=issue.BearerToken,tokenType="Bearer",expiresAt=principal.ExpiresUtc.UtcDateTime,
                principal.CustomerId,scopes=new[]{CustomerSessionPrincipal.AuthenticationScope}});
        });
    }
}