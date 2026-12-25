using Kafe2.Web;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using P=Kafe2.Web.Ui13StageMapApprovalCandidate;

int n=0;void Need(bool b,string text){if(!b)throw new Exception(text);Console.WriteLine("PASS "+text);n++;}
var now=new DateTimeOffset(2026,12,22,10,0,0,TimeSpan.Zero);var clock=new FakeClock(now);var keys=new EphemeralDataProtectionProvider();var actor=new OrganizationSessionPrincipal(Guid.NewGuid(),now.AddMinutes(10));var token="o1.m."+new string('A',64);var request=Guid.NewGuid();
var s=new P.Snapshot(P.BranchId,P.BusinessId,P.CityId,"synthetic-only","fictional-only",1.123456m,2.654321m,ReviewState.Pending,ReviewState.Accepted,ReviewState.Pending,true);
Need(!P.Accepted,"compile-time gate disabled");
Need(P.Eligible(s)&&P.Matches(s,s),"synthetic suspended pending exact planned IDs");
foreach(var (label,bad) in new (string,P.Snapshot)[]{("branch",s with{Id=Guid.NewGuid()}),("business",s with{Business=Guid.NewGuid()}),("city",s with{City=Guid.NewGuid()}),("not suspended",s with{Suspended=false}),("business accepted",s with{BusinessState=ReviewState.Accepted}),("owner pending",s with{OwnerState=ReviewState.Pending}),("already map accepted",s with{MapState=ReviewState.Accepted}),("map rejected",s with{MapState=ReviewState.Rejected}),("map needs changes",s with{MapState=ReviewState.NeedsChanges}),("missing lat",s with{Latitude=null}),("missing lon",s with{Longitude=null}),("latitude bound",s with{Latitude=91}),("longitude bound",s with{Longitude=-181}),("precision",s with{Latitude=1.1234567m}),("empty name",s with{Name=""}),("empty address",s with{Address=""})})
 Need(!P.Eligible(bad)&&!P.Matches(s,bad),label+" refused");
foreach(var changed in new[]{s with{Latitude=3.123456m},s with{Longitude=4.654321m},s with{Name="another-name"},s with{Address="another-address"}})
 Need(P.Eligible(changed)&&!P.Matches(s,changed),"state CAS detects changed current value");
Need(P.ValidCoordinates(-90,180)&&P.ValidCoordinates(90,-180),"inclusive valid coordinate bounds");
var proof=P.SealSyntheticSnapshot(keys,s,actor,token,now,request);
Need(proof is not null,"synthetic private protected state proof");
Need(!proof!.Contains("fictional-only")&&!proof.Contains("1.123456")&&!proof.Contains(token),"no plaintext evidence");
var opened=P.OpenSnapshot(keys,proof,actor,token,now);
Need(opened is not null&&opened.State==s&&opened.RequestId==request&&opened.ExpiresUtc==now.AddMinutes(2),"proof exact state/TTL");
Need(P.OpenSnapshot(keys,proof,actor,token,now.AddMinutes(2)) is null,"proof exact expiry denied");
Need(P.OpenSnapshot(keys,proof,actor,token,now.AddSeconds(-1)) is null,"future issued proof denied");
Need(P.OpenSnapshot(keys,proof,new(Guid.NewGuid(),actor.ExpiresUtc),token,now) is null,"other actor denied");
Need(P.OpenSnapshot(keys,proof,actor,"o1.m."+new string('B',64),now) is null,"other bearer denied");
Need(P.OpenSnapshot(keys,proof,new(actor.UserId,actor.ExpiresUtc.AddSeconds(1)),token,now) is null,"other session deadline denied");
Need(P.OpenSnapshot(new EphemeralDataProtectionProvider(),proof,actor,token,now) is null,"other private key ring denied");
var altered=Convert.FromBase64String(proof);altered[^1]^=1;Need(P.OpenSnapshot(keys,Convert.ToBase64String(altered),actor,token,now) is null,"tampered protected snapshot denied");
Need(P.OpenSnapshot(keys,proof+" ",actor,token,now) is null,"noncanonical base64 denied");
Need(P.OpenSnapshot(keys,new string('A',8193),actor,token,now) is null,"oversized evidence denied");
Need(P.SealSyntheticSnapshot(keys,s,actor,"not bearer",now,request) is null,"invalid bearer denied");
foreach(var foreignBearer in new[]{new string('A',64),"o1.k."+new string('A',64),"o1.o."+new string('A',64),"o1.m."+new string('a',64)})
{
    Need(P.SealSyntheticSnapshot(keys,s,actor,foreignBearer,now,request) is null,"wrong role/legacy/noncanonical proof refused");
    Need(P.OpenSnapshot(keys,proof,actor,foreignBearer,now) is null,"wrong role/legacy/noncanonical open refused");
}
Need(OrganizationSessions.TryPortalBearerDigest(token,OrganizationPortalRole.Manager,out var managerDigest)&&opened!.BearerDigest==managerDigest,
    "proof uses exact manager typed digest");

Need(P.SealSyntheticSnapshot(keys,s,actor,token,now,Guid.Empty) is null,"missing request denied");
var shortActor=new OrganizationSessionPrincipal(actor.UserId,now.AddSeconds(30));var shortProof=P.SealSyntheticSnapshot(keys,s,shortActor,token,now,request);
Need(P.OpenSnapshot(keys,shortProof,shortActor,token,now)?.ExpiresUtc==shortActor.ExpiresUtc,"TTL cannot exceed session");
Need(P.OpenSnapshot(keys,shortProof,shortActor,token,shortActor.ExpiresUtc) is null,"session expiry denied");
Need(P.SameFresh(actor,actor,now)&&!P.SameFresh(actor,new(actor.UserId,actor.ExpiresUtc.AddSeconds(1)),now)&&!P.SameFresh(actor,actor,actor.ExpiresUtc),"same current manager session freshness");
var p=opened!;
var reason=P.Reason(p);Need(reason.Length<=96&&reason.StartsWith("MapReview-v1-")&&!reason.Contains("1.123456")&&!reason.Contains(token),"audit reason digest only");
AuditRecord Audit(Guid? actorId=null,Guid? correlation=null,Guid? target=null,Guid? branch=null,string? kind=null,string? action=null,string? why=null)=>new(){Id=Guid.NewGuid(),ActorId=actorId??p.ActorId,CorrelationId=correlation??p.RequestId,TargetId=target??p.State.Id,BranchId=branch??p.State.Id,TargetKind=kind??P.Kind,Action=action??P.Action,ReasonCode=why??reason};
Need(P.ExactReplay([Audit()],p),"exact single historical audit replay");
foreach(var bad in new[]{Audit(actorId:Guid.NewGuid()),Audit(correlation:Guid.NewGuid()),Audit(target:Guid.NewGuid()),Audit(branch:Guid.NewGuid()),Audit(kind:"branch"),Audit(action:"approvemap"),Audit(why:reason+" ")})Need(!P.ExactReplay([bad],p),"wrong audit field denied");
Need(!P.ExactReplay([],p)&&!P.ExactReplay([Audit(),Audit()],p),"no/duplicate audit replay refused");
Need(!P.ExactReplay([Audit()],p with{State=s with{Latitude=4.123456m}}),"changed reviewed snapshot audit denied");
var guard=new NoOpen();
using(var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer("Server=offline.invalid;Database=OfflineOnly;Integrated Security=true").AddInterceptors(guard).Options)){
 var sql=P.Scope(db,actor.UserId).ToQueryString();Console.WriteLine("SCOPE\n"+sql);
 Need(sql.Contains(P.Permission)&&sql.Contains("COLLATE Latin1_General_100_BIN2")&&sql.Contains("DATALENGTH(")&&sql.Contains("34")&&sql.Contains(P.BranchId.ToString()),"exact manager scope planned branch only");
 Need(sql.Contains("[ScopedRoleAssignments]")&&sql.Contains("[RolePermissions]")&&sql.Contains("[CityId] IS NULL")&&sql.Contains("[BranchId] IS NULL"),"global/city/branch exact scope");
 sql=P.ExactCurrent(db,s).ToQueryString();Console.WriteLine("CAS\n"+sql);
 Need(sql.Contains("[Latitude]")&&sql.Contains("[Longitude]")&&sql.Contains("[MapReview]")&&sql.Contains("[BusinessReview]")&&sql.Contains("[OwnerAcceptance]")&&sql.Contains("[IsSuspended]")&&sql.Contains("[CityId]")&&sql.Contains("[BusinessId]")&&sql.Contains("DATALENGTH("),"actual state CAS SQL exact predicates");
 var branchType=db.Model.FindEntityType(typeof(Branch))!;
 Need(!branchType.GetProperties().Any(x=>x.IsConcurrencyToken),"actual Branch has no mapped rowversion");
 Need(guard.OpenCalls==0,"no actual connection");
}
var prepare=await P.PrepareUnarmedAsync(null!,null!,null!,null!,null!,null!,null!,null,P.BranchId,CancellationToken.None);
var apply=await P.ApplyUnarmedAsync(null!,null!,null!,null!,null!,null!,null!,null,P.BranchId,new(proof,true),CancellationToken.None);
Need((prepare as IStatusCodeHttpResult)?.StatusCode==503&&(apply as IStatusCodeHttpResult)?.StatusCode==503,"both unregistered entry points gate before all dependency access");
Console.WriteLine($"TOTAL {n} compiled offline state CAS, DP proof, replay, actual SQL translation and unarmed no-open controls; no real SQL, credentials, auth, coordinate fixture or approval.");
sealed class FakeClock(DateTimeOffset n):TimeProvider{public override DateTimeOffset GetUtcNow()=>n;}
sealed class NoOpen:DbConnectionInterceptor{
 public int OpenCalls;public override InterceptionResult ConnectionOpening(DbConnection connection,ConnectionEventData eventData,InterceptionResult result){OpenCalls++;throw new InvalidOperationException("No SQL");}
 public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,ConnectionEventData eventData,InterceptionResult result,CancellationToken ct=default){OpenCalls++;throw new InvalidOperationException("No SQL");}}
