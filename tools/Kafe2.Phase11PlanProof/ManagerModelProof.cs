using System.Net;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Kafe2.Web.Api;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class ManagerModelProof
{
    internal static async Task Run(KafeDbContext core,Guid branch,Func<Guid,Task<string>> signIn,
        Func<string,HttpClient> client,HttpClient anon,HttpClient owner,HttpClient customer,TimeProvider clock,
        Func<string,Task> browser,Action<bool,string> check)
    {
        const string path=RestaurantManagerModelHttp.UsagePath;
        var current=new KafeUser{Id=Guid.NewGuid(),UserName="phase11-"+Guid.NewGuid().ToString("N")};
        var other=new KafeUser{Id=Guid.NewGuid(),UserName="phase11-"+Guid.NewGuid().ToString("N")};
        var otherBranch=await core.Branches.Where(b=>b.Id!=branch).Select(b=>b.Id).FirstAsync();
        var activeGrant=new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=current.Id,RoleId=Guid.NewGuid(),BranchId=branch};
        var otherGrant=new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=other.Id,RoleId=Guid.NewGuid(),BranchId=otherBranch};
        core.AddRange(current,other,activeGrant,otherGrant,
            new IdentityRole<Guid>{Id=activeGrant.RoleId},new IdentityRole<Guid>{Id=otherGrant.RoleId});
        foreach(var name in new[]{"Integrations.Configure","Reports.Branch"})
        {
            if(!await core.Set<Permission>().AsNoTracking().AnyAsync(p=>p.Key==name))core.Add(new Permission{Key=name});
            core.AddRange(new RolePermission{RoleId=activeGrant.RoleId,PermissionKey=name},
                new RolePermission{RoleId=otherGrant.RoleId,PermissionKey=name});
        }
        await core.SaveChangesAsync();

        var managerToken=await signIn(current.Id);
        using var manager=client(managerToken);
        using var foreign=client(await signIn(other.Id));
        check((await anon.GetAsync(path)).StatusCode==HttpStatusCode.Unauthorized &&
            (await customer.GetAsync(path)).StatusCode==HttpStatusCode.Unauthorized &&
            (await owner.GetAsync(path)).StatusCode==HttpStatusCode.NotFound &&
            (await foreign.GetAsync(path)).StatusCode==HttpStatusCode.NotFound &&
            (await manager.GetAsync(path+"?branch="+otherBranch)).StatusCode==HttpStatusCode.NotFound,
            "model report denies guest, customer, ordinary owner, wrong manager scope and a client-selected branch");

        var now=clock.GetUtcNow().ToUniversalTime();
        var today=DateOnly.FromDateTime(now.UtcDateTime);
        await Add(1,branch,today,12,100);
        await Add(1,branch,today,8,50);
        await Add(1,branch,today.AddDays(-1),92,900);
        await Add(1,otherBranch,today,91,800);
        await Add(2,branch,today,90,700);
        using var response=await manager.GetAsync(path);
        using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root=json.RootElement;
        var rows=root.GetProperty("usage");
        check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore==true &&
            root.GetProperty("mode").GetString()=="synthetic_only"&&!root.GetProperty("liveEnabled").GetBoolean() &&
            root.GetProperty("utcDay").GetString()==today.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture) &&
            rows.GetArrayLength()==1 && rows[0].GetProperty("provider").GetString()=="nvidia" &&
            rows[0].GetProperty("usedUnits").GetInt64()==20 &&
            rows[0].GetProperty("reservedUnits").GetInt64()==4 &&
            rows[0].GetProperty("simulatedSpentRial").GetInt64()==150 &&
            rows[0].GetProperty("simulatedReservedRial").GetInt64()==6 &&
            rows[0].EnumerateObject().Count()==5,
            "manager reads only synthetic daily totals over revisions; other dates, purposes and branches are excluded");
        check((await owner.GetAsync("/manager-models")).StatusCode==HttpStatusCode.NotFound &&
            (await foreign.GetAsync("/manager-models")).StatusCode==HttpStatusCode.NotFound,
            "model report page requires manager permission even before loading data");
        var draftPath="/manager-models/drafts/openai";
        var origin=new Uri(manager.BaseAddress!.AbsoluteUri).GetLeftPart(UriPartial.Authority);
        var draftRequest=new RestaurantManagerDraftInput(0,"fixture-model","فقط گزینه‌های معتبر را پیشنهاد کن.",40,3000,6000,800);
        check((await owner.GetAsync(draftPath)).StatusCode==HttpStatusCode.NotFound &&
            await Post(owner,draftRequest,origin,draftPath)==HttpStatusCode.NotFound &&
            await Post(foreign,draftRequest,origin,draftPath)==HttpStatusCode.NotFound &&
            await Post(manager,draftRequest,null,draftPath)==HttpStatusCode.Forbidden &&
            await Post(manager,new{draftRequest.Model,draftRequest.BasePrompt,draftRequest.ExpectedRevision,draftRequest.DailyUnits,
                draftRequest.DailyRial,draftRequest.MonthlyRial,draftRequest.PerCallRial,liveEnabled=true},origin,draftPath)==HttpStatusCode.BadRequest &&
            await Post(manager,draftRequest with{PerCallRial=4000},origin,draftPath)==HttpStatusCode.UnprocessableEntity,
            "model settings refuse unauthorized roles, origin, ignored activation keys and inconsistent budgets");
        var concurrent=await Task.WhenAll(Post(manager,draftRequest,origin,draftPath),
            Post(manager,draftRequest with{DailyUnits=60},origin,draftPath));
        check(concurrent.Count(s=>s==HttpStatusCode.NoContent)==1 && concurrent.Count(s=>s==HttpStatusCode.Conflict)==1,
            "simultaneous manager writes with one expected revision yield one planning revision and one conflict");
        using(var draftResponse=await manager.GetAsync(draftPath))
        using(var draftJson=JsonDocument.Parse(await draftResponse.Content.ReadAsStringAsync()))
        {
            var item=draftJson.RootElement.GetProperty("draft");
            check(draftResponse.IsSuccessStatusCode && draftResponse.Headers.CacheControl?.NoStore==true &&
                !draftJson.RootElement.GetProperty("liveEnabled").GetBoolean() && item.GetProperty("revision").GetInt32()==1 &&
                item.GetProperty("basePrompt").GetString()==draftRequest.BasePrompt &&
                item.GetProperty("monthlyRial").GetInt64()==6000 &&
                item.GetProperty("dailyUnits").GetInt64() is 40 or 60,
                "manager reads saved prompt, selected model and budgets without returning keys or activation");
        }
        await browser(managerToken);
        var draftCounts=await core.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM v3.OperationalModelRoutes r WHERE r.BranchId={branch}
              AND r.Purpose=1 AND r.Provider IN(1,2) AND r.State=0 AND r.Envelope IS NULL AND r.VerifiedUtc IS NULL
              AND EXISTS(SELECT 1 FROM v3.ModelPromptVersions p WHERE p.Id=r.PromptRevisionId AND p.TemplateArtifactId=r.Id)
              AND EXISTS(SELECT 1 FROM dbo.AuditRecords a WHERE a.TargetId=r.Id AND a.ActorId={current.Id}
                  AND a.Action='ManagerModelPlanDrafted')
            """).SingleAsync();
        check(draftCounts==2,"the two manager plans have immutable settings and audit records but no account or activation");
        core.Remove(activeGrant);
        await core.SaveChangesAsync();
        var afterRemoval=await manager.GetAsync(path);
        check(afterRemoval.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized,
            "removing delegated scope prevents access on the next request");

        async Task<HttpStatusCode> Post(HttpClient target,object input,string? suppliedOrigin,string route)
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,route)
                {Content=System.Net.Http.Json.JsonContent.Create(input)};
            if(suppliedOrigin is not null)request.Headers.TryAddWithoutValidation("Origin",suppliedOrigin);
            using var posted=await target.SendAsync(request);
            return posted.StatusCode;
        }

        async Task Add(byte purpose,Guid scope,DateOnly date,int used,int simulatedRial)
        {
            var revision=Guid.NewGuid();
            var prompt=Guid.NewGuid();
            var artifact=Guid.NewGuid();
            var digest=System.Security.Cryptography.SHA256.HashData("Synthetic report proof"u8);
            await core.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @promptRev int=1+COALESCE((SELECT MAX(Revision) FROM v3.ModelPromptVersions WHERE Purpose={purpose}),0);
                DECLARE @routeRev int=1+COALESCE((SELECT MAX(Revision) FROM v3.ModelProviderRevisions
                    WHERE BranchId={scope} AND Purpose={purpose} AND ProviderCode='nvidia'),0);
                INSERT v3.ModelPromptVersions VALUES({prompt},{purpose},@promptRev,{artifact},{digest},{now});
                INSERT v3.ModelProviderRevisions(Id,BranchId,Purpose,ProviderCode,ModelCode,Revision,Priority,
                    PromptVersionId,DailyRialCap,DailyUnitCap,MaxRialPerCall,RetentionDays,SandboxOnly)
                    VALUES({revision},{scope},{purpose},'nvidia','fixture-model',@routeRev,10,{prompt},1000,100,100,30,1);
                INSERT v3.ModelUsageDays(ProviderRevisionId,UtcDay,DailyRialCap,DailyUnitCap,ReservedRial,SpentRial,ReservedUnits,UsedUnits)
                    VALUES({revision},{date},1000,100,3,{simulatedRial},2,{used});
                """);
        }
    }
}
