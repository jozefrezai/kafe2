using Kafe2.Web;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using System.Data.Common;
using P=Kafe2.Web.Ui13ManagerOfferReviewCandidate;
int n=0;void Need(bool b,string text){if(!b)throw new Exception(text);Console.WriteLine("PASS "+text);n++;}
var today=new DateOnly(2026,12,22);var now=new DateTimeOffset(2026,12,22,10,0,0,TimeSpan.Zero);var actor=Guid.NewGuid();var id=Guid.NewGuid();var branch=Guid.NewGuid();
byte[] version=[1,2,3,4,5,6,7,8];byte[] other=[1,2,3,4,5,6,7,9];var encoded=Convert.ToBase64String(version);
var pending=new P.Snapshot(id,branch,version,today,today,new TimeOnly(12,0),new TimeOnly(14,0),1000,ReviewState.Accepted,ReviewState.Pending,null);
var approved=pending with{Manager=ReviewState.Accepted};
OfferWriteOutcome V(P.Snapshot s,ManagerOfferCommand c,DateTimeOffset? at=null,int? floor=1000,byte[]? v=null,Guid? selected=null)=>P.Validate(s,selected??id,v??version,c,at??now,floor);
Need(!P.Accepted,"compile-time gate disabled");
Need(P.TryVersion(encoded,out var parsed)&&parsed.SequenceEqual(version),"canonical exact8 rowversion");
foreach(var bad in new string?[]{null,"","AAAA",encoded+" ",Convert.ToBase64String(new byte[7]),Convert.ToBase64String(new byte[9])})Need(!P.TryVersion(bad,out _),"invalid rowversion refused");
Need(V(pending,ManagerOfferCommand.Approve)==OfferWriteOutcome.Updated,"valid normal approval at floor");
Need(V(pending,ManagerOfferCommand.Reject)==OfferWriteOutcome.Updated,"valid reject");
Need(V(approved,ManagerOfferCommand.Stop)==OfferWriteOutcome.Updated,"valid stop");
Need(V(pending,ManagerOfferCommand.Stop)==OfferWriteOutcome.Conflict&&V(approved,ManagerOfferCommand.Approve)==OfferWriteOutcome.Conflict,"wrong state denied");
Need(V(pending,ManagerOfferCommand.Approve,v:other)==OfferWriteOutcome.Conflict,"stale version denied");
Need(V(pending,ManagerOfferCommand.Approve,v:new byte[7])==OfferWriteOutcome.Invalid,"wrong rowversion size invalid");
Need(V(pending,ManagerOfferCommand.Approve,selected:Guid.NewGuid())==OfferWriteOutcome.Conflict,"wrong offer denied");
foreach(var bad in new[]{pending with{Owner=ReviewState.Pending},pending with{Owner=ReviewState.Rejected},pending with{Manager=ReviewState.Rejected},pending with{Stopped=now},pending with{BranchId=Guid.Empty}})Need(V(bad,ManagerOfferCommand.Approve)==OfferWriteOutcome.Conflict,"state prerequisite denied");
Need(V(pending with{First=today.AddDays(1)},ManagerOfferCommand.Approve)==OfferWriteOutcome.Invalid,"reversed date invalid");
Need(V(pending with{Ends=pending.Starts},ManagerOfferCommand.Approve)==OfferWriteOutcome.Invalid,"equal time invalid");
Need(V(pending,ManagerOfferCommand.Approve,now.AddMinutes(29).AddSeconds(59))==OfferWriteOutcome.Updated,"before final local closing valid");
Need(V(pending,ManagerOfferCommand.Approve,now.AddMinutes(30))==OfferWriteOutcome.Conflict,"exact end local stale approval");
Need(V(pending,ManagerOfferCommand.Reject,now.AddMinutes(31))==OfferWriteOutcome.Updated,"same-day expired rejection preserves behavior");
Need(V(approved,ManagerOfferCommand.Stop,now.AddMinutes(31))==OfferWriteOutcome.Updated,"same-day expired stop preserves behavior");
Need(V(pending with{Last=today.AddDays(-1),First=today.AddDays(-1)},ManagerOfferCommand.Approve)==OfferWriteOutcome.Conflict,"prior date approval denied");
var overnight=approved with{Starts=new TimeOnly(22,0),Ends=new TimeOnly(2,0)};
var tail=new DateTimeOffset(2026,12,22,22,29,59,TimeSpan.Zero); // Dec23 01:59:59 Tehran
Need(V(overnight,ManagerOfferCommand.Stop,tail)==OfferWriteOutcome.Updated,"overnight approved tail can stop before end");
Need(V(overnight,ManagerOfferCommand.Stop,tail.AddSeconds(1))==OfferWriteOutcome.Conflict,"overnight exact end stale");
Need(V(overnight with{Manager=ReviewState.Pending},ManagerOfferCommand.Approve,tail)==OfferWriteOutcome.Conflict,"no late approval of previous-date overnight");
Need(V(overnight with{Manager=ReviewState.Pending},ManagerOfferCommand.Approve,now)==OfferWriteOutcome.Updated,"last start date future overnight approval");
Need(V(overnight with{Manager=ReviewState.Pending,Last=DateOnly.MaxValue},ManagerOfferCommand.Approve,now)==OfferWriteOutcome.Invalid,"unrepresentable overnight final day invalid");
Need(V(pending with{Discount=999},ManagerOfferCommand.Approve)==OfferWriteOutcome.Invalid,"below configured floor");
Need(V(pending with{Discount=700},ManagerOfferCommand.Approve,floor:700)==OfferWriteOutcome.Updated,"configured lower floor honored");
Need(V(pending with{Discount=1000},ManagerOfferCommand.Approve,floor:1001)==OfferWriteOutcome.Invalid,"raised floor at review blocks stale draft");
Need(V(pending with{Discount=9999},ManagerOfferCommand.Approve,floor:1)==OfferWriteOutcome.Updated,"no artificial ceiling below 100");
Need(PublicOfferPublicationPolicy.IsBusinessValid(1000,10000)&&!PublicOfferPublicationPolicy.ZeroDueNormalCheckoutAccepted,"100 valid business input; gate closed");
Need(V(pending with{Discount=10000},ManagerOfferCommand.Approve)==OfferWriteOutcome.Invalid,"100 not publishable while gate closed");
Need(V(pending with{Discount=10000},ManagerOfferCommand.Approve,floor:10000)==OfferWriteOutcome.Invalid,"floor100 still does not bypass zero-due gate");
Need(V(pending with{Discount=10001},ManagerOfferCommand.Approve)==OfferWriteOutcome.Invalid,"above natural 100 invalid");
Need(V(pending with{Discount=10000},ManagerOfferCommand.Reject)==OfferWriteOutcome.Updated,"100 pending can be rejected");
Need(V(approved with{Discount=10000},ManagerOfferCommand.Stop)==OfferWriteOutcome.Updated,"already approved legacy 100 can be stopped");
Need(V(pending,ManagerOfferCommand.Approve,floor:null)==OfferWriteOutcome.Invalid,"approval cannot bypass floor");
var principal=new OrganizationSessionPrincipal(actor,now.AddMinutes(2));Need(P.Fresh(principal,now)&&P.SameFresh(principal,principal,now),"same fresh session");
Need(!P.Fresh(principal,principal.ExpiresUtc)&&!P.SameFresh(principal,principal,principal.ExpiresUtc),"exact session expiry");
Need(!P.SameFresh(principal,new(Guid.NewGuid(),principal.ExpiresUtc),now)&&!P.SameFresh(principal,new(actor,principal.ExpiresUtc.AddSeconds(1)),now),"changed actor/session denied");
var guard=new NoOpen();
using(var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer("Server=offline.invalid;Database=OfflineOnly;Integrated Security=true").AddInterceptors(guard).Options)){
 var sql=P.Scope(db,actor).ToQueryString();Console.WriteLine("SCOPE\n"+sql);
 Need(sql.Contains(P.Permission)&&sql.Contains("COLLATE Latin1_General_100_BIN2")&&sql.Contains("DATALENGTH(")&&sql.Contains("26"),"exact manager review permission SQL");
 Need(sql.Contains("[ScopedRoleAssignments]")&&sql.Contains("[RolePermissions]")&&sql.Contains("[CityId] IS NULL")&&sql.Contains("[BranchId] IS NULL"),"current global/city/branch scope");
 foreach(var a in new[]{false,true}){
  var q=P.Query(db,actor,a,now).ToQueryString();Console.WriteLine("QUEUE "+a+"\n"+q);
  Need(q.Contains(P.Permission)&&q.Contains("COLLATE Latin1_General_100_BIN2")&&q.Contains("DATALENGTH(")&&q.Contains("[BranchId]")&&q.Contains("[ManagerApproval]")&&q.Contains("[OwnerApproval]")&&q.Contains("[StoppedUtc]"),"queue exact scope/state before cap "+a);
  Need(q.Contains("101")&&q.Contains("ORDER BY")&&q.Contains("[Version]")&&q.Contains("[LastLocalDate]"),"queue cap/order/current version metadata "+a);
 }
 var v=db.Model.FindEntityType(typeof(BranchOffer))!.FindProperty(nameof(BranchOffer.Version))!;
 Need(v.IsConcurrencyToken&&v.ValueGenerated==ValueGenerated.OnAddOrUpdate,"actual BranchOffer SQL rowversion token mapped");
 Need(guard.OpenCalls==0,"no actual SQL connection");
}
var denied=await P.DecideUnarmedAsync(null!,null!,null!,null!,"",id,new(encoded,true),ManagerOfferCommand.Approve,CancellationToken.None);
Need((denied as IStatusCodeHttpResult)?.StatusCode==503,"unregistered gate before all dependency access");
Console.WriteLine($"TOTAL {n} compiled offline actual business policy/time/version/scope and SQL translation/no-open controls; no real SQL, auth, mutation or publication.");
sealed class NoOpen:DbConnectionInterceptor{
 public int OpenCalls;public override InterceptionResult ConnectionOpening(DbConnection connection,ConnectionEventData eventData,InterceptionResult result){OpenCalls++;throw new InvalidOperationException("No SQL");}
 public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,ConnectionEventData eventData,InterceptionResult result,CancellationToken ct=default){OpenCalls++;throw new InvalidOperationException("No SQL");}}
