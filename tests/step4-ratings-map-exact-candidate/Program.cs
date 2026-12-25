using Kafe2.Web;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using System.Text.Json;
using System.Transactions;
using P=Kafe2.Web.Ui13ManagerPrivateBranchReviewScope;
using S=Kafe2.Web.Ui13ManagerQueueReadSnapshot;
using R=Kafe2.Web.Ui13ManagerRatings;
using M=Kafe2.Web.Ui13ManagerMapReadiness;
int n=0;void Need(bool b,string label){if(!b)throw new Exception(label);Console.WriteLine("PASS "+label);n++;}
var actor=Guid.NewGuid();var branch=Guid.NewGuid();var foreign=Guid.NewGuid();var token="o1.m."+new string('A',64);
var clock=new FakeClock(new DateTimeOffset(2026,12,22,10,0,0,TimeSpan.Zero));var start=clock.GetUtcNow();var expires=start.AddMinutes(2);
int? Code(IResult r)=>(r as IStatusCodeHttpResult)?.StatusCode;
string Json(IResult r)=>JsonSerializer.Serialize(((IValueHttpResult)r).Value,new JsonSerializerOptions(JsonSerializerDefaults.Web));
DefaultHttpContext Http(string q=""){var c=new DefaultHttpContext();c.Request.Scheme="https";c.Request.Host=new HostString("synthetic.invalid");c.Request.Method="GET";c.Request.QueryString=new QueryString(q);return c;}
var guard=new NoOpen();
const string cs="Server=offline.invalid;Database=OfflineOnly;Integrated Security=true";
using(var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(cs).AddInterceptors(guard).Options)){
 foreach(var key in new[]{P.Ratings,P.Map}){
  var sql=P.Scope(db,actor,key).ToQueryString();Console.WriteLine("SCOPE "+key+"\n"+sql);
  Need(sql.Contains(key)&&sql.Contains("COLLATE Latin1_General_100_BIN2")&&sql.Contains("DATALENGTH("),key+" exact grant SQL");
  Need(sql.Contains((key.Length*2).ToString())&&sql.Contains("[ScopedRoleAssignments]")&&sql.Contains("[RolePermissions]")&&sql.Contains("[CityId] IS NULL")&&sql.Contains("[BranchId] IS NULL"),key+" scope+exact bytes unchanged");
 }
 var branches=R.BranchQuery(db,actor).ToQueryString();Console.WriteLine("RATING BRANCHES\n"+branches);Need(branches.Contains("TOP(")&&branches.Contains("101")&&branches.Contains(P.Ratings)&&branches.Contains("ORDER BY"),"rating branches exact scope before101");
 var rating=R.RatingsQuery(db,actor,branch,4).ToQueryString();Console.WriteLine("RATINGS\n"+rating);
 Need(rating.Contains(P.Ratings)&&rating.Contains("COLLATE Latin1_General_100_BIN2")&&rating.Contains("DATALENGTH(")&&rating.Contains("[VisitRatings]")&&rating.Contains("[Visits]")&&rating.Contains("[Bookings]")&&rating.Contains("[BranchId]"),"private rating SELECT exact scope and original relation");
 Need(rating.Contains("100")&&rating.Contains("[Stars]")&&rating.Contains("ORDER BY")&&rating.Contains("[ArrivedUtc]"),"filter/cap/order preserved");
 var projection=rating.Split("SELECT TOP",StringSplitOptions.None)[1].Split("\nFROM",StringSplitOptions.None)[0];
 Need(projection.Contains("[Stars]")&&projection.Contains("[ManagerOnlyComment]")&&!projection.Contains("[Id]")&&!projection.Contains("CustomerId"),"rating select only stars/comment");
 var map=M.Query(db,actor,"synthetic").ToQueryString();Console.WriteLine("MAP\n"+map);
 Need(map.Contains(P.Map)&&map.Contains("COLLATE Latin1_General_100_BIN2")&&map.Contains("DATALENGTH(")&&map.Contains("101")&&map.Contains("ORDER BY")&&map.Contains("[Latitude]")&&map.Contains("[Longitude]"),"map exact scope, cap, coordinates check");
 Need(S.CanBegin(db)&&guard.OpenCalls==0,"actual no-open relational context");
 try{P.Scope(db,actor,"Other");throw new Exception("bad scope");}catch(ArgumentException){Need(true,"invalid local permission refused");}
}
foreach(var kind in new[]{"ratings-branches","ratings-detail","map-list","map-access"})
foreach(var mode in new[]{"valid","final-revoke","scope-lost","late-scope-lost","expired-final","late-expiry","expired-rollback","bad-filter","empty","too-many","sentinel-lost","initial-denied"}){
 clock.Now=start;var lease=new FakeLease();if(mode=="expired-rollback")lease.OnRollback=()=>clock.Now=expires;
 var req=Http(mode=="bad-filter"?"?extra=wrong":kind=="ratings-detail"?"?stars=4":"");int auth=0,reads=0,scopes=0;Guid[] touched=[];int? selectedStars=null;
 void Inside(){if(!lease.Active)throw new Exception("outside lease");}
 Task<OrganizationSessionPrincipal?> Auth(string? t,CancellationToken ct){Inside();auth++;return Task.FromResult<OrganizationSessionPrincipal?>(mode=="final-revoke"&&auth==2?null:new(actor,expires));}
 Task<bool> Grant(Guid who,Guid[] ids,CancellationToken ct){Inside();scopes++;touched=ids;Need(who==actor,"actual actor scope");if(mode=="expired-final"&&ids.Length>0||mode=="late-expiry"&&(kind=="ratings-branches"||scopes==2))clock.Now=expires;
  return Task.FromResult(!(mode=="scope-lost"&&(ids.Length>0||scopes==2)||mode=="late-scope-lost"&&(kind=="ratings-branches"||scopes==2)||mode=="sentinel-lost"&&ids.Contains(foreign)||mode=="initial-denied"&&scopes==1));}
 Guid[] PageIds(){if(mode=="empty")return [];if(mode=="too-many")return Enumerable.Range(0,102).Select(_=>Guid.NewGuid()).ToArray();if(mode=="sentinel-lost")return Enumerable.Range(0,100).Select(_=>Guid.NewGuid()).Append(foreign).ToArray();return [branch];}
 async Task<IResult> Run(Action<DateTimeOffset> complete,CancellationToken ct){
  Inside();
  if(kind=="ratings-branches")return await R.HandleBranchesAsync(req,token,clock,Auth,Grant,(u,t)=>{Inside();reads++;return Task.FromResult(PageIds().Select(id=>new R.BranchItem(id,"synthetic")).ToArray());},complete,ct);
  if(kind=="ratings-detail")return await R.HandleRatingsAsync(req,token,branch,clock,Auth,Grant,(u,b,stars,t)=>{Inside();reads++;selectedStars=stars;Need(b==branch,"exact requested branch");return Task.FromResult(mode=="empty"?[]:mode=="too-many"?Enumerable.Repeat(new R.RatingItem(4,"comment"),101).ToArray():[new(4,"comment")]);},complete,ct);
  return await M.HandleAsync(req,token,clock,kind=="map-access",Auth,Grant,(u,q,t)=>{Inside();reads++;return Task.FromResult(PageIds().Select(id=>new M.Row(id,"synthetic",ReviewState.Pending,true)).ToArray());},complete,ct);
 }
 var result=await S.RunCoreAsync(clock,ct=>{lease.Active=true;return Task.FromResult<S.IReadLease>(lease);},Run,CancellationToken.None);
 var status=Code(result);var label=kind+" "+mode;
 int expect=mode switch{
 "valid"=>kind=="map-access"?204:200,
 "final-revoke" or "expired-rollback" or "late-expiry"=>401,
 "expired-final"=>kind=="map-access"?204:401,
 "scope-lost" or "late-scope-lost" or "initial-denied"=>kind=="ratings-detail"?404:403,
 "bad-filter"=>400,
 "empty"=>kind=="ratings-branches"?403:kind=="map-access"?204:200,
 "too-many"=>kind=="map-access"?204:503,
 "sentinel-lost"=>kind is "ratings-branches" or "map-list"?403:kind=="map-access"?204:200,
 _=>500};
 Need(status==expect,label+" status "+expect);
 Need(lease.RolledBack&&lease.Disposed&&!lease.Active,label+" rollback/dispose");
 if(kind=="map-access")Need(reads==0,label+" no data query");
 if(mode=="sentinel-lost"&&kind is "ratings-branches" or "map-list")Need(touched.Length==101&&touched.Contains(foreign),label+" includes sentinel");
 if(mode=="valid"&&kind=="ratings-detail"){Need(selectedStars==4&&Json(result).Contains("\"comment\":\"comment\"")&&!Json(result).Contains("\"id\""),"ratings DTO stars/comment only");}
 if(mode=="valid"&&kind=="map-list"){var payload=Json(result);Need(payload.Contains("hasValidCoordinates")&&payload.Contains("mapStatus")&&!payload.Contains("branchId")&&!payload.Contains("latitude")&&!payload.Contains("longitude"),"map DTO no raw coords or ID");}
 if(mode=="valid")Need(auth==2,label+" same-session final auth");
 if(mode=="late-scope-lost"&&kind=="ratings-detail")Need(reads==1&&scopes==2,label+" actual post-comment denial");
 if(mode=="late-expiry"&&kind=="ratings-detail")Need(reads==1&&scopes==2,label+" actual post-comment expiry denial");
}
foreach(var q in new[]{"?stars=0","?stars=6","?stars=4&stars=5","?stars=04","?extra=wrong"}){
 clock.Now=start;var l=new FakeLease();int read=0;var r=await S.RunCoreAsync(clock,ct=>{l.Active=true;return Task.FromResult<S.IReadLease>(l);},(complete,ct)=>R.HandleRatingsAsync(Http(q),token,branch,clock,(_,_)=>Task.FromResult<OrganizationSessionPrincipal?>(new(actor,expires)),(_,_,_)=>Task.FromResult(true),(_,_,_,_)=>{read++;return Task.FromResult<R.RatingItem[]>([]);},complete,ct),CancellationToken.None);
 Need(Code(r)==400&&read==0,"invalid stars filter rejected no private query "+q);
}
clock.Now=start;var hiddenLease=new FakeLease();var hidden=await S.RunCoreAsync(clock,ct=>{hiddenLease.Active=true;return Task.FromResult<S.IReadLease>(hiddenLease);},(complete,ct)=>R.HandleRatingsAsync(Http("?stars=invalid"),token,branch,clock,(_,_)=>Task.FromResult<OrganizationSessionPrincipal?>(new(actor,expires)),(_,_,_)=>Task.FromResult(false),(_,_,_,_)=>throw new Exception("inaccessible data query"),complete,ct),CancellationToken.None);
Need(Code(hidden)==404&&hiddenLease.RolledBack&&hiddenLease.Disposed,"inaccessible branch invalid filter stays404, no data");
Console.WriteLine($"TOTAL {n} compiled actual handler/fake lease and EF no-open SQL translation controls; no real SQL, transaction locks, provider, or auth.");
sealed class FakeClock(DateTimeOffset n):TimeProvider{public DateTimeOffset Now=n;public override DateTimeOffset GetUtcNow()=>Now;}
sealed class FakeLease:S.IReadLease{public bool Active,RolledBack,Disposed;public Action? OnRollback;public bool IsClean=>Active;
 public Task RollbackAsync(CancellationToken ct){RolledBack=true;Active=false;OnRollback?.Invoke();return Task.CompletedTask;}
 public ValueTask DisposeAsync(){Disposed=true;Active=false;return ValueTask.CompletedTask;}}
sealed class NoOpen:DbConnectionInterceptor{
 public int OpenCalls;public override InterceptionResult ConnectionOpening(DbConnection connection,ConnectionEventData eventData,InterceptionResult result){OpenCalls++;throw new InvalidOperationException("No SQL");}
 public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,ConnectionEventData eventData,InterceptionResult result,CancellationToken ct=default){OpenCalls++;throw new InvalidOperationException("No SQL");}}
