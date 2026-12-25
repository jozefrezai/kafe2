using System.Data;
using System.Data.Common;
using System.Reflection;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

// Invoke exact published/internal implementation; no copied authentication policy.
var t=Assembly.Load("Kafe2.Web").GetType("Kafe2.Web.Ui13ManagerAppearance",true)!;
MethodInfo M(string name)=>t.GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic)??throw new Exception(name);
var mutate=M("MutationAccess");var fence=M("SettingsFence");var grant=M("ConfigureGrantQuery");
var actor=Guid.Parse("11111111-1111-1111-1111-111111111111");var other=Guid.Parse("22222222-2222-2222-2222-222222222222");
var now=new DateTimeOffset(2026,12,22,12,0,0,TimeSpan.Zero);var clock=new FakeClock(now);
var valid=new OrganizationSessionPrincipal(actor,now.AddSeconds(5));
var count=0;void Need(bool okay,string label){if(!okay)throw new Exception(label);Console.WriteLine("PASS "+label);count++;}
int Status(IResult? r)=>r is null?200:(r as IStatusCodeHttpResult)?.StatusCode??throw new Exception("unexpected result");
async Task Check(string label,MethodInfo method,OrganizationSessionPrincipal? original,OrganizationSessionPrincipal? current,bool allowed,int want,int calls,bool expireDuring=false,bool throwDuring=false){
 clock.Now=now;int actual=0;
 Func<Guid,Task<bool>> authorize=id=>{actual++;if(id!=actor)throw new Exception("wrong grant user");if(expireDuring)clock.Now=valid.ExpiresUtc;if(throwDuring)throw new TestGrantException();return Task.FromResult(allowed);};
 object?[] args=method==mutate?[original,authorize,clock]:[original,current,authorize,clock];
 try{var r=await (Task<IResult?>)method.Invoke(null,args)!;Need(!throwDuring&&Status(r)==want&&actual==calls,label);}catch(TestGrantException){Need(throwDuring&&actual==calls,label+" propagates failure; no authorization");}
}
await Check("mutation absent",mutate,null,null,true,401,0);
await Check("mutation empty actor",mutate,new(Guid.Empty,valid.ExpiresUtc),null,true,401,0);
await Check("mutation exact expiry",mutate,new(actor,now),null,true,401,0);
await Check("mutation earlier expiry",mutate,new(actor,now.AddTicks(-1)),null,true,401,0);
await Check("mutation global grant",mutate,valid,null,true,200,1);
await Check("mutation scoped grant absent",mutate,valid,null,false,403,1);
await Check("mutation expires after true grant",mutate,valid,null,true,401,1,true);
await Check("mutation expires after false grant",mutate,valid,null,false,401,1,true);
await Check("mutation grant error",mutate,valid,null,false,0,1,false,true);
await Check("settings original missing",fence,null,valid,true,401,0);
await Check("settings current missing",fence,valid,null,true,401,0);
await Check("settings original empty",fence,new(Guid.Empty,valid.ExpiresUtc),new(Guid.Empty,valid.ExpiresUtc),true,401,0);
await Check("settings original expiry",fence,new(actor,now),new(actor,now),true,401,0);
await Check("settings changed actor",fence,valid,new(other,valid.ExpiresUtc),true,401,0);
await Check("settings changed expiry earlier",fence,valid,new(actor,valid.ExpiresUtc.AddTicks(-1)),true,401,0);
await Check("settings changed expiry later",fence,valid,new(actor,valid.ExpiresUtc.AddTicks(1)),true,401,0);
await Check("settings same actor expiry allowed",fence,valid,new(actor,valid.ExpiresUtc),true,200,1);
await Check("settings same session no grant",fence,valid,valid,false,403,1);
await Check("settings exact expiry during true grant",fence,valid,valid,true,401,1,true);
await Check("settings exact expiry during false grant",fence,valid,valid,false,401,1,true);
await Check("settings grant failure",fence,valid,valid,false,0,1,false,true);
var interceptor=new NoOpen();
const string cs="Server=offline.invalid;Database=OfflineOnly;Integrated Security=true";
using var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(cs).AddInterceptors(interceptor).Options);
var query=(IQueryable<Guid>)grant.Invoke(null,[db,actor])!;
var sql=query.ToQueryString();Console.WriteLine(sql);
Need(sql.Contains("[ScopedRoleAssignments]")&&sql.Contains("[RolePermissions]")&&sql.Contains("[RoleId]"),"actual role scope join");
Need(sql.Contains("[UserId]")&&sql.Contains(actor.ToString()),"actual actor parameter");
Need(sql.Contains("[CityId] IS NULL")&&sql.Contains("[BranchId] IS NULL"),"global only");
Need(sql.Contains("COLLATE Latin1_General_100_BIN2")&&sql.Contains("Content.Publish"),"exact canonical permission");
Need(sql.Contains("DATALENGTH(")&&sql.Contains("= 30"),"exact UTF-16 bytes");
Need(interceptor.Opens==0&&db.Database.GetDbConnection().State==ConnectionState.Closed,"zero connection opens");
Console.WriteLine($"TOTAL {count} actual compiled helper/closed SQL translation controls; no SQL execution/auth/DML");
sealed class FakeClock(DateTimeOffset n):TimeProvider {public DateTimeOffset Now=n;public override DateTimeOffset GetUtcNow()=>Now;}
sealed class TestGrantException:Exception;
sealed class NoOpen:DbConnectionInterceptor {
 public int Opens;public override InterceptionResult ConnectionOpening(DbConnection c,ConnectionEventData e,InterceptionResult r){Opens++;throw new Exception("No SQL");}
 public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection c,ConnectionEventData e,InterceptionResult r,CancellationToken ct=default){Opens++;throw new Exception("No SQL");}
}
