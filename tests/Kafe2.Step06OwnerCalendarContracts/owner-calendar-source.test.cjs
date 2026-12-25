'use strict';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),test=require('node:test');
const read=p=>fs.readFileSync(path.resolve(__dirname,'../../',p),'utf8');
const r=read('src/Kafe2.Infrastructure/Persistence/OwnerReservationCalendarReader.cs');
const w=read('src/Kafe2.Web/Ui13OwnerReservationCalendar.cs');
const p=read('src/Kafe2.Web/Ui13OrganizationPortal.cs');
test('new owner route and flag independently gated away from acceptance and initial stage',()=>{
 assert.match(p,/if \(!acceptance && !initialOrganizationOnly && services\.IsService\(typeof\(TimeProvider\)\)\) Ui13OwnerReservationCalendar\.Map\(area,cookie\);/);
 assert.match(p,/if \(ready && !acceptance && !initialOrganizationOnly && role == OrganizationPortalRole\.Owner && services\.IsService\(typeof\(TimeProvider\)\)\)\s*html = html\.Replace[^;]+data-owner-reservation-calendar/);
 assert.doesNotMatch(read('src/Kafe2.Web/StageInitialOrganizationActivation.cs'),/reservation-calendar/i);
});
test('immutable today authority helpers reused, no data/writes or grant broadening',()=>{
 for(const name of ['Scope','Candidates','First','EvidenceInput','VerifyAsync','Finish','Maximum','Today'])
  assert.ok(r.includes('OwnerTodayReservationsReader.'+name),name);
 assert.match(r,/InitialCheckoutEvidence\.IsConfirmedAsync/);
 assert.doesNotMatch(r,/SaveChanges|ExecuteUpdate|ExecuteDelete|Capacity\.Edit|\.AddAsync\(|\.Remove\(/);
 assert.match(r,/scope\.SingleOrDefaultAsync\(ct\),StringComparison\.Ordinal/);
 assert.match(r,/GetWindow\(view,anchor,clock\.GetUtcNow\(\),zone\)!=window/);
});
test('strict GET query and secure origin, actor, session recheck',()=>{
 assert.match(w,/area\.MapGet\("\/branches\/\{branchId:guid\}\/reservation-calendar"/);
 for(const evidence of ['private, no-store','HttpMethods.IsGet','http.Request.IsHttps','origin.Count!=1','OrganizationPortalRole.Owner','query.Count!=2','query.Keys.All(k=>k is "view" or "date")','view.Count!=1','date.Count!=1','current.UserId!=actor.UserId','current.ExpiresUtc!=actor.ExpiresUtc','current.ExpiresUtc<=clock.GetUtcNow()'])assert.ok(w.includes(evidence),evidence);
 assert.equal((w.match(/await authenticate\(token,ct\)/g)||[]).length,2);
 assert.doesNotMatch(w,/MapPost|MapPut|MapDelete|MapPatch/);
});
test('period explicitly clipped, gap and overlap checked on every readable boundary',()=>{
 for(const proof of ['today.AddDays(32)','anchor<today||anchor>=horizon','new PersianCalendar()','((int)anchor.DayOfWeek+1)%7','from<today?today:from','until>horizon?horizon:until','zone.IsAmbiguousTime(local)||zone.IsInvalidTime(local)','utc<=last','date==period.ReadableUntil'])assert.ok(r.includes(proof),proof);
});
