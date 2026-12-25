using Kafe2.Web;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using System.Data;
using System.Transactions;
using P=Kafe2.Web.Ui13ManagerMarketerGrantPolicy;
using D=Kafe2.Web.Ui13ManagerMarketerDelegation;

int n=0;
void Need(bool b,string label){if(!b)throw new Exception(label);Console.WriteLine("PASS "+label);n++;}
var manager=Guid.NewGuid();var target=Guid.NewGuid();var branch=Guid.NewGuid();var roleId=Guid.NewGuid();var request=Guid.NewGuid();
var other=Guid.NewGuid();var clock=new FakeClock(new DateTimeOffset(2026,12,22,10,0,0,TimeSpan.Zero));var start=clock.GetUtcNow();
var principal=new OrganizationSessionPrincipal(manager,start.AddMinutes(2));
Need(P.Fresh(principal,clock)&&P.SameFresh(principal,principal,clock),"fresh exact actor");
Need(!P.Fresh(null,clock)&&!P.Fresh(new(Guid.Empty,principal.ExpiresUtc),clock),"empty actor denied");
Need(!P.SameFresh(principal,new(other,principal.ExpiresUtc),clock),"changed actor denied");
Need(!P.SameFresh(principal,new(manager,principal.ExpiresUtc.AddSeconds(1)),clock),"changed session expiry denied");
clock.Now=principal.ExpiresUtc;Need(!P.Fresh(principal,clock)&&!P.SameFresh(principal,principal,clock),"exact expiry denied");
clock.Now=start;
AuditRecord A(string kind=D.Kind,string action=D.GrantAction,string permission=P.Draft,Guid? actor=null,Guid? tgt=null,Guid? br=null,Guid? correlation=null)=>new(){Id=Guid.NewGuid(),ActorId=actor??manager,CorrelationId=correlation??request,TargetId=tgt??target,BranchId=br??branch,Action=action,TargetKind=kind,ReasonCode=permission,RecordedUtc=start};
bool Replay(params AuditRecord[] r)=>P.ExactReplay(r,manager,request,target,branch,D.GrantAction,P.Draft);
Need(Replay(A()),"exact replay accepted");
foreach(var (label,a) in new (string,AuditRecord)[]{("other actor",A(actor:other)),("other request",A(correlation:other)),("other target",A(tgt:other)),("other branch",A(br:other)),("revoke",A(action:D.RevokeAction)),("lowercase action",A(action:D.GrantAction.ToLowerInvariant())),("alias kind case",A(kind:D.Kind.ToLowerInvariant())),("alias kind space",A(kind:D.Kind+" ")),("other capability",A(permission:P.Commission)),("alias permission",A(permission:P.Draft+" "))})Need(!Replay(a),label+" replay denied");
Need(!Replay()&&!Replay(A(),A()),"no/duplicate audit replay refused");
var tag=$"{D.Kind}.{target:N}.{branch:N}.{P.Draft}";
IdentityRole<Guid> R(string? name=null,string? normalized=null)=>new(){Id=roleId,Name=name??tag,NormalizedName=normalized??tag.ToUpperInvariant()};
ScopedRoleAssignment Row(Guid? uid=null,Guid? bid=null,Guid? city=null,Guid? rid=null)=>new(){Id=Guid.NewGuid(),UserId=uid??target,RoleId=rid??roleId,BranchId=bid??branch,CityId=city};
bool Shape(IdentityRole<Guid> role,string[] perms,ScopedRoleAssignment[] rows,bool hasIdentity=false)=>P.DedicatedRoleShape(role,tag,P.Draft,perms,rows,target,branch,hasIdentity);
Need(Shape(R(),[P.Draft],[])&&Shape(R(),[P.Draft],[Row()]),"exact dedicated dormant/assigned shape");
Need(!Shape(R(name:tag+" "),[P.Draft],[Row()]),"alias role name denied");
Need(!Shape(R(normalized:tag),[P.Draft],[Row()]),"alias normalized role denied");
Need(!Shape(R(),[],[Row()])&&!Shape(R(),[P.Draft,P.Commission],[Row()]),"wrong role permission count denied");
Need(!Shape(R(),[P.Draft.ToLowerInvariant()],[Row()])&&!Shape(R(),[P.Draft+" "],[Row()]),"alias capability denied");
Need(!Shape(R(),[P.Draft],[Row(),Row()]),"multiple scoped assignments denied");
Need(!Shape(R(),[P.Draft],[Row(uid:other)])&&!Shape(R(),[P.Draft],[Row(bid:other)])&&!Shape(R(),[P.Draft],[Row(city:other)])&&!Shape(R(),[P.Draft],[Row(rid:other)]),"unexpected user/branch/city/role denied");
Need(!Shape(R(),[P.Draft],[Row()],true),"identity-role reuse denied");

const string cs="Server=offline.invalid;Database=OfflineOnly;Integrated Security=true";
var guard=new NoOpen();
using(var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(cs).AddInterceptors(guard).Options)){
 Need(P.CanBegin(db)&&db.Database.GetDbConnection().State==ConnectionState.Closed,"fresh no-open actual SQL Server context");
 using(var scope=new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))Need(!P.CanBegin(db),"ambient refused");
 foreach(var permission in new[]{P.Assign,P.Register}){
  var sql=P.Scope(db,manager,permission).ToQueryString();
  Console.WriteLine("SCOPE "+permission+"\n"+sql);
  Need(sql.Contains("COLLATE Latin1_General_100_BIN2")&&sql.Contains("DATALENGTH("),permission+" exact key plus bytes");
  Need(sql.Contains(permission)&&sql.Contains((permission.Length*2).ToString()),permission+" canonical and exact length");
  Need(sql.Contains("[BranchId] IS NULL")&&sql.Contains("[CityId] IS NULL")&&sql.Contains("[ScopedRoleAssignments]")&&sql.Contains("[RolePermissions]"),permission+" scope unchanged");
 }
 var branches=P.CafeBranches(db,manager).ToQueryString();Need(branches.Contains("[Businesses]")&&branches.Contains("[Type]")&&branches.Contains(P.Assign),"cafe only exact manager scope");
 var countSql=P.Counts(db,manager,[branch,other]).ToQueryString();Console.WriteLine("COUNTS\n"+countSql);
 Need(countSql.Contains(P.Draft)&&countSql.Contains(P.Commission)&&countSql.Contains(P.Register)&&countSql.Contains(P.Assign),"all four exact grant predicates");
 Need(System.Text.RegularExpressions.Regex.Matches(countSql,"COLLATE Latin1_General_100_BIN2").Count>=4&&System.Text.RegularExpressions.Regex.Matches(countSql,"DATALENGTH\\(").Count>=4,"all four permissions exact collation and length");
 Need(countSql.Contains("SELECT DISTINCT")&&countSql.Contains("GROUP BY")&&countSql.Contains("COUNT(*)"),"deduplicates user+branch+capability before count");
 Need(countSql.Contains("[BranchId]")&&countSql.Contains("[CityId]")&&countSql.Contains("[UserId]")&&countSql.Contains("[RoleId]"),"assigned branch and exact eligible scope retained");
 foreach(var permission in new[]{P.Draft,P.Commission}){var sql=P.MasterPermission(db,permission).ToQueryString();Need(sql.Contains("COLLATE Latin1_General_100_BIN2")&&sql.Contains("DATALENGTH(")&&sql.Contains(permission),permission+" exact master row");}
 var mfa=P.MfaEnrollment(db,target).ToQueryString();Need(mfa.Contains("dbo.OrganizationMfa")&&mfa.Contains("UserId")&&!mfa.Contains("ProtectedSecret"),"enrollment existence only, no factor bytes");
 var ready=P.CredentialReady(db,target).Select(u=>u.Id).ToQueryString();Need(ready.Contains("TwoFactorEnabled")&&ready.Contains("PasswordHash")&&ready.Contains("SecurityStamp"),"target flags and credential stamp");
 try{P.Scope(db,manager,P.Draft);throw new Exception("unexpected scope");}catch(ArgumentException){Need(true,"invalid scope refused");}
 try{P.MasterPermission(db,P.Assign);throw new Exception("unexpected permission");}catch(ArgumentException){Need(true,"invalid master capability refused");}
 db.Attach(new KafeUser{Id=other});Need(!P.CanBegin(db),"tracked context denied");
 Need(guard.OpenCalls==0&&db.Database.GetDbConnection().State==ConnectionState.Closed,"no actual SQL connection");
}
using(var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(cs,x=>x.EnableRetryOnFailure()).AddInterceptors(guard).Options))Need(!P.CanBegin(db)&&guard.OpenCalls==0,"retry strategy denied no connection");
Console.WriteLine($"TOTAL {n} compiled offline actual expression/SQL translation, replay and role shape checks; no real SQL, transaction, auth or mutation.");
sealed class FakeClock(DateTimeOffset n):TimeProvider{public DateTimeOffset Now=n;public override DateTimeOffset GetUtcNow()=>Now;}
sealed class NoOpen:DbConnectionInterceptor{
 public int OpenCalls;public override InterceptionResult ConnectionOpening(DbConnection connection,ConnectionEventData eventData,InterceptionResult result){OpenCalls++;throw new InvalidOperationException("No SQL");}
 public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,ConnectionEventData eventData,InterceptionResult result,CancellationToken ct=default){OpenCalls++;throw new InvalidOperationException("No SQL");}
}
