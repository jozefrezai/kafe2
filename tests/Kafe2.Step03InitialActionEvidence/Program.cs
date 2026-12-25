using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Transactions;
using E=Kafe2.Web.InitialOrganizationSessionActionEvidence;
using A=Kafe2.Web.InitialOrganizationSessionActionEvidence.Action;
using R=Kafe2.Infrastructure.Persistence.OrganizationPortalRole;
int n=0;void Need(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);n++;}
var dp=new EphemeralDataProtectionProvider();var foreignDp=new EphemeralDataProtectionProvider();
var now=new DateTimeOffset(2026,12,22,10,0,0,TimeSpan.Zero);var session=now.AddHours(8);var lease=now.AddHours(2);
string Token(R r,char c='A')=>(r switch{R.Manager=>"o1.m.",R.Marketer=>"o1.k.",R.Owner=>"o1.o.",_=>throw new ArgumentOutOfRangeException()})+new string(c,64);
string? Seal(R role,A action,string? token=null,DateTimeOffset? s=null,DateTimeOffset? l=null,DateTimeOffset? t=null)=>
 E.Seal(dp,token??Token(role),role,action,s??session,l??lease,t??now);
E.Permit? Verify(string? proof,R role,A action,string? token=null,DateTimeOffset? l=null,DateTimeOffset? t=null,IDataProtectionProvider? p=null)=>
 E.Permit.Verify(p??dp,proof,token??Token(role),role,action,l??lease,t??now);
Need(E.Deployment==Guid.Parse("b0b6897f-0d71-4ffe-a33f-c9f9915ab29c"),"fixed actual scope constant, no activation");
foreach(var role in Enum.GetValues<R>())
foreach(var action in Enum.GetValues<A>()){
 var evidence=Seal(role,action);
 Need(evidence is {Length:>0 and <=512} && !evidence.Contains(Token(role)),"opaque bounded synthetic role/action evidence");
 Need(OrganizationSessions.TryPortalBearerDigest(Token(role),role,out var digest)&&!evidence!.Contains(digest!),"no raw digest disclosed");
 var permit=Verify(evidence,role,action);
 Need(permit is not null&&permit.Role==role&&permit.ExpectedAction==action&&permit.ExpiresUtc==now.AddMinutes(5)&&permit.SessionExpiresUtc==session&&permit.StageLeaseExpiresUtc==lease,"exact typed role/action/deadlines");
 Need(permit!.IsFreshForCurrentSession(role,action,now.AddMinutes(4),session,lease),"same current session under transaction lock before expiry");
 Need(!permit.IsFreshForCurrentSession(role,action,now.AddMinutes(5),session,lease),"post-lock exact proof expiry denies");
 Need(!permit.IsFreshForCurrentSession(role,action,now,session.AddTicks(1),lease),"changed live session expiry denies");
 Need(!permit.IsFreshForCurrentSession(role,action,now,session,lease.AddSeconds(1)),"changed stage lease denies");
 Need(!permit.IsFreshForCurrentSession(role,action,now.AddTicks(-1),session,lease),"clock before issued denies");
 Need(Verify(evidence,role,action,Token(role,'B')) is null,"same-role replacement cookie (new account or new session) cannot use old proof");
 Need(Verify(evidence,role,action,new string('A',64)) is null,"legacy raw cookie denied");
 Need(Verify(evidence,role,action,Token(role).ToLowerInvariant()) is null,"noncanonical typed bearer denied");
 foreach(var other in Enum.GetValues<R>().Where(x=>x!=role)){
  Need(Verify(evidence,other,action,Token(other)) is null,"cross-role relabelled suffix cannot use old proof");
  Need(!permit.IsFreshForCurrentSession(other,action,now,session,lease),"wrong permit role denies");
 }
 foreach(var other in Enum.GetValues<A>().Where(x=>x!=action)){
  Need(Verify(evidence,role,other) is null,"cross-action proof denied");
  Need(!permit.IsFreshForCurrentSession(role,other,now,session,lease),"wrong permit action denies");
 }
 Need(Verify(evidence,role,action,t:now.AddMinutes(5)) is null,"exact wall-clock expiry refused");
 Need(Verify(evidence,role,action,t:now.AddTicks(-1)) is null,"future issued refused");
 Need(Verify(evidence,role,action,l:lease.AddMinutes(1)) is null,"new lease same cookie refused");
 Need(Verify(evidence,role,action,p:foreignDp) is null,"other protected key ring refused");
 var damaged=WebEncoders.Base64UrlDecode(evidence!);damaged[^1]^=1;
 Need(Verify(WebEncoders.Base64UrlEncode(damaged),role,action) is null,"tampered cipher refused");
 Need(Verify(evidence+"=",role,action) is null&&Verify(evidence+" ",role,action) is null,"noncanonical base64url refused");
 Need(Verify(evidence,role,action,token:"") is null,"absent/empty request cookie cannot revoke");
}
var shortened=Seal(R.Manager,A.RevokeOthers,s:now.AddSeconds(30));
Need(Verify(shortened,R.Manager,A.RevokeOthers)?.ExpiresUtc==now.AddSeconds(30),"evidence clipped to actual session expiry");
Need(Verify(shortened,R.Manager,A.RevokeOthers,t:now.AddSeconds(30)) is null,"expired session proof denied");
var shortLease=Seal(R.Manager,A.Signout,l:now.AddSeconds(20));
Need(Verify(shortLease,R.Manager,A.Signout,l:now.AddSeconds(20))?.ExpiresUtc==now.AddSeconds(20),"evidence clipped to stage lease");
Need(Verify(shortLease,R.Manager,A.Signout,l:now.AddSeconds(20),t:now.AddSeconds(20)) is null,"expired stage lease denied");
foreach(var bad in new string?[]{null,"","x","A=",new string('A',513),new string('A',64),"o1.k."+new string('A',64)})
 Need(E.Seal(dp,bad,R.Manager,A.Signout,session,lease,now) is null&&E.Permit.Verify(dp,bad,bad,R.Manager,A.Signout,lease,now) is null,"invalid source evidence/cookie before lookup");
Need(Seal(R.Manager,A.Signout,s:now) is null&&Seal(R.Manager,A.Signout,l:now) is null,"expired source proof not minted");
Need(Seal(R.Manager,A.Signout,t:now.ToOffset(TimeSpan.FromHours(1))) is null,"non-UTC observation refused");
Need(E.Seal(dp,Token(R.Manager),(R)99,A.Signout,session,lease,now) is null&&E.Seal(dp,Token(R.Manager),R.Manager,(A)99,session,lease,now) is null,"undefined role/action refused");
var valid=Seal(R.Manager,A.Signout)!;
var protector=dp.CreateProtector("KAFE2","initial-organization-session-action","v1",E.Deployment.ToString("N"),"1","1");
var raw=protector.Unprotect(WebEncoders.Base64UrlDecode(valid));
Need(raw.Length==83,"fixed binary envelope length");
string Alter(Action<byte[]> mutation){
 var copy=(byte[])raw.Clone();try{mutation(copy);return WebEncoders.Base64UrlEncode(protector.Protect(copy));}finally{CryptographicOperations.ZeroMemory(copy);}
}
Need(Verify(Alter(a=>a[0]=2),R.Manager,A.Signout) is null,"authenticated wrong envelope version refused");
Need(Verify(Alter(a=>a[1]=2),R.Manager,A.Signout) is null,"authenticated mismatched payload role refused");
Need(Verify(Alter(a=>a[2]=2),R.Manager,A.Signout) is null,"authenticated mismatched payload action refused");
Need(Verify(Alter(a=>a[3]^=1),R.Manager,A.Signout) is null,"authenticated wrong deployment refused");
Need(Verify(Alter(a=>a[19]^=1),R.Manager,A.Signout) is null,"authenticated wrong bearer digest refused");
Need(Verify(Alter(a=>BinaryPrimitives.WriteInt64BigEndian(a.AsSpan(59,8),now.AddMinutes(6).UtcDateTime.Ticks)),R.Manager,A.Signout) is null,"authenticated overlong lifetime refused");
Need(Verify(Alter(a=>BinaryPrimitives.WriteInt64BigEndian(a.AsSpan(67,8),now.AddSeconds(1).UtcDateTime.Ticks)),R.Manager,A.Signout) is null,"authenticated expiry beyond session refused");
Need(Verify(Alter(a=>BinaryPrimitives.WriteInt64BigEndian(a.AsSpan(75,8),now.AddSeconds(1).UtcDateTime.Ticks)),R.Manager,A.Signout) is null,"authenticated expiry beyond lease refused");
Need(Verify(WebEncoders.Base64UrlEncode(protector.Protect(raw.Concat(new byte[]{0}).ToArray())),R.Manager,A.Signout) is null,"authenticated extra payload byte refused");
CryptographicOperations.ZeroMemory(raw);
var wrongDeployment=dp.CreateProtector("KAFE2","initial-organization-session-action","v1",Guid.NewGuid().ToString("N"),"1","1");
Need(Verify(WebEncoders.Base64UrlEncode(wrongDeployment.Protect(new byte[83])),R.Manager,A.Signout) is null,"cross deployment cryptographic purpose refused");

Console.WriteLine($"PROOF {n} prior pure cryptographic controls rechecked");
var proofCount=n;
using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
var clock=new FakeClock(now);
string Body(string x)=>"{\"actionEvidence\":\""+x+"\"}";
DefaultHttpContext Context(string body,string media="application/json",string query="",long? length=null,Stream? stream=null)
{
 var c=new DefaultHttpContext{RequestServices=services};
 c.Request.Scheme="https";c.Request.Method="POST";c.Request.ContentType=media;
 c.Request.QueryString=new QueryString(query);c.Request.Body=stream??new MemoryStream(Encoding.UTF8.GetBytes(body));
 c.Request.ContentLength=length;c.Response.Body=new MemoryStream();return c;
}
async Task<(int Status,string? Cookie,string Text,int Calls)> Dispatch(R role,A action,string? token,string body,int? mockChanged,
 string media="application/json",string query="",long? length=null,TimeProvider? when=null,DateTimeOffset? actualLease=null,Stream? stream=null)
{
 var c=Context(body,media,query,length,stream);int calls=0;
 var result=await E.ExecuteAsync(c,dp,token,role,action,actualLease??lease,when??clock,
 (permit,ct)=>{
  calls++;
  if(!permit.IsFreshForCurrentSession(role,action,(when??clock).GetUtcNow(),session,actualLease??lease))throw new Exception("wrong permit in callback");
  return Task.FromResult(mockChanged);
 },
 action==A.Signout?()=>c.Response.Cookies.Delete("__Host-fixture-"+role,new CookieOptions{Path="/",Secure=true,HttpOnly=true,SameSite=SameSiteMode.Strict}):null,
 CancellationToken.None);
 await result.ExecuteAsync(c);
 var text=Encoding.UTF8.GetString(((MemoryStream)c.Response.Body).ToArray());
 return(c.Response.StatusCode,c.Response.Headers.SetCookie.SingleOrDefault(),text,calls);
}
foreach(var role in Enum.GetValues<R>())
foreach(var action in Enum.GetValues<A>())
{
 var evidence=Seal(role,action)!;var body=Body(evidence);
 var good=await Dispatch(role,action,Token(role),body,action==A.Signout?1:2);
 Need(good.Calls==1&&good.Status==(action==A.Signout?204:200),"exact HTTP helper same captured token and action invokes once");
 Need(action==A.Signout?good.Cookie is not null&&good.Cookie.Contains("__Host-fixture-"+role,StringComparison.Ordinal)&&good.Cookie.Contains("httponly",StringComparison.OrdinalIgnoreCase)&&good.Cookie.Contains("secure",StringComparison.OrdinalIgnoreCase)
     :good.Cookie is null&&good.Text=="{\"revoked\":2}","matching success exact status/body/cookie");
 var mismatch=await Dispatch(role,action,Token(role,'B'),body,1);
 Need(mismatch.Status==409&&mismatch.Calls==0&&mismatch.Cookie is null,"stale tab replacing same-role cookie cannot invoke mutation/delete");
 var rawDenied=await Dispatch(role,action,new string('A',64),body,1,stream:new NoReadStream());
 Need(rawDenied.Status==409&&rawDenied.Calls==0&&rawDenied.Cookie is null,"raw/wrong preguard no body read/no dispatch");
 var wrong=await Dispatch(role,action,Token(Enum.GetValues<R>().First(x=>x!=role)),body,1,stream:new NoReadStream());
 Need(wrong.Status==409&&wrong.Calls==0&&wrong.Cookie is null,"wrong role preguard no body read/no dispatch");
 var alternate=action==A.Signout?A.RevokeOthers:A.Signout;
 var cross=await Dispatch(role,alternate,Token(role),body,1);
 Need(cross.Status==409&&cross.Calls==0&&cross.Cookie is null,"cross-action HTTP mismatch");
 foreach(var bad in new []{"{}","",body[..^1]+",\"extra\":1}",body[..^1]+",\"actionEvidence\":\""+evidence+"\"}",
      "{\"\\u0061ctionEvidence\":\""+evidence+"\"}", "{\"actionEvidence\":\"\\u0041"+evidence+"\"}",
      "{\"actionEvidence\":null}","{\"actionEvidence\":1}",body+" {}",new string(' ',1025)+body,
      Body(evidence+"="),Body(new string('A',513))})
 {
    var denied=await Dispatch(role,action,Token(role),bad,1);
    Need(denied.Status==409&&denied.Calls==0&&denied.Cookie is null,"strict malformed body no mutation/no cookie");
 }
 foreach(var media in new[]{"text/plain","application/json; bogus","application/json; charset=utf-16","application/json; charset=utf-8; charset=utf-8","application/json; other=x"}){
  var wrongMedia=await Dispatch(role,action,Token(role),body,1,media:media);
  Need(wrongMedia.Status==409&&wrongMedia.Calls==0&&wrongMedia.Cookie is null,"wrong/malformed media no mutation");
 }
 var validUtf8=await Dispatch(role,action,Token(role),body,action==A.Signout?1:2,media:"application/json; charset=utf-8");
 Need(validUtf8.Calls==1&&validUtf8.Status==(action==A.Signout?204:200),"explicit UTF8 media accepted");
 var encoded=Context(body);encoded.Request.Headers["Content-Encoding"]="gzip";
 Need(await E.ReadRequestAsync(encoded.Request,CancellationToken.None) is null,"unexpected content encoding refused");
 var query=await Dispatch(role,action,Token(role),body,1,query:"?x=1");
 Need(query.Status==409&&query.Calls==0&&query.Cookie is null,"query refused without mutation");
 var tooLarge=await Dispatch(role,action,Token(role),body,1,length:1025,stream:new NoReadStream());
 Need(tooLarge.Status==409&&tooLarge.Calls==0&&tooLarge.Cookie is null,"declared oversize refused before read");
 var expired=await Dispatch(role,action,Token(role),body,1,when:new FakeClock(now.AddMinutes(5)));
 Need(expired.Status==409&&expired.Calls==0&&expired.Cookie is null,"proof exact expiry no mutation/delete");
 var leaseChanged=await Dispatch(role,action,Token(role),body,1,actualLease:lease.AddMinutes(1));
 Need(leaseChanged.Status==409&&leaseChanged.Calls==0&&leaseChanged.Cookie is null,"lease changed no mutation/delete");
 var rejected=await Dispatch(role,action,Token(role),body,null);
 Need(rejected.Status==409&&rejected.Calls==1&&rejected.Cookie is null,"trusted mutation conflict is generic no cookie deletion");
 var replay=await Dispatch(role,action,Token(role),body,0);
 Need(replay.Calls==1&&replay.Status==(action==A.Signout?204:200)&&(action==A.Signout?replay.Cookie is not null:replay.Text=="{\"revoked\":0}"),"valid exact idempotent zero result compatible");
}
Need(E.ParseRequest(new byte[]{0xff,0xfe}) is null,"invalid UTF8 request refused");
Need(E.ParseRequest(" { \"actionEvidence\" : \"abc_def-123\" } "u8)=="abc_def-123","JSON whitespace accepted, canonical opaque value retained");
var noCallback=Context(Body(valid));
var wrongContract=await E.ExecuteAsync(noCallback,dp,Token(R.Manager),R.Manager,A.Signout,lease,clock,
 (_,_)=>throw new Exception("must not dispatch without signout deletion callback"),null,CancellationToken.None);
Need((wrongContract as IStatusCodeHttpResult)?.StatusCode==409,"invalid action callback contract refused");
var nullDb=new OrganizationSessions(null!,clock,dp,null!);
foreach(var role in Enum.GetValues<R>())
{
 foreach(var token in new string?[]{null,"",new string('A',64),Token(Enum.GetValues<R>().First(x=>x!=role))})
 {
  Need(await nullDb.RevokeForInitialPortalAsync(token,role,now,now.AddMinutes(5),session,lease) is null,"actual Infra wrong/raw token before context/signout");
  Need(await nullDb.RevokeOthersForInitialPortalAsync(token,role,now,now.AddMinutes(5),session,lease) is null,"actual Infra wrong/raw token before context/revoke");
 }
 foreach(var win in new[]{(now,now,session,lease),(now.AddMinutes(1),now.AddMinutes(2),session,lease),
   (now,now.AddMinutes(6),session,lease),(now,now.AddMinutes(5),now.AddMinutes(1),lease),
   (now,now.AddMinutes(5),session,now.AddMinutes(1)),(now.ToOffset(TimeSpan.FromHours(1)),now.AddMinutes(5),session,lease)})
 {
  Need(await nullDb.RevokeForInitialPortalAsync(Token(role),role,win.Item1,win.Item2,win.Item3,win.Item4) is null,"actual Infra invalid window signout before context");
  Need(await nullDb.RevokeOthersForInitialPortalAsync(Token(role),role,win.Item1,win.Item2,win.Item3,win.Item4) is null,"actual Infra invalid window revoke before context");
 }
 using(var ambient=new TransactionScope(TransactionScopeAsyncFlowOption.Enabled)){
  Need(await nullDb.RevokeForInitialPortalAsync(Token(role),role,now,now.AddMinutes(5),session,lease) is null,"ambient transaction signout refused before context");
  Need(await nullDb.RevokeOthersForInitialPortalAsync(Token(role),role,now,now.AddMinutes(5),session,lease) is null,"ambient transaction revoke refused before context");
 }
}
Console.WriteLine($"TOTAL {n} synthetic controls, prior proof {proofCount}, actual shared HTTP helper/compiled Infra preguards; no SQL, live auth, provider, credentials or activation");
sealed class FakeClock(DateTimeOffset now):TimeProvider{public override DateTimeOffset GetUtcNow()=>now;}
sealed class NoReadStream:MemoryStream{
 public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken=default)=>throw new Exception("unexpected body read");
 public override int Read(byte[] buffer,int offset,int count)=>throw new Exception("unexpected body read");
}
