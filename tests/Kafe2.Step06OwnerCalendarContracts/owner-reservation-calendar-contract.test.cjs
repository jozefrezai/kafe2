'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const root=path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot');
const src=fs.readFileSync(path.join(root,'ui13-owner-reservation-calendar.js'),'utf8'),ops=fs.readFileSync(path.join(root,'ui13-owner-operations.js'),'utf8');
const script=new vm.Script(src.replace('export function makeOwnerReservationCalendar','function makeOwnerReservationCalendar')+'\nglobalThis.mount=makeOwnerReservationCalendar;globalThis.period=expectedPeriod;globalThis.today=validateToday;globalThis.calendar=validateCalendar;');
const B='11111111-1111-4111-8111-111111111111',R='22222222-2222-4222-8222-222222222222',R2='33333333-3333-4333-8333-333333333333';
const API='/ui13/organization/owner',endpoint=API+'/branches/'+B;
const row={id:R,currentSeatLabel:null,party:2,startsUtc:'2026-12-24T12:00:00Z',visitEndsUtc:'2026-12-24T13:00:00Z',state:'confirmed'};
const row2={...row,id:R2,currentSeatLabel:'<b>میز</b>',startsUtc:'2026-12-25T20:15:00Z',visitEndsUtc:'2026-12-25T21:00:00Z',state:'arrived'};
const session={lastSuccessfulLoginUtc:'2026-12-24T00:00:00Z',sessions:[{isCurrent:true,issuedUtc:'2026-12-24T00:00:00Z',expiresUtc:'2026-12-24T08:00:00Z'}]};
const shifted={...session,lastSuccessfulLoginUtc:'2026-12-24T00:00:01Z'};
const midnight=d=>new Date(Date.parse(d+'T00:00:00Z')-3.5*3600000).toISOString();
const today=(items=[])=>({branchId:B,localDay:'2026-12-24',timeZone:'Asia/Tehran',fromUtc:midnight('2026-12-24'),untilUtc:midnight('2026-12-25'),items,truncated:false});
function report(view='week',anchor='2026-12-24',from='2026-12-19',until='2026-12-26',readStart='2026-12-24',readEnd='2026-12-26',items=[row,row2],truncated=false){
 return {branchId:B,view,anchorLocalDate:anchor,todayLocalDate:'2026-12-24',timeZone:'Asia/Tehran',requestedFromLocal:from,requestedUntilLocal:until,readableFromLocal:readStart,readableUntilLocal:readEnd,fromUtc:midnight(readStart),untilUtc:midnight(readEnd),items,truncated};
}
const tick=()=>new Promise(r=>setImmediate(r));
function fixture(flag='true'){
 class El{
  constructor(tag){this.tag=tag;this.children=[];this.hidden=false;this.disabled=false;this._text='';this.open=false;this.isConnected=true;this.dataset={};this.events=new Map();this.attrs=new Map();this.style={};this.value='';}
  set textContent(t){this._text=t;this.children=[];}get textContent(){return this._text+this.children.map(c=>typeof c==='string'?c:c.textContent).join('');}
  append(...items){this.children.push(...items);}replaceChildren(...items){this.children=items;}setAttribute(k,v){this.attrs.set(k,v);}
  removeAttribute(k){this.attrs.delete(k);}addEventListener(k,v){this.events.set(k,v);}removeEventListener(k,v){if(this.events.get(k)===v)this.events.delete(k);}
  *walk(){yield this;for(const c of this.children)if(c instanceof El)yield* c.walk();}
 }
 const account=new El('div'),logout=new El('button'),revoke=new El('button'),info=new El('div');
 info.textContent='Synthetic branch';
 const docEvents=new Map(),winEvents=new Map(),pending=[],requests=[],observers=[];
 const document={hidden:false,body:{dataset:{role:'owner',ownerReservationCalendar:flag}},createElement:t=>new El(t),getElementById:key=>({'portal-account':account,'portal-logout':logout,'portal-revoke':revoke}[key]??null),
  addEventListener:(k,v)=>docEvents.set(k,v),removeEventListener:(k,v)=>{if(docEvents.get(k)===v)docEvents.delete(k);}};
 const window={addEventListener:(k,v)=>winEvents.set(k,v),removeEventListener:(k,v)=>{if(winEvents.get(k)===v)winEvents.delete(k);}};
 class Observer{constructor(fn){this.fn=fn;observers.push(this)}observe(){}disconnect(){this.disconnected=true;}}
 const ctx=vm.createContext({document,window,MutationObserver:Observer,URLSearchParams,AbortController,fetch:(url,opts)=>{requests.push({url,opts});return new Promise(resolve=>pending.push(resolve));}});
 script.runInContext(ctx);const {details,dispose}=ctx.mount(info,B);
 details.open=true;
 const load=details.children.find(n=>n.tag==='button'),date=[...details.walk()].find(n=>n.tag==='select'),status=details.children.find(n=>n.attrs.get('role')==='status'),days=details.children.find(n=>n.tag==='ol'),mode=details.children.find(n=>n.attrs.get('role')==='group'),periodText=details.children.at(-2);
 function click(){load.events.get('click')();}
 function changeView(i){mode.children[i].events.get('click')();}
 function changeDate(d){date.value=d;date.events.get('change')();}
 const reply=async(status,value,redirected=false)=>{assert.ok(pending.length);pending.shift()({status,redirected,json:async()=>value});await tick();};
 const url=(view='week',anchor='2026-12-24')=>endpoint+'/reservation-calendar?view='+view+'&date='+anchor;
 async function first(value=report(),day=today(),after=session){click();assert.equal(requests.at(-1).url,API+'/sessions');await reply(200,session);assert.equal(requests.at(-1).url,endpoint+'/today-reservations');await reply(200,day);assert.equal(requests.at(-1).url,url(value.view,value.anchorLocalDate));await reply(200,value);assert.equal(requests.at(-1).url,API+'/sessions');await reply(200,after);}
 async function next(value=report(),after=session){click();assert.equal(requests.at(-1).url,API+'/sessions');await reply(200,session);assert.equal(requests.at(-1).url,url(value.view,value.anchorLocalDate));await reply(200,value);if(pending.length)await reply(200,after);}
 return{ctx,document,account,info,logout,revoke,details,dispose,load,date,status,days,mode,periodText,requests,pending,click,changeView,changeDate,reply,first,next,docEvents,winEvents,observers,url};
}
test('normal explicit owner flag fences lazy UI mount and rechecks after import, existing today separate',()=>{
 assert.match(ops,/if\(document\.body\.dataset\.role==="owner"&&document\.body\.dataset\.ownerReservationCalendar==="true"\)\s*void import\("\/ui13-owner-reservation-calendar\.js"\)/);
 assert.match(ops,/panel\.isConnected&&info\.textContent===branchText&&document\.body\.dataset\.role==="owner"&&document\.body\.dataset\.ownerReservationCalendar==="true"/);
 assert.match(ops,/today\?\.dispose\(\); calendar\?\.dispose\(\)/);
 assert.match(ops,/import\("\/ui13-owner-today-reservations\.js"\)/);assert.doesNotMatch(src,/localStorage|sessionStorage/);
 const f=fixture(undefined);assert.equal(f.requests.length,0);f.document.body.dataset.ownerReservationCalendar=undefined;f.click();assert.equal(f.requests.length,0);
 f.document.body.dataset.ownerReservationCalendar='true';f.document.body.dataset.role='manager';f.click();assert.equal(f.requests.length,0);
});
test('explicit first read only: before, validated today, week GET, after; no rows or date authority before matching after',async()=>{
 const f=fixture();assert.equal(f.requests.length,0);assert.equal(f.date.disabled,true);assert.equal(f.date.children.length,0);
 f.click();await f.reply(200,session);await f.reply(200,today());assert.equal(f.requests.at(-1).url,f.url());
 await f.reply(200,report());assert.equal(f.days.children.length,0);assert.equal(f.date.children.length,0);
 await f.reply(200,session);assert.equal(f.days.children.length,7);assert.equal(f.date.children.length,32);assert.equal(f.date.children[0].value,'2026-12-24');assert.equal(f.date.children.at(-1).value,'2027-01-24');
 assert.doesNotMatch(f.date.children[0].textContent,/2026|2027/);assert.match(f.date.children[0].textContent,/۱۴۰۵/);
 assert.equal(f.requests.length,4);for(const r of f.requests){assert.equal(r.opts.method,'GET');assert.equal(r.opts.cache,'no-store');assert.equal(r.opts.credentials,'same-origin');assert.equal(r.opts.redirect,'error');}
});
test('Saturday-Friday week clips prior dates, never free; exact row start day and cross-midnight end',async()=>{
 const f=fixture();await f.first();assert.deepEqual(f.days.children.map(x=>x.dataset.calendarDay),['outside','outside','outside','outside','outside','readable','readable']);
 assert.equal(f.days.children.filter(x=>x.textContent.includes('خارج از بازهٔ قابل نمایش')).length,5);
 assert.match(f.days.children[5].textContent,new RegExp(R));assert.match(f.days.children[6].textContent,new RegExp(R2));
 assert.match(f.days.children[6].textContent,/<b>میز<\/b>/);assert.match(f.days.children[6].textContent,/حضور ثبت شد/);
 const times=[...f.days.children[6].walk()].filter(n=>n.tag==='time');assert.equal(times[0].dateTime,row2.startsUtc);assert.equal(times[1].dateTime,row2.visitEndsUtc);
 assert.notEqual(times[0].textContent.split(',')[0],times[1].textContent.split(',')[0]);
});
test('switch view clears old rows synchronously, no network until explicit load; Persian month actual boundaries',async()=>{
 const f=fixture();await f.first();f.changeView(2);assert.equal(f.days.children.length,0);assert.equal(f.requests.length,4);assert.equal(f.mode.children[2].attrs.get('aria-pressed'),'true');
 const month=report('month','2026-12-24','2026-12-22','2027-01-21','2026-12-24','2027-01-21',[row,row2]);
 await f.next(month);assert.equal(f.days.children.length,30);assert.equal(f.days.children.filter(x=>x.dataset.calendarDay==='outside').length,2);assert.equal(f.requests.length,7);assert.match(f.periodText.textContent,/بازهٔ قابل خواندن/);
});
test('last allowable anchor in week/month clips future days explicitly',async()=>{
 const f=fixture();await f.first();f.changeView(2);f.changeDate('2027-01-24');assert.equal(f.days.children.length,0);assert.equal(f.requests.length,4);
 const month=report('month','2027-01-24','2027-01-21','2027-02-20','2027-01-21','2027-01-25',[]);
 await f.next(month);assert.equal(f.days.children.length,30);assert.equal(f.days.children.filter(x=>x.dataset.calendarDay==='outside').length,26);assert.equal(f.days.children.filter(x=>x.textContent.includes('رزرو قطعی قابل نمایش')).length,4);
});
test('truncated can return zero rows; no complete empty claim for any readable day',async()=>{
 const f=fixture();await f.first(report('week','2026-12-24','2026-12-19','2026-12-26','2026-12-24','2026-12-26',[],true));
 assert.match(f.status.textContent,/کامل نیست/);assert.equal(f.days.children.filter(x=>x.textContent.includes('کامل بررسی نشده')).length,2);assert.doesNotMatch(f.days.textContent,/رزرو قطعی قابل نمایش/);
});
test('day view anchored by explicit Persian-labelled selected nominal date, no browser clock use',async()=>{
 const f=fixture();await f.first();f.changeView(0);f.changeDate('2026-12-25');
 await f.next(report('day','2026-12-25','2026-12-25','2026-12-26','2026-12-25','2026-12-26',[row2]));assert.equal(f.days.children.length,1);assert.match(f.days.textContent,new RegExp(R2));assert.doesNotMatch(src,/Date\.now\(|new Date\(\)/);
});
test('forged date out of the allowed 32 selection range causes no GET',async()=>{
 const f=fixture();await f.first();f.changeDate('2027-01-25');f.click();assert.equal(f.requests.length,4);assert.equal(f.days.children.length,0);assert.match(f.status.textContent,/تاریخ معتبر/);
});
test('wrong or malformed calendar window, zone, view/date, bound midnight, duplicate ID, row scope and extra private field reject',()=>{
 const f=fixture(),scope=f.ctx.today(today(),B),good=report();
 assert.ok(scope);assert.ok(f.ctx.calendar(good,B,'week','2026-12-24',scope));
 for(const patch of [{branchId:R},{view:'month'},{anchorLocalDate:'2026-12-23'},{todayLocalDate:'2026-12-25'},{timeZone:'UTC'},{requestedFromLocal:'2026-12-20'},{requestedUntilLocal:'2026-12-27'},{readableFromLocal:'2026-12-23'},{readableUntilLocal:'2026-12-27'},{fromUtc:'2026-12-23T20:00:00Z'},{fromUtc:'2026-12-23T20:30:00.0000001Z'},{untilUtc:'2026-12-25T21:00:00Z'},{items:[row,row]},{items:[{...row,state:'pending'}]},{items:[{...row,customerPhone:'PRIVATE-SYNTHETIC'}]},{items:[{...row,startsUtc:'2026-12-25T20:30:00Z',visitEndsUtc:'2026-12-25T21:30:00Z'}]},{items:[row2,row]},{items:[{...row,party:101}]},{items:[{...row,currentSeatLabel:'bad\u202e'}]},{items:Array(26).fill(row)},{truncated:1}])assert.equal(f.ctx.calendar({...good,...patch},B,'week','2026-12-24',scope),null,JSON.stringify(patch));
});
test('invalid today snapshot aborts before new route; no calendar read or display',async()=>{
 const f=fixture();f.click();await f.reply(200,session);await f.reply(200,{...today(),localDay:'2026-12-25'});
 assert.equal(f.requests.length,2);assert.equal(f.days.children.length,0);assert.equal(f.date.children.length,0);assert.match(f.status.textContent,/دریافت تقویم رزروها ممکن نشد/);
});
test('malformed calendar after successful read synchronously clears previous rows then drops authority',async()=>{
 const f=fixture();await f.first();f.click();assert.equal(f.days.children.length,0);await f.reply(200,session);await f.reply(200,{...report(),items:[{...row,customerPhone:'PRIVATE-SYNTHETIC'}]});
 assert.equal(f.days.children.length,0);assert.equal(f.date.children.length,0);assert.equal(f.date.disabled,true);assert.doesNotMatch(f.details.textContent,/PRIVATE-SYNTHETIC/);assert.match(f.status.textContent,/دریافت تقویم رزروها ممکن نشد/);
});
test('503 after valid read means unavailable, clears prior rows and dates, not empty or complete',async()=>{
 const f=fixture();await f.first();f.click();await f.reply(200,session);await f.reply(503);assert.equal(f.days.children.length,0);assert.equal(f.date.children.length,0);assert.match(f.status.textContent,/در دسترس نیست/);assert.doesNotMatch(f.status.textContent,/گزارش نشده|کامل/);assert.equal(f.load.disabled,false);
});
test('401 403 404 block access and clear rows and dates',async()=>{
 for(const status of [401,403,404]){const f=fixture();await f.first();f.click();await f.reply(200,session);await f.reply(status);assert.equal(f.days.children.length,0);assert.equal(f.date.children.length,0);assert.equal(f.load.disabled,true);assert.match(f.status.textContent,/دسترسی/);}
});
test('calendar current session must match before and after and previously held authority',async()=>{
 const f=fixture();await f.first(report(),today(),shifted);assert.equal(f.days.children.length,0);assert.equal(f.date.children.length,0);assert.equal(f.load.disabled,true);
 const g=fixture();await g.first();g.click();await g.reply(200,shifted);assert.equal(g.requests.length,5);assert.equal(g.days.children.length,0);assert.equal(g.load.disabled,true);
});
test('view switch invalidates in-flight response and does not paint stale view',async()=>{
 const f=fixture();await f.first();f.click();await f.reply(200,session);const signal=f.requests.at(-1).opts.signal;f.changeView(2);assert.equal(signal.aborted,true);await f.reply(200,report());assert.equal(f.days.children.length,0);assert.equal(f.requests.length,6);
});
test('visibility invalidates before completion and clears authority',async()=>{
 const f=fixture();await f.first();f.click();await f.reply(200,session);f.document.hidden=true;f.docEvents.get('visibilitychange')();assert.equal(f.requests.at(-1).opts.signal.aborted,true);await f.reply(200,report());assert.equal(f.days.children.length,0);assert.equal(f.date.children.length,0);
});
test('logout and revoke capture block old data, role/account/branch observer invalidates display',async()=>{
 for(const invalidate of [f=>f.logout.events.get('click')(),f=>f.revoke.events.get('click')(),f=>{f.document.body.dataset.role='manager';f.observers[0].fn()},f=>{f.account.hidden=true;f.observers[0].fn()},f=>{f.info.textContent='other branch';f.observers[0].fn()},f=>{f.document.body.dataset.ownerReservationCalendar='false';f.observers[0].fn()}]){
  const f=fixture();await f.first();invalidate(f);assert.equal(f.days.children.length,0);assert.equal(f.date.children.length,0);assert.equal(f.load.disabled,true);f.click();assert.equal(f.requests.length,4);
 }
});
test('closing, pagehide and dispose clear old rows and authoritative dates',async()=>{
 for(const invalidate of [f=>{f.details.open=false;f.details.events.get('toggle')()},f=>f.winEvents.get('pagehide')(),f=>f.dispose()]){
  const f=fixture();await f.first();invalidate(f);assert.equal(f.days.children.length,0);assert.equal(f.date.children.length,0);
 }
});
