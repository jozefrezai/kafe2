using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

internal static class Invitation03E
{
    const string Root="/api/discovery/cafe-enrollment";
    static void Require(bool ok,string stage){if(!ok)throw new CheckFailed(stage);}
    static HttpClient Client(WebApplicationFactory<Kafe2.Web.GoogleMapMarketGate> host)
    {
        var client=host.CreateClient(new WebApplicationFactoryClientOptions {
            BaseAddress=new Uri("https://localhost"),AllowAutoRedirect=false,HandleCookies=true });
        client.DefaultRequestHeaders.Add("Origin","https://localhost");
        return client;
    }
    static async Task Post(HttpClient client,string path,object input,HttpStatusCode expected)
    {
        using var result=await client.PostAsJsonAsync(path,input);
        Require(result.StatusCode==expected,$"{path} expected {expected}, received {result.StatusCode}");
    }
    internal static async Task Verify(Func<NormalFactory> create,KafeDbContext db,Actor marketer,Guid city,
        Guid accepted,Func<byte[],string> code)
    {
        await using(var off=new WebApplicationFactory<Kafe2.Web.GoogleMapMarketGate>().WithWebHostBuilder(b=>
            b.UseEnvironment("Production").UseContentRoot(Path.GetFullPath("src/Kafe2.Web"))))
        {
            using var client=Client(off);
            Require((await client.GetAsync(Root+"/profile")).StatusCode==HttpStatusCode.ServiceUnavailable,"no database");
            Console.WriteLine("PASS no DB: HTTPS profile 503");
        }
        Branch Pending(string title)
        {
            var invited=new KafeUser{Id=Guid.NewGuid()};
            var business=new Business{Id=Guid.NewGuid(),Type=VenueType.Cafe,OwnerId=invited.Id,RecruitedById=marketer.Id};
            var branch=new Branch{Id=Guid.NewGuid(),BusinessId=business.Id,CityId=city,Name=title,OwnerAcceptance=ReviewState.Pending};
            db.AddRange(invited,business,branch);
            return branch;
        }
        var a=Pending("First invitation");
        var b=Pending("Second invitation");
        await db.SaveChangesAsync();
        var login="i"+Guid.NewGuid().ToString("N");
        var password=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var nextLogin="j"+Guid.NewGuid().ToString("N");
        var nextPassword=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var draft=new {ownerName="Synthetic Owner",contactPhone="+12025550178",description="Private "+Guid.NewGuid().ToString("N")};
        await using(var first=create())
        {
            using var staff=Client(first);
            using var invited=Client(first);
            var issue=new {branchId=a.Id,login,temporary=password};
            await Post(invited,Root+"/issue",issue,HttpStatusCode.Unauthorized);
            await Post(staff,"/ui13/organization/marketer/signin",new {marketer.Login,marketer.Password,code=code(marketer.Secret)},HttpStatusCode.NoContent);
            await Post(staff,Root+"/issue",new {branchId=accepted,login,temporary=password},HttpStatusCode.Forbidden);
            await Post(staff,Root+"/issue",issue,HttpStatusCode.NoContent);
            await Post(staff,Root+"/issue",new {branchId=b.Id,login=login.ToUpperInvariant(),temporary=nextPassword},HttpStatusCode.Conflict);
            await Post(staff,Root+"/issue",new {branchId=b.Id,login=nextLogin,temporary=nextPassword},HttpStatusCode.NoContent);
            Console.WriteLine("PASS issuance requires marketer, accepted unrelated branch denied, two pending invitations issued, duplicate 409");
            await Post(invited,Root+"/signin",new {login,password=nextPassword},HttpStatusCode.Unauthorized);
            await Post(invited,Root+"/signin",new {login,password},HttpStatusCode.OK);
            Require((await invited.GetAsync("/ui13/organization/owner/branches")).StatusCode==HttpStatusCode.Unauthorized,"operational isolation");
            // The profile surface does not accept a client-selected branch.
            await Post(invited,Root+"/profile",new {branchId=b.Id,ownerName=draft.ownerName,
                contactPhone=draft.contactPhone,description=draft.description},HttpStatusCode.BadRequest);
            using(var ownerPage=await invited.GetAsync("/owner/login"))
            {
                Require((await ownerPage.Content.ReadAsStringAsync()).Contains("/ui13-owner-invitation.js"),"owner invitation entry");
                Require(ownerPage.Headers.CacheControl is { Private:true,NoStore:true },"private owner page");
            }
            Require(!(await invited.GetStringAsync("/marketer/login")).Contains("/ui13-owner-invitation.js"),"owner-only entry");
            await Post(invited,Root+"/profile",draft,HttpStatusCode.OK);
            var saved=await invited.GetFromJsonAsync<CafeEnrollmentProfile>(Root+"/profile");
            Require(saved?.BranchId==a.Id && saved.Description==draft.description,"draft saved");
            using var secondOwner=Client(first);
            await Post(secondOwner,Root+"/signin",new {login=nextLogin,password=nextPassword},HttpStatusCode.OK);
            var other=await secondOwner.GetFromJsonAsync<CafeEnrollmentProfile>(Root+"/profile");
            Require(other?.BranchId==b.Id && other.Description==null && other.OwnerName==null,"second branch isolation");
            Console.WriteLine("PASS wrong password 401, invited profile saved, separate branch empty, operational owner list 401");
        }
        await using var restarted=create();
        using var fresh=Client(restarted);
        await Post(fresh,Root+"/signin",new {login,password},HttpStatusCode.OK);
        var persisted=await fresh.GetFromJsonAsync<CafeEnrollmentProfile>(Root+"/profile");
        Require(persisted==new CafeEnrollmentProfile(a.Id,a.Name,draft.ownerName,draft.contactPhone,draft.description),"draft restart");
        var unchanged=await db.Branches.AsNoTracking().SingleAsync(x=>x.Id==a.Id);
        Require(unchanged.OwnerAcceptance==ReviewState.Pending && unchanged.BusinessReview!=ReviewState.Accepted &&
            unchanged.MapReview!=ReviewState.Accepted && unchanged.BusinessId==a.BusinessId,"no publication or approval");
        await Post(fresh,Root+"/logout",new {},HttpStatusCode.NoContent);
        Require((await fresh.GetAsync(Root+"/profile")).StatusCode==HttpStatusCode.Unauthorized,"logout");
        await Post(fresh,Root+"/profile",draft,HttpStatusCode.Unauthorized);
        var cleared=await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM dbo.CafeOwnerEnrollmentDrafts WHERE BranchId={a.Id} AND SessionDigest IS NULL AND SessionExpiresUtc IS NULL").SingleAsync();
        Require(cleared==1,"server revocation");
        Console.WriteLine("PASS new normal web host, fresh sign-in, exact draft retained, pending and unpublished, logout cleared DB session, read and save 401");
        using var candidate=Client(restarted);
        await Post(candidate,Root+"/signin",new {login=nextLogin,password=nextPassword},HttpStatusCode.OK);
        await Post(candidate,Root+"/profile",draft,HttpStatusCode.OK);
        var ownerId=await db.Businesses.AsNoTracking().Where(x=>x.Id==b.BusinessId).Select(x=>x.OwnerId).SingleAsync();
        await using(var approvalDb=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer(db.Database.GetConnectionString()).Options))
        {
            var decision=await new BranchAdmission(approvalDb,TimeProvider.System)
                .DecideAsync(ownerId,b.Id,BranchDecisionKind.AcceptAsOwner);
            Require(decision==BranchDecisionOutcome.Changed,"owner acceptance");
        }
        Require((await candidate.GetAsync(Root+"/profile")).StatusCode==HttpStatusCode.Unauthorized,"old invitation session after acceptance");
        await Post(candidate,Root+"/profile",draft,HttpStatusCode.Unauthorized);
        using var noSession=Client(restarted);
        await Post(noSession,Root+"/signin",new {login=nextLogin,password=nextPassword},HttpStatusCode.Unauthorized);
        Require((await candidate.GetAsync("/ui13/organization/owner/branches")).StatusCode==HttpStatusCode.Unauthorized,
            "invitation does not turn into operational login");
        Console.WriteLine("PASS owner acceptance: existing invitation read/write blocked, new invitation login denied, no operational session granted");
    }
}
