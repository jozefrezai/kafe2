using Kafe2.Web;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Transactions;
using S=Kafe2.Web.Ui13ManagerQueueReadSnapshot;
using N=Kafe2.Web.Ui13ManagerNoShowRefunds;
using I=Kafe2.Web.Ui13ManagerInvoiceDisputes;

int n=0;
void Need(bool b,string label){if(!b)throw new Exception(label);Console.WriteLine("PASS "+label);n++;}
int? Code(IResult r)=>(r as IStatusCodeHttpResult)?.StatusCode;
var token="o1.m."+new string('A',64);var user=Guid.NewGuid();var branch=Guid.NewGuid();var other=Guid.NewGuid();
var clock=new FakeClock(new DateTimeOffset(2026,12,22,10,0,0,TimeSpan.Zero));var start=clock.GetUtcNow();
DefaultHttpContext Http(){var c=new DefaultHttpContext();c.Request.Scheme="https";c.Request.Host=new HostString("synthetic.invalid");c.Request.Method="GET";return c;}
Need(S.Preflight(Http(),token) is null,"valid syntax no network");
var req=Http();req.Request.Method="POST";Need(Code(S.Preflight(req,token)!)==405,"GET only");
req=Http();req.Request.Scheme="http";Need(Code(S.Preflight(req,token)!)==503,"HTTPS only");
req=Http();req.Request.Headers.Origin="https://other.invalid";Need(Code(S.Preflight(req,token)!)==403,"origin denied");
req=Http();req.Request.Headers.Origin="https://synthetic.invalid";Need(S.Preflight(req,token) is null,"exact origin");
foreach(var bad in new string?[]{null,"","xyz",new string('G',64),new string('A',63),new string('A',64),"o1.k."+new string('A',64),"o1.o."+new string('A',64),"o1.m."+new string('a',64)})Need(Code(S.Preflight(Http(),bad)!)==401,"invalid bearer before begin");
Need(S.ReadBudget==TimeSpan.FromSeconds(5)&&S.CleanupBudget==TimeSpan.FromSeconds(2)&&S.CommandTimeoutSeconds==3,"bounded time constants");
const string cs="Server=offline.invalid;Database=OfflineOnly;Integrated Security=true";
using(var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(cs).Options)){
 Need(S.CanBegin(db)&&db.Database.GetDbConnection().State==ConnectionState.Closed,"actual SQL Server context guard no open");
 using(var scope=new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))Need(!S.CanBegin(db),"ambient transaction rejected before opening");
 Need(S.CanBegin(db),"ambient released");
 db.Attach(new KafeUser{Id=Guid.NewGuid()});Need(!S.CanBegin(db),"tracked context denied");
}
using(var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(cs,x=>x.EnableRetryOnFailure()).Options))Need(!S.CanBegin(db)&&db.Database.GetDbConnection().State==ConnectionState.Closed,"retry strategy denied no open");

foreach(var invoice in new[]{false,true})
foreach(var mode in new[]{"valid","access","revoked-final-auth","lost-touched","sentinel-lost","expired-final-scope","expired-roll-back","nonclean","rollback-failure","dispose-failure","adapter-no-deadline","bad-filter","empty-with-grant","empty-no-grant","read-failure","caller-cancel"}){
 clock.Now=start;var lease=new FakeLease();var c=Http();int authCalls=0,scopeCalls=0,readCalls=0;Guid[] touched=[];var expires=start.AddMinutes(2);var access=mode=="access";
 using var caller=new CancellationTokenSource();
 if(mode=="bad-filter")c.Request.QueryString=new QueryString("?status=invalid");
 if(mode=="nonclean")lease.Clean=false;
 if(mode=="rollback-failure")lease.RollbackFailure=true;
 if(mode=="dispose-failure")lease.DisposeFailure=true;
 if(mode=="expired-roll-back")lease.OnRollback=()=>clock.Now=expires;
 void Inside(){if(!lease.Active)throw new Exception("callback outside lease");}
 Task<OrganizationSessionPrincipal?> Auth(string? t,CancellationToken ct){Inside();authCalls++;if(mode=="revoked-final-auth"&&authCalls==2)return Task.FromResult<OrganizationSessionPrincipal?>(null);return Task.FromResult<OrganizationSessionPrincipal?>(new(user,expires));}
 Task<bool> Scope(Guid a,Guid[] b,CancellationToken ct){Inside();scopeCalls++;if(a!=user)throw new Exception("wrong scope actor");if(scopeCalls==2)touched=b;if(mode=="expired-final-scope"&&scopeCalls==2)clock.Now=expires;if(mode=="caller-cancel"&&scopeCalls==2)caller.Cancel();return Task.FromResult(!(mode=="lost-touched"&&scopeCalls==2||mode=="sentinel-lost"&&b.Contains(other)||mode=="empty-no-grant"&&scopeCalls==2));}
 Guid[] Rows(){if(mode=="read-failure")throw new InvalidOperationException();if(mode.StartsWith("empty"))return [];if(mode=="sentinel-lost")return Enumerable.Repeat(branch,100).Append(other).ToArray();return [branch];}
 async Task<IResult> Run(Action<DateTimeOffset> complete,CancellationToken ct){
  Inside();if(mode=="adapter-no-deadline")return Results.Ok();
  if(invoice)return await I.HandleAsync(c,token,clock,access,Auth,Scope,(a,f,t)=>{Inside();readCalls++;return Task.FromResult(Rows().Select(b=>new I.Row(b,"synthetic",ReviewState.Pending,start,null,true)).ToArray());},ct,complete);
  return await N.HandleAsync(c,token,clock,access,Auth,Scope,(a,f,t)=>{Inside();readCalls++;return Task.FromResult(Rows().Select(b=>new N.Row(b,"synthetic",ReviewState.Pending,start,null)).ToArray());},ct,complete);
 }
 IResult? result=null;bool cancelled=false;
 try{result=await S.RunCoreAsync(clock,ct=>{lease.Active=true;return Task.FromResult<S.IReadLease>(lease);},Run,caller.Token);}catch(OperationCanceledException){cancelled=true;}
 var tag=(invoice?"invoice ":"no-show ")+mode;
 if(mode=="caller-cancel")Need(cancelled,tag+" caller cancellation preserved");
 else{var expected=mode switch{"valid" or "empty-with-grant"=>200,"access"=>204,"revoked-final-auth" or "expired-final-scope" or "expired-roll-back"=>401,"lost-touched" or "sentinel-lost" or "empty-no-grant"=>403,"bad-filter"=>400,_=>503};Need(Code(result!)==expected,tag+" status "+expected);}
 Need(lease.RolledBack&&lease.Disposed&&!lease.Active,tag+" rollback/dispose no commit");
 if(mode=="valid")Need(authCalls==2&&scopeCalls==2&&readCalls==1&&touched.SequenceEqual([branch]),tag+" both auth/fences and exact branch in same lease");
 if(mode=="sentinel-lost")Need(touched.ToHashSet().SetEquals([branch,other]),tag+" 101st branch included");
 if(mode=="access")Need(readCalls==0&&authCalls==2&&scopeCalls==2,tag+" access no data");
}
clock.Now=start;
var refused=await S.RunCoreAsync(clock,_=>throw new InvalidOperationException("ambient"),(_,_)=>throw new Exception("must not call"),CancellationToken.None);Need(Code(refused)==503,"begin refusal no callback");
var unknownLease=new FakeLease();var unexpected=await S.RunCoreAsync(clock,ct=>{unknownLease.Active=true;return Task.FromResult<S.IReadLease>(unknownLease);},(complete,ct)=>Task.FromResult<IResult>(new UnexpectedResult()),CancellationToken.None);
Need(Code(unexpected)==503&&unknownLease.RolledBack&&unknownLease.Disposed,"unrecognized IResult fails closed");
var timeoutLease=new FakeLease();var timer=System.Diagnostics.Stopwatch.StartNew();
var timeout=await S.RunCoreAsync(clock,ct=>{timeoutLease.Active=true;return Task.FromResult<S.IReadLease>(timeoutLease);},async(complete,ct)=>{await Task.Delay(Timeout.InfiniteTimeSpan,ct);return Results.Ok();},CancellationToken.None);
Need(Code(timeout)==503&&timeoutLease.RolledBack&&timeoutLease.Disposed,"actual cooperative read deadline cancellation performs rollback/dispose");
Console.WriteLine("READ_DEADLINE_OBSERVED_MS "+timer.ElapsedMilliseconds);
var cleanupLease=new FakeLease{WaitCleanup=true};timer.Restart();
var cleanup=await S.RunCoreAsync(clock,ct=>{cleanupLease.Active=true;return Task.FromResult<S.IReadLease>(cleanupLease);},(complete,ct)=>{complete(start.AddMinutes(2));return Task.FromResult<IResult>(Results.Ok());},CancellationToken.None);
Need(Code(cleanup)==503&&cleanupLease.RolledBack&&cleanupLease.Disposed,"actual cooperative cleanup cancellation denies success and disposes");
Console.WriteLine("CLEANUP_DEADLINE_OBSERVED_MS "+timer.ElapsedMilliseconds);
Console.WriteLine($"TOTAL {n} compiled source-linked offline queue transaction orchestration and no-open context controls; no real SQL, transaction locks or actual provider.");
sealed class FakeClock(DateTimeOffset n):TimeProvider{public DateTimeOffset Now=n;public override DateTimeOffset GetUtcNow()=>Now;}
sealed class FakeLease:S.IReadLease{
 public bool Active,Clean=true,RolledBack,Disposed,RollbackFailure,DisposeFailure,WaitCleanup;public Action? OnRollback;
 public bool IsClean=>Active&&Clean;
 public Task RollbackAsync(CancellationToken ct){RolledBack=true;OnRollback?.Invoke();Active=false;if(RollbackFailure)throw new InvalidOperationException();return WaitCleanup?Task.Delay(Timeout.InfiniteTimeSpan,ct):Task.CompletedTask;}
 public ValueTask DisposeAsync(){Disposed=true;Active=false;if(DisposeFailure)throw new InvalidOperationException();return ValueTask.CompletedTask;}
}

sealed class UnexpectedResult:IResult{public Task ExecuteAsync(HttpContext ctx)=>throw new Exception("must not execute");}
