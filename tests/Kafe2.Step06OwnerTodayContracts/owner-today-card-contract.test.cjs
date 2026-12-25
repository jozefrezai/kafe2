'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const root=path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot');
const src=fs.readFileSync(path.join(root,'ui13-owner-today-reservations.js'),'utf8'),css=fs.readFileSync(path.join(root,'ops-panels.css'),'utf8');
const script=new vm.Script(src.replace('export function makeOwnerTodayReservations','function makeOwnerTodayReservations')+'\nglobalThis.mount=makeOwnerTodayReservations;');
const B='11111111-1111-4111-8111-111111111111',R='22222222-2222-4222-8222-222222222222',R2='33333333-3333-4333-8333-333333333333';
const api='/ui13/organization/owner',eps=[api+'/sessions',api+'/branches/'+B+'/today-reservations',api+'/sessions'];
const row={id:R,currentSeatLabel:null,party:2,startsUtc:'2026-12-24T12:00:00Z',visitEndsUtc:'2026-12-24T13:00:00Z',state:'confirmed'};
const row2={...row,id:R2,currentSeatLabel:'<b>میز</b>',startsUtc:'2026-12-24T20:15:00Z',visitEndsUtc:'2026-12-24T21:00:00Z',state:'arrived'};
const report=(items=[row,row2],truncated=true)=>({branchId:B,localDay:'2026-12-24',timeZone:'Asia/Tehran',fromUtc:'2026-12-23T20:30:00Z',untilUtc:'2026-12-24T20:30:00Z',items,truncated});
const session={lastSuccessfulLoginUtc:'2026-12-24T00:00:00Z',sessions:[{isCurrent:true,issuedUtc:'2026-12-24T00:00:00Z',expiresUtc:'2026-12-24T08:00:00Z'}]};
const tick=()=>new Promise(r=>setImmediate(r));
function fixture(){
 class El{
  constructor(tag){this.tag=tag;this.children=[];this.hidden=false;this.disabled=false;this._text='';this.open=false;this.isConnected=true;this.dataset={};this.events=new Map();this.attrs=new Map();}
  set textContent(t){this._text=t;this.children=[];}get textContent(){return this._text+this.children.map(c=>typeof c==='string'?c:c.textContent).join('');}
  append(...items){this.children.push(...items);}replaceChildren(...items){this.children=items;}
  setAttribute(k,v){this.attrs.set(k,v);}addEventListener(k,v){this.events.set(k,v);}removeEventListener(k,v){if(this.events.get(k)===v)this.events.delete(k);}
  *walk(){yield this;for(const c of this.children)if(c instanceof El)yield* c.walk();}
 }
 const account=new El('div'),logout=new El('button'),revoke=new El('button'),info=new El('div');
 info.textContent='Synthetic branch';const docEvents=new Map(),winEvents=new Map(),pending=[],requests=[];
 const document={hidden:false,body:{dataset:{role:'owner',ownerTodayReservations:'true'}},createElement:t=>new El(t),getElementById:id=>({'portal-account':account,'portal-logout':logout,'portal-revoke':revoke}[id]??null),addEventListener:(k,v)=>docEvents.set(k,v),removeEventListener:(k,v)=>{if(docEvents.get(k)===v)docEvents.delete(k);}};
 const window={addEventListener:(k,v)=>winEvents.set(k,v),removeEventListener:(k,v)=>{if(winEvents.get(k)===v)winEvents.delete(k);}};
 const ctx=vm.createContext({document,window,AbortController,fetch:(url,opts)=>{requests.push({url,opts});return new Promise(resolve=>pending.push(resolve));}});
 script.runInContext(ctx);const {details,dispose}=ctx.mount(info,B);details.open=true;
 const refresh=details.children.find(n=>n.tag==='button'),status=details.children.find(n=>n.attrs.get('role')==='status'),list=details.children.find(n=>n.tag==='ul'),mode=details.children.find(n=>n.attrs.get('role')==='group');
 const find=label=>mode.children.find(n=>n.textContent===label),switchTo=label=>{const b=find(label);assert.ok(b,label+' missing');b.events.get('click')();};
 const reply=async(status,value)=>{assert.ok(pending.length);pending.shift()({status,redirected:false,json:async()=>value});await tick();};
 function fetchClick(){refresh.events.get('click')();}
 async function read(value=report(),after=session){fetchClick();await reply(200,session);await reply(200,value);if(pending.length)await reply(200,after);}
 return{details,dispose,account,logout,revoke,info,document,docEvents,winEvents,refresh,status,list,mode,find,switchTo,reply,fetchClick,read,requests,pending};
}
test('three native list/card/timeline controls with single accessible current state and list default',()=>{
 const f=fixture();assert.deepEqual(f.mode.children.map(b=>b.textContent),['فهرست','کارت','خط زمان']);
 assert.equal(f.mode.attrs.get('aria-label'),'نمای رزروهای امروز');
 const verify=(label,view)=>{assert.ok(f.mode.children.every(b=>b.type==='button'));assert.deepEqual(f.mode.children.filter(b=>b.attrs.get('aria-pressed')==='true').map(b=>b.textContent),[label]);assert.equal(f.list.dataset.ownerTodayView,view);};
 verify('فهرست','list');for(const [label,view] of [['کارت','card'],['خط زمان','timeline'],['فهرست','list']]){f.switchTo(label);verify(label,view);}
 assert.equal(f.requests.length,0);
});
test('card is only a presentation switch: exact same ordered list, row objects, text, ids, times and state; no more GETs',async()=>{
 const f=fixture();await f.read();assert.deepEqual(f.requests.map(x=>x.url),eps);
 const list=f.list,rows=list.children.slice(),text=list.textContent,status=f.status.textContent;
 assert.equal(rows.length,2);assert.match(status,/۲۵ مورد اول/);assert.match(rows[0].textContent,new RegExp(R));assert.match(rows[1].textContent,new RegExp(R2));assert.match(rows[1].textContent,/<b>میز<\/b>/);
 const times=[...rows[1].walk()].filter(n=>n.tag==='time');assert.deepEqual(times.map(t=>t.dateTime),[row2.startsUtc,row2.visitEndsUtc]);
 for(const label of ['کارت','خط زمان','فهرست','کارت']){
  f.switchTo(label);assert.equal(f.details.children.filter(n=>n.tag==='ul').length,1);assert.equal(f.details.children.find(n=>n.tag==='ul'),list);
  assert.equal(list.children[0],rows[0]);assert.equal(list.children[1],rows[1]);assert.equal(list.textContent,text);assert.equal(f.status.textContent,status);
  assert.deepEqual(list.children.map(n=>n.dataset.ownerTodayState),['confirmed','arrived']);assert.equal(f.requests.length,3);
 }
});
test('card selected during request still paints only after matched session and preserves chosen presentation',async()=>{
 const f=fixture();f.fetchClick();await f.reply(200,session);await f.reply(200,report());
 f.switchTo('کارت');assert.equal(f.list.children.length,0);assert.equal(f.requests.length,3);
 await f.reply(200,session);assert.equal(f.list.dataset.ownerTodayView,'card');assert.equal(f.list.children.length,2);assert.equal(f.requests.length,3);
});
test('card mode empty result and refresh failure truthfully share same status and clear prior rows',async()=>{
 const f=fixture();f.switchTo('کارت');await f.read(report([],false));assert.equal(f.list.children.length,0);assert.match(f.status.textContent,/رزرو قطعی برای نمایش ثبت نشده/);
 await f.read();assert.equal(f.list.children.length,2);f.fetchClick();assert.equal(f.list.children.length,0);await f.reply(200,session);await f.reply(503);
 assert.equal(f.list.children.length,0);assert.match(f.status.textContent,/در دسترس نیستند/);assert.doesNotMatch(f.status.textContent,/ثبت نشده/);assert.equal(f.list.dataset.ownerTodayView,'card');
});
test('card never permits stale session or malformed extra fields; no old/private rows remain on mode change',async()=>{
 const f=fixture();f.switchTo('کارت');await f.read(report([{...row,customerPhone:'PRIVATE-SYNTHETIC'}]));assert.equal(f.list.children.length,0);assert.doesNotMatch(f.details.textContent,/PRIVATE-SYNTHETIC/);
 await f.read(report(),{...session,lastSuccessfulLoginUtc:'2026-12-24T00:00:01Z'});assert.equal(f.list.children.length,0);assert.equal(f.refresh.disabled,true);
 f.switchTo('فهرست');f.switchTo('کارت');assert.equal(f.list.children.length,0);assert.equal(f.requests.length,5);
});
test('existing visibility, close, logout, revoke and branch disposal fences clear same card rows',async()=>{
 for(const invalidate of [f=>{f.document.hidden=true;f.docEvents.get('visibilitychange')()},f=>{f.details.open=false;f.details.events.get('toggle')()},f=>f.logout.events.get('click')(),f=>f.revoke.events.get('click')(),f=>f.dispose()]){
  const f=fixture();f.switchTo('کارت');await f.read();invalidate(f);assert.equal(f.list.children.length,0);assert.equal(f.requests.length,3);
 }
});
test('scoped responsive card grid only styles same rows with safe wrapping and existing state distinctions',()=>{
 assert.match(css,/\[data-owner-today-reservations-view\] \[data-owner-today-view=card\]\{[^}]*display:grid[^}]*grid-template-columns:repeat\(auto-fit,minmax\(min\(100%,17rem\),1fr\)\)/);
 assert.match(css,/\[data-owner-today-view=card\]>li\{[^}]*min-inline-size:0[^}]*overflow-wrap:anywhere/);
 assert.match(css,/\[data-owner-today-view=card\]>li\[data-owner-today-state=confirmed\]/);
 assert.match(css,/\[data-owner-today-view=card\]>li\[data-owner-today-state=arrived\]/);
 assert.doesNotMatch(src,/ownerTodayView=.*localStorage|sessionStorage/);
});

function statusFilter(f){
 const labels=f.details.children.filter(node=>node.tag==='label');
 const label=labels.find(n=>n.children.some(c=>c instanceof Object&&c.dataset?.ownerTodayStatusFilter==='true'));
 assert.ok(label,'native local status-filter label missing');
 const select=label.children.find(n=>n.tag==='select');assert.ok(select);
 return {label,select,choose(value){select.value=value;select.events.get('change')();},visible(){return f.list.children.filter(n=>!n.hidden);}};
}
const count=(f,x,y)=>assert.match(f.status.textContent,new RegExp(new Intl.NumberFormat('fa-IR').format(x)+' از '+new Intl.NumberFormat('fa-IR').format(y)+' مورد دریافت‌شده'));
test('local status filter native nested label, three literal options and disabled until matched post-read proof',async()=>{
 const f=fixture(),sf=statusFilter(f);assert.match(sf.label.textContent,/فیلتر وضعیت موارد دریافت‌شده/);
 assert.equal(sf.select.disabled,true);assert.equal(sf.select.value,'all');assert.deepEqual(sf.select.children.map(o=>[o.value,o.textContent]),[['all','همهٔ موارد دریافت‌شده'],['confirmed','قطعی'],['arrived','حضور ثبت شد']]);
 f.fetchClick();await f.reply(200,session);await f.reply(200,report());assert.equal(sf.select.disabled,true);sf.choose('arrived');assert.equal(f.list.children.length,0);assert.equal(f.requests.length,3);
 await f.reply(200,session);assert.equal(sf.select.disabled,false);assert.equal(sf.select.value,'all');assert.equal(sf.visible().length,2);count(f,2,2);
});
test('status filter preserves exact chronological LI identity, semantic data and all three view modes without new GET',async()=>{
 const f=fixture(),sf=statusFilter(f);await f.read();const rows=f.list.children.slice(),text=f.list.textContent;
 assert.ok(rows.every(n=>!n.hidden));count(f,2,2);
 for(const mode of ['فهرست','کارت','خط زمان']){
  f.switchTo(mode);sf.choose('arrived');assert.deepEqual(sf.visible(),[rows[1]]);count(f,1,2);assert.match(f.status.textContent,/۲۵ مورد اول.*کامل نیست/);
  sf.choose('confirmed');assert.deepEqual(sf.visible(),[rows[0]]);count(f,1,2);
  sf.choose('all');assert.deepEqual(sf.visible(),rows);count(f,2,2);
  assert.deepEqual(f.list.children,rows);assert.equal(f.list.textContent,text);assert.deepEqual(rows.map(n=>n.dataset.ownerTodayState),['confirmed','arrived']);assert.equal(f.requests.length,3);
 }
});
test('filter zero is a local subset only; truncated sentinel remains even when no matched or no received row',async()=>{
 const f=fixture(),sf=statusFilter(f);await f.read(report([row],true));sf.choose('arrived');assert.equal(sf.visible().length,0);count(f,0,1);assert.match(f.status.textContent,/در موارد دریافت‌شده، وضعیت انتخاب‌شده یافت نشد/);assert.match(f.status.textContent,/۲۵ مورد اول.*کامل نیست/);assert.doesNotMatch(f.status.textContent,/خالی|آزاد|ظرفیت/);
 await f.read(report([],true));assert.equal(sf.select.value,'all');count(f,0,0);assert.match(f.status.textContent,/۲۵ مورد اول.*کامل نیست/);assert.match(f.status.textContent,/در موارد دریافت‌شده/);
});
test('unknown status select value restores all, never invents new state or sends anything',async()=>{
 const f=fixture(),sf=statusFilter(f);await f.read(report([row,row2],false));sf.choose('not-a-state');assert.equal(sf.select.value,'all');assert.equal(sf.visible().length,2);count(f,2,2);assert.doesNotMatch(f.status.textContent,/۲۵ مورد اول/);assert.equal(f.requests.length,3);
});
test('refresh invalidates status filter immediately; late disabled changes cannot persist to new validated rows',async()=>{
 const f=fixture(),sf=statusFilter(f);await f.read();sf.choose('arrived');const old=f.list.children.slice();f.fetchClick();assert.equal(sf.select.disabled,true);assert.equal(sf.select.value,'all');assert.equal(f.list.children.length,0);
 sf.choose('confirmed');await f.reply(200,session);await f.reply(200,report([row2],false));assert.equal(sf.select.disabled,true);assert.equal(f.list.children.length,0);
 await f.reply(200,session);assert.equal(sf.select.disabled,false);assert.equal(sf.select.value,'all');assert.equal(sf.visible().length,1);assert.notEqual(sf.visible()[0],old[1]);count(f,1,1);assert.equal(f.requests.length,6);
});
test('denial, unavailable response, extra field and changed session clear old status filter and never display stale results',async()=>{
 for(const kind of ['401','403','404','503','extra','changed']){
  const f=fixture(),sf=statusFilter(f);await f.read();sf.choose('arrived');f.fetchClick();assert.equal(sf.select.disabled,true);assert.equal(f.list.children.length,0);await f.reply(200,session);
  if(kind==='extra')await f.reply(200,report([{...row,customerPhone:'FILTER_PRIVATE_SYNTHETIC'}]));
  else if(kind==='changed'){await f.reply(200,report());await f.reply(200,{...session,lastSuccessfulLoginUtc:'2026-12-24T00:00:01Z'});}
  else await f.reply(Number(kind));
  assert.equal(sf.select.disabled,true);assert.equal(sf.select.value,'all');assert.equal(f.list.children.length,0);const message=f.status.textContent;sf.choose('confirmed');assert.equal(f.status.textContent,message);assert.doesNotMatch(f.details.textContent,/FILTER_PRIVATE_SYNTHETIC/);
 }
});
test('close, background, pagehide, logout, revoke and disposal clear filter proof and row nodes',async()=>{
 for(const invalidate of [f=>{f.details.open=false;f.details.events.get('toggle')()},f=>{f.document.hidden=true;f.docEvents.get('visibilitychange')()},f=>f.winEvents.get('pagehide')(),f=>f.logout.events.get('click')(),f=>f.revoke.events.get('click')(),f=>f.dispose()]){
  const f=fixture(),sf=statusFilter(f);await f.read();sf.choose('confirmed');invalidate(f);assert.equal(sf.select.disabled,true);assert.equal(sf.select.value,'all');assert.equal(f.list.children.length,0);sf.choose('arrived');assert.equal(f.list.children.length,0);assert.equal(f.requests.length,3);
 }
});
test('branch, account, role, readiness flag and detached-view mismatch cannot use loaded local rows through a filter',async()=>{
 for(const invalidate of [f=>{f.info.textContent='Other branch';},f=>{f.account.hidden=true;},f=>{f.document.body.dataset.role='manager';},f=>{f.document.body.dataset.ownerTodayReservations='false';},f=>{f.details.isConnected=false;}]){
  const f=fixture(),sf=statusFilter(f);await f.read();invalidate(f);sf.choose('arrived');assert.equal(sf.select.disabled,true);assert.equal(sf.select.value,'all');assert.equal(f.list.children.length,0);assert.equal(f.requests.length,3);
 }
});
test('late post-read proof after pagehide cannot arm local status filter or restore any rows',async()=>{
 const f=fixture(),sf=statusFilter(f);f.fetchClick();await f.reply(200,session);await f.reply(200,report());f.winEvents.get('pagehide')();assert.equal(sf.select.disabled,true);assert.equal(f.requests.at(-1).opts.signal.aborted,true);await f.reply(200,session);sf.choose('arrived');assert.equal(sf.select.disabled,true);assert.equal(f.list.children.length,0);assert.equal(f.requests.length,3);
});
