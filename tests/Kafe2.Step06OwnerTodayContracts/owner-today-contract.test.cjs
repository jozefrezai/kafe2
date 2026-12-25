'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot/ui13-owner-today-reservations.js'),'utf8');
assert.equal((src.match(/export function makeOwnerTodayReservations/g)||[]).length,1);
const script=new vm.Script(src.replace('export function makeOwnerTodayReservations','function makeOwnerTodayReservations')+'\nglobalThis.mount=makeOwnerTodayReservations;', {filename:'ui13-owner-today-reservations.js'});
const B='11111111-1111-4111-8111-111111111111', R='22222222-2222-4222-8222-222222222222', R2='33333333-3333-4333-8333-333333333333';
const API='/ui13/organization/owner';
const row={id:R,currentSeatLabel:null,party:2,startsUtc:'2026-12-23T12:00:00Z',visitEndsUtc:'2026-12-23T13:00:00Z',state:'confirmed'};
const report=(items=[row],truncated=false)=>({branchId:B,localDay:'2026-12-23',timeZone:'Asia/Tehran',fromUtc:'2026-12-22T20:30:00Z',untilUtc:'2026-12-23T20:30:00Z',items,truncated});
const session={lastSuccessfulLoginUtc:'2026-12-23T00:00:00Z',sessions:[{isCurrent:true,issuedUtc:'2026-12-23T00:00:00Z',expiresUtc:'2026-12-23T08:00:00Z'}]};
const tick=()=>new Promise(r=>setImmediate(r));
function fixture(){
 class El{
  constructor(tag){this.tag=tag;this.children=[];this.hidden=false;this.disabled=false;this._text='';this.open=false;this.isConnected=true;this.dataset={};this.events=new Map();}
  set textContent(t){this._text=t;this.children=[];}
  get textContent(){return this._text+this.children.map(c=>typeof c==='string'?c:c.textContent).join('');}
  append(...items){this.children.push(...items);}
  replaceChildren(...items){this.children=items;}
  setAttribute(){}
  addEventListener(k,v){this.events.set(k,v);}
  removeEventListener(k,v){if(this.events.get(k)===v)this.events.delete(k);}
  *walk(){yield this;for(const c of this.children)if(c instanceof El)yield* c.walk();}
 }
 const account=new El('div'),logout=new El('button'),revoke=new El('button'),info=new El('div');
 info.textContent='Synthetic branch';const docEvents=new Map(),winEvents=new Map(),pending=[],posts=[];
 const document={hidden:false,body:{dataset:{role:'owner',ownerTodayReservations:'true'}},createElement:t=>new El(t),
  getElementById:id=>({'portal-account':account,'portal-logout':logout,'portal-revoke':revoke}[id]??null),
  addEventListener:(k,v)=>docEvents.set(k,v),removeEventListener:(k,v)=>{if(docEvents.get(k)===v)docEvents.delete(k);}};
 const window={addEventListener:(k,v)=>winEvents.set(k,v),removeEventListener:(k,v)=>{if(winEvents.get(k)===v)winEvents.delete(k);}};
 const ctx=vm.createContext({document,window,AbortController,fetch:(url,opts)=>{posts.push({url,opts});return new Promise(resolve=>pending.push(resolve));}});
 script.runInContext(ctx);const {details,dispose}=ctx.mount(info,B);
 const button=details.children.find(n=>n.tag==='button'),status=details.children.find(n=>n.tag==='p'&&n!==details.children[1]),list=details.children.find(n=>n.tag==='ul');
 details.open=true;
 function click(){button.events.get('click')();}
 const reply=async(status,value,redirected=false)=>{assert.ok(pending.length);pending.shift()({status,redirected,json:async()=>value});await tick();};
 async function read(value=report()){click();await reply(200,session);assert.equal(posts.at(-1).url,API+'/branches/'+B+'/today-reservations');await reply(200,value);if(pending.length)await reply(200,session);}
 function close(){details.open=false;details.events.get('toggle')();}
 function hide(){document.hidden=true;docEvents.get('visibilitychange')();}
 return{account,logout,revoke,info,document,details,button,status,list,posts,pending,click,reply,read,close,hide,dispose,winEvents};
}
test('exact valid empty result reports zero only after matching post-read session',async()=>{const f=fixture();f.click();await f.reply(200,session);await f.reply(200,report([]));assert.match(f.status.textContent,/در حال/);await f.reply(200,session);assert.equal(f.list.children.length,0);assert.match(f.status.textContent,/رزرو قطعی برای نمایش ثبت نشده/);assert.equal(f.button.disabled,false);for(const q of f.posts){assert.equal(q.opts.method,'GET');assert.equal(q.opts.cache,'no-store');assert.equal(q.opts.credentials,'same-origin');assert.equal(q.opts.redirect,'error');}});
test('503 after previous valid row removes prior private result and is not reported as zero',async()=>{const f=fixture();await f.read();assert.equal(f.list.children.length,1);assert.match(f.list.textContent,/در دسترس نیست/);f.click();assert.equal(f.list.children.length,0);await f.reply(200,session);await f.reply(503);assert.match(f.status.textContent,/فعلاً در دسترس نیستند/);assert.doesNotMatch(f.status.textContent,/ثبت نشده/);assert.equal(f.button.disabled,false);});
test('extra private field on row rejects entire result rather than rendering personal data',async()=>{const f=fixture();await f.read(report([{...row,customerPhone:'PRIVATE-SYNTHETIC'}]));assert.equal(f.list.children.length,0);assert.doesNotMatch(f.details.textContent,/PRIVATE-SYNTHETIC/);assert.match(f.status.textContent,/دریافت رزروها ممکن نشد/);assert.equal(f.posts.length,2);});
test('changed session after data response blocks display and retry until reselection',async()=>{const f=fixture();f.click();await f.reply(200,session);await f.reply(200,report());await f.reply(200,{...session,lastSuccessfulLoginUtc:'2026-12-23T00:00:01Z'});assert.equal(f.list.children.length,0);assert.match(f.status.textContent,/نشست تغییر کرد/);assert.equal(f.button.disabled,true);f.click();assert.equal(f.posts.length,3);});
test('logout capture while post-read session is pending discards old rows and prevents request',async()=>{const f=fixture();f.click();await f.reply(200,session);await f.reply(200,report());f.logout.events.get('click')();assert.equal(f.posts.at(-1).opts.signal.aborted,true);await f.reply(200,session);assert.equal(f.list.children.length,0);assert.equal(f.button.disabled,true);assert.match(f.status.textContent,/نشست تغییر کرده/);});
test('hidden document during branch read invalidates pending body and new visible read can proceed',async()=>{const f=fixture();f.click();await f.reply(200,session);f.hide();assert.equal(f.posts.at(-1).opts.signal.aborted,true);f.document.hidden=false;await f.reply(200,report());assert.equal(f.list.children.length,0);await f.read(report([{...row,id:R2}]));const newer=f.list.textContent;assert.match(newer,new RegExp(R2));assert.doesNotMatch(newer,new RegExp(R));});
test('non-local-day timestamp rejected and subsequent valid retry renders',async()=>{const f=fixture();await f.read(report([{...row,startsUtc:'2026-12-23T20:30:00Z',visitEndsUtc:'2026-12-23T21:30:00Z'}]));assert.equal(f.list.children.length,0);assert.match(f.status.textContent,/دریافت رزروها ممکن نشد/);await f.read(report([{...row,state:'arrived'}],true));assert.match(f.list.textContent,/حضور ثبت شد/);assert.match(f.status.textContent,/۲۵ مورد اول/);});
