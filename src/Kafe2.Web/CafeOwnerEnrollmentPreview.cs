using System.Threading.RateLimiting;
using Kafe2.Infrastructure.Persistence;

namespace Kafe2.Web;

internal static class CafeOwnerEnrollmentPreview
{
    internal sealed record Invitation(Guid BranchId,string? Login,string? Temporary);
    private sealed record Credentials(string? Login,string? Password);
    private sealed record ProfileInput(string? OwnerName,string? ContactPhone,string? Description);

    internal static bool IsSameLocalPost(HttpContext http) =>
        LocalMarketerGate.IsLoopbackRequest(http) && http.Request.HasJsonContentType() &&
        http.Request.Headers.Origin.ToString()==$"http://{http.Request.Host.Value}";

    internal static void Map(WebApplication app)
    {
        const string prefix="/api/discovery/cafe-enrollment";
        var cookie="kafe2-owner-enroll-"+Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6));
        var limiter=new FixedWindowRateLimiter(new()
        {
            PermitLimit=12, Window=TimeSpan.FromMinutes(1), QueueLimit=0, AutoReplenishment=true
        });
        app.Lifetime.ApplicationStopped.Register(limiter.Dispose);
        var routes=app.MapGroup(prefix);
        routes.AddEndpointFilter((context,next)=>{
            var http=context.HttpContext;
            http.Response.Headers.CacheControl="no-store";
            if(!LocalMarketerGate.IsLoopbackRequest(http) ||
                (!HttpMethods.IsGet(http.Request.Method) && !IsSameLocalPost(http)))
                return ValueTask.FromResult<object?>(Results.StatusCode(403));
            return next(context);
        });
        routes.MapPost("/signin",async Task<IResult> (Credentials input,KafeDbContext db,HttpContext http,CancellationToken ct)=>{
            using var permit=limiter.AttemptAcquire();
            if(!permit.IsAcquired)return Results.StatusCode(429);
            var store=new CafeOwnerEnrollmentStore(db,TimeProvider.System);
            var session=await store.SignInAsync(input.Login,input.Password,ct);
            if(session is null)return Results.Unauthorized();
            await store.LogoutAsync(http.Request.Cookies[cookie],ct);
            http.Response.Cookies.Append(cookie,session.Token,new CookieOptions{
                HttpOnly=true,SameSite=SameSiteMode.Strict,Path=prefix,MaxAge=TimeSpan.FromMinutes(30)
            });
            return Results.Ok(new {session.BranchId});
        });
        routes.MapGet("/profile",async Task<IResult> (KafeDbContext db,HttpContext http,CancellationToken ct)=>{
            var profile=await new CafeOwnerEnrollmentStore(db,TimeProvider.System).ReadAsync(http.Request.Cookies[cookie],ct);
            return profile is null?Results.Unauthorized():Results.Ok(profile);
        });
        routes.MapPost("/profile",async Task<IResult> (ProfileInput input,KafeDbContext db,HttpContext http,CancellationToken ct)=>{
            var store=new CafeOwnerEnrollmentStore(db,TimeProvider.System);
            var token=http.Request.Cookies[cookie];
            if(await store.ReadAsync(token,ct) is null)return Results.Unauthorized();
            return await store.SaveAsync(token,input.OwnerName,input.ContactPhone,input.Description,ct)
                ?Results.Ok(new{saved=true}):Results.BadRequest();
        });
        routes.MapPost("/logout",async (KafeDbContext db,HttpContext http,CancellationToken ct)=>{
            await new CafeOwnerEnrollmentStore(db,TimeProvider.System).LogoutAsync(http.Request.Cookies[cookie],ct);
            http.Response.Cookies.Delete(cookie,new CookieOptions{Path=prefix,HttpOnly=true,SameSite=SameSiteMode.Strict});
            return Results.Ok(new{signedOut=true});
        });
    }
}