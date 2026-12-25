using System.Reflection;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
var assembly=Assembly.Load("Kafe2.Web");
var reports=assembly.GetType("Kafe2.Web.Ui13ManagerReports",true)!;
var fence=reports.GetMethod("ReportFence",BindingFlags.Static|BindingFlags.NonPublic)!;
var scope=reports.GetMethod("Scope",BindingFlags.Static|BindingFlags.NonPublic)!;
var commission=assembly.GetType("Kafe2.Web.Ui13ManagerCommissionTiers",true)!;
var fresh=commission.GetMethod("Fresh",BindingFlags.Static|BindingFlags.NonPublic)!;
var now=new FixedClock(new DateTimeOffset(2026,12,22,12,0,0,TimeSpan.Zero));var user=Guid.NewGuid();
var session=new OrganizationSessionPrincipal(user,now.Utc.AddMinutes(1));
int checks=0;
void Need(bool check,string label){if(!check)throw new Exception(label);Console.WriteLine("PASS "+label);checks++;}
bool Fresh(OrganizationSessionPrincipal? p)=>(bool)fresh.Invoke(null,new object?[]{p,now})!;
async Task<int?> Fence(OrganizationSessionPrincipal? original,OrganizationSessionPrincipal? live,Func<Guid,Task<bool>> has)
{var result=await (Task<IResult?>)fence.Invoke(null,new object?[]{original,live,has,now})!;return (result as IStatusCodeHttpResult)?.StatusCode;}
var calls=0;
Task<bool> Allowed(Guid actor){calls++;Need(actor==user,"scope callback exact actor");return Task.FromResult(true);}
Task<bool> Unexpected(Guid _)=>throw new Exception("Scope accessed for invalid session");
Need(Fresh(session),"valid future expiry");
Need(!Fresh(null),"null session");
Need(!Fresh(session with{UserId=Guid.Empty}),"empty user");
Need(!Fresh(session with{ExpiresUtc=now.Utc}),"same instant expired");
Need(!Fresh(session with{ExpiresUtc=now.Utc.AddTicks(-1)}),"past expiry rejected");
Need(await Fence(session,session,Allowed) is null && calls==1,"same actor and session with authorized scope");
Need(await Fence(session,session,_=>Task.FromResult(false))==403,"scope revoked");
Need(await Fence(session,null,Unexpected)==401,"rotation/revocation");
Need(await Fence(session,session with{UserId=Guid.NewGuid()},Unexpected)==401,"other principal");
Need(await Fence(session,session with{ExpiresUtc=session.ExpiresUtc.AddMinutes(1)},Unexpected)==401,"different session expiry");
Need(await Fence(null,session,Unexpected)==401,"missing original");
Need(await Fence(session with{ExpiresUtc=now.Utc},session,Unexpected)==401,"original expired");
Need(await Fence(session,session,_=>{now.Utc=session.ExpiresUtc;return Task.FromResult(true);})==401,"expiry while checking grant");
await using var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer("Server=127.0.0.1,1;Database=NeverConnect_OfflineProof;Integrated Security=true;Connect Timeout=1").Options);
var query=(IQueryable<Guid>)scope.Invoke(null,new object[]{db,user,"Commission.Configure"})!;
var sql=query.ToQueryString();
Need(db.Database.GetDbConnection().State==System.Data.ConnectionState.Closed,"SQL generated without connection");
Need(sql.Contains("COLLATE Latin1_General_100_BIN2",StringComparison.Ordinal),"binary exact permission match in SQL");
Need(sql.Contains("DATALENGTH",StringComparison.OrdinalIgnoreCase),"exact length prevents trailing-space alias");
Need(sql.Contains("Commission.Configure",StringComparison.Ordinal),"specific permission");
Need(sql.Contains("CityId",StringComparison.Ordinal)&&sql.Contains("BranchId",StringComparison.Ordinal)&&sql.Contains("UserId",StringComparison.Ordinal),"actor city/branch/global scope");
Console.WriteLine($"PASS {checks} offline fence and SQL-translation checks; no database open");
sealed class FixedClock(DateTimeOffset utc):TimeProvider{public DateTimeOffset Utc=utc;public override DateTimeOffset GetUtcNow()=>Utc;}
