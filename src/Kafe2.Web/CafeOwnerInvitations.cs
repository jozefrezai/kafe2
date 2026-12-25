using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

// Pending invitations never create an organization session. Only the invitation
// record selects the editable branch; submitted profile evidence binds the displayed
// form to that session, and no client-supplied branch selector is accepted.
internal static class CafeOwnerInvitations
{
    private const string Cookie = "__Host-kafe2-invitation";
    private const string Prefix = "/api/discovery/cafe-enrollment";
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record Invite(Guid BranchId, string? Login, string? Temporary);
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record Credentials(string? Login, string? Password);
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record Profile(string? OwnerName, string? ContactPhone, string? Description,string? ProfileEvidence)
    {public override string ToString()=>nameof(Profile);}

    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record PhoneInput(string? Phone,string? ProfileEvidence){public override string ToString()=>nameof(PhoneInput);}
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record VerifyPhoneInput(string? Phone,Guid ChallengeId,string? Code,string? ProfileEvidence){public override string ToString()=>nameof(VerifyPhoneInput);}
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record PairingInput(Guid ChallengeId,string? ProfileEvidence)
    {public override string ToString()=>nameof(PairingInput);}
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record CompleteInput(Guid EnrollmentId,string? Login,string? Password,string? Code,bool AcceptOwner,string? ProfileEvidence)
    {public override string ToString()=>nameof(CompleteInput);}

    internal static void Map(WebApplication app)
    {
        var routes = app.MapGroup(Prefix);
        var services = app.Services.GetRequiredService<IServiceProviderIsService>();
        if (!services.IsService(typeof(KafeDbContext)) || !services.IsService(typeof(OrganizationSessions)))
        {
            PortalAvailability.MapUnavailable(routes);
            return;
        }
        var invitationProtection = new EphemeralDataProtectionProvider();
        var protector = invitationProtection.CreateProtector("Kafe2.OwnerInvitation.v1");
        var profileProtector = invitationProtection.CreateProtector("Kafe2.OwnerInvitation.ProfileAction.v1");
        string? Token(HttpContext http)
        {
            if (http.Request.Cookies[Cookie] is not { } ticket) return null;
            try { return protector.Unprotect(ticket); }
            catch (CryptographicException) { return null; }
        }
        static CookieOptions Options() => new()
        {
            Path = "/", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict
        };
        var limiter = new FixedWindowRateLimiter(new()
        {
            PermitLimit = 12, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
        });
        app.Lifetime.ApplicationStopped.Register(limiter.Dispose);
        routes.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            if (!HttpMethods.IsGet(http.Request.Method) &&
                (!http.Request.HasJsonContentType() || !string.Equals(http.Request.Headers.Origin.ToString(),
                    $"https://{http.Request.Host.Value}", StringComparison.Ordinal))) return Results.StatusCode(403);
            var db = http.RequestServices.GetRequiredService<KafeDbContext>();
            if (!db.Database.IsSqlServer()) return PortalAvailability.Unavailable();
            try
            {
                var available = await db.Database.SqlQuery<int>($"""
                    SELECT CASE WHEN OBJECT_ID(N'dbo.CafeOwnerEnrollmentDrafts',N'U') IS NULL THEN 0 ELSE 1 END AS [Value]
                    """).SingleAsync(http.RequestAborted);
                if (available != 1) return PortalAvailability.Unavailable();
                return await next(context);
            }
            catch (SqlException) { return PortalAvailability.Unavailable(); }
        });

        routes.MapPost("/issue", async Task<IResult> (Invite input, OrganizationSessions sessions,
            CafeOwnerEnrollmentStore store, HttpContext http, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[Ui13OrganizationPortal.MarketerCookie],
                OrganizationPortalRole.Marketer, ct);
            if (actor is null) return Results.Unauthorized();
            return await store.IssueAsync(actor.UserId, input.BranchId, input.Login, input.Temporary, ct) switch
            {
                CafeEnrollmentResult.Saved => Results.NoContent(),
                CafeEnrollmentResult.Conflict => Results.Conflict(),
                CafeEnrollmentResult.Forbidden => Results.StatusCode(403),
                _ => Results.BadRequest()
            };
        });
        routes.MapPost("/signin", async Task<IResult> (Credentials input, CafeOwnerEnrollmentStore store,
            HttpContext http, CancellationToken ct) =>
        {
            using var permit = limiter.AttemptAcquire();
            if (!permit.IsAcquired) return Results.StatusCode(429);
            var session = await store.SignInAsync(input.Login, input.Password, ct);
            if (session is null) return Results.Unauthorized();
            await store.LogoutAsync(Token(http), ct);
            var options = Options();
            options.MaxAge = TimeSpan.FromMinutes(30);
            http.Response.Cookies.Append(Cookie, protector.Protect(session.Token), options);
            return Results.Ok(new { session.BranchId });
        });
        routes.MapGet("/profile", async Task<IResult> (CafeOwnerEnrollmentStore store, HttpContext http, CancellationToken ct) =>
        {
            var token=Token(http);
            if(await store.ReadAsync(token,ct) is not {} profile)return Results.Unauthorized();
            var evidence=OwnerInvitationProfileEvidence.Issue(profileProtector,token,profile.BranchId);
            if(evidence is null)return PortalAvailability.Unavailable();
            return Results.Ok(new{profile.BranchId,profile.CafeName,profile.OwnerName,profile.ContactPhone,
                profile.Description,profileEvidence=evidence});
        });
        routes.MapPost("/profile", async Task<IResult> (Profile input, CafeOwnerEnrollmentStore store,
            HttpContext http, CancellationToken ct) =>
        {
            var token = Token(http);
            if (await store.ReadAsync(token, ct) is not {} profile) return Results.Unauthorized();
            if(!OwnerInvitationProfileEvidence.Matches(profileProtector,input.ProfileEvidence,token,profile.BranchId))
                return Results.Conflict();
            return await store.SaveAsync(token, input.OwnerName, input.ContactPhone, input.Description, ct)
                ? Results.Ok(new { saved = true }) : Results.BadRequest();
        });
        // Only the restricted invitation cookie identifies the pending owner; clients
        // never supply an owner or branch ID. The gate is deliberately false now.
        if(PendingOwnerOnboardingGate.IsEnabled(services))
        {
            routes.MapPost("/phone/challenge",async (PhoneInput input,KafeDbContext db,TimeProvider clock,CustomerOtpCodes codes,CafeOwnerEnrollmentStore store,
                HttpContext http,CancellationToken ct)=>
            {
                if(http.Request.Query.Count!=0)return Results.BadRequest();
                var token=Token(http);
                if(await ValidateIdentityContextAsync(profileProtector,token,input.ProfileEvidence,store.ReadAsync,ct) is {} denied)return denied;
                var result=await new PendingOwnerPhoneWriter(db,clock,codes).IssueAsync(token,input.Phone,ct);
                return PhoneResult(result);
            });
            routes.MapPost("/phone/verify",async (VerifyPhoneInput input,KafeDbContext db,TimeProvider clock,CustomerOtpCodes codes,CafeOwnerEnrollmentStore store,
                HttpContext http,CancellationToken ct)=>
            {
                if(http.Request.Query.Count!=0)return Results.BadRequest();
                var token=Token(http);
                if(await ValidateIdentityContextAsync(profileProtector,token,input.ProfileEvidence,store.ReadAsync,ct) is {} denied)return denied;
                var result=await new PendingOwnerPhoneWriter(db,clock,codes).VerifyAsync(token,input.Phone,input.ChallengeId,input.Code,ct);
                return PhoneResult(result);
            });
            routes.MapPost("/mfa/begin",async (PairingInput input,KafeDbContext db,TimeProvider clock,IDataProtectionProvider dp,
                IPasswordHasher<KafeUser> hasher,CafeOwnerEnrollmentStore store,HttpContext http,CancellationToken ct)=>
            {
                if(http.Request.Query.Count!=0)return Results.BadRequest();
                var token=Token(http);
                if(await ValidateIdentityContextAsync(profileProtector,token,input.ProfileEvidence,store.ReadAsync,ct) is {} denied)return denied;
                var result=await new PendingOwnerMfaWriter(db,clock,dp,hasher).BeginAsync(token,input.ChallengeId,ct);
                return MfaResult(result);
            });
            routes.MapPost("/mfa/complete",async (CompleteInput input,KafeDbContext db,TimeProvider clock,IDataProtectionProvider dp,
                IPasswordHasher<KafeUser> hasher,CafeOwnerEnrollmentStore store,HttpContext http,CancellationToken ct)=>
            {
                if(http.Request.Query.Count!=0)return Results.BadRequest();
                var token=Token(http);
                if(await ValidateIdentityContextAsync(profileProtector,token,input.ProfileEvidence,store.ReadAsync,ct) is {} denied)return denied;
                var result=await new PendingOwnerMfaWriter(db,clock,dp,hasher)
                    .CompleteAsync(token,input.EnrollmentId,input.Login,input.Password,input.Code,input.AcceptOwner,ct);
                if(result.Outcome==PendingOwnerMfaOutcome.Verified)http.Response.Cookies.Delete(Cookie,Options());
                return MfaResult(result);
            });
        }
        else
        {
            foreach(var path in new[]{"/phone/challenge","/phone/verify","/mfa/begin","/mfa/complete"})
                routes.MapPost(path,()=>PortalAvailability.Unavailable());
        }
        routes.MapPost("/logout", async (CafeOwnerEnrollmentStore store, HttpContext http, CancellationToken ct) =>
        {
            await store.LogoutAsync(Token(http), ct);
            http.Response.Cookies.Delete(Cookie, Options());
            return Results.NoContent();
        });
    }
    // The displayed invitation profile is a separate context fence, not a new role
    // or credential. The same captured token must reach the existing identity writer,
    // which independently rechecks its exact invitation and phone / MFA proof.
    internal static async Task<IResult?> ValidateIdentityContextAsync(IDataProtector profileProtector,
        string? token,string? evidence,Func<string?,CancellationToken,Task<CafeEnrollmentProfile?>> read,CancellationToken ct)
    {
        if(await read(token,ct) is not {} profile)return Results.Unauthorized();
        if(!OwnerInvitationProfileEvidence.Matches(profileProtector,evidence,token,profile.BranchId))
            return Results.Conflict(new { error="profile_context_changed" });
        return null;
    }
    private static IResult PhoneResult(PendingOwnerPhoneResult result)=>result.Outcome switch
    {
        PendingOwnerPhoneOutcome.ChallengeIssued when result.ChallengeId is Guid id=>Results.Ok(new{challengeId=id}),
        PendingOwnerPhoneOutcome.PhoneVerified=>Results.NoContent(),
        PendingOwnerPhoneOutcome.Unauthorized=>Results.Unauthorized(),
        PendingOwnerPhoneOutcome.Throttled=>Results.StatusCode(429),
        PendingOwnerPhoneOutcome.DeliveryNotConfirmed=>PortalAvailability.Unavailable(),
        PendingOwnerPhoneOutcome.Unavailable=>Results.Conflict(),
        _=>Results.BadRequest()
    };

    private static IResult MfaResult(PendingOwnerMfaResult result)=>result.Outcome switch
    {
        PendingOwnerMfaOutcome.Begun when result.EnrollmentId is Guid id && result.PairingKey is string key
             =>Results.Ok(new{enrollmentId=id,pairingKey=key}),
        PendingOwnerMfaOutcome.Verified=>Results.NoContent(),
        PendingOwnerMfaOutcome.Unauthorized=>Results.Unauthorized(),
        PendingOwnerMfaOutcome.Throttled=>Results.StatusCode(429),
        PendingOwnerMfaOutcome.Expired or PendingOwnerMfaOutcome.Unavailable=>Results.Conflict(),
        _=>Results.BadRequest()
    };
}
