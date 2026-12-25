'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot/ui13-marketer-registration.js'),'utf8');
assert.equal((src.match(/export function mountMarketerRegistration/g)||[]).length,1);
const script=new vm.Script(src.replace('export function mountMarketerRegistration','function mountMarketerRegistration')+'\nglobalThis.mount=mountMarketerRegistration;', {filename:'ui13-marketer-registration.js'});
const C='11111111-1111-4111-8111-111111111111', D='22222222-2222-4222-8222-222222222222';
const ROOT='/ui13/organization/marketer/registration';
const cities={cities:[{id:C,name:'بوشهر'}],truncated:false};
const good={branchId:D,state:'pending',replay:false};
const tick=()=>new Promise(resolve=>setImmediate(resolve));
function fixture(){
 class El{
  constructor(tag){this.tag=tag;this.children=[];this.hidden=false;this.disabled=false;this.textContent='';this.value='';this.checked=false;this.open=false;this.events=new Map();}
  append(...items){this.children.push(...items);for(const n of items)if(n instanceof El)n.parent=this;}
  replaceChildren(...items){this.children=[];this.append(...items);}
  remove(){if(this.parent)this.parent.children=this.parent.children.filter(x=>x!==this);}
  setAttribute(){}
  addEventListener(k,v){this.events.set(k,v);}
  focus(){this.focused=true;}
  reset(){for(const x of this.walk())if(x.tag==='input'||x.tag==='select'){x.value='';x.checked=false;}}
  showModal(){this.open=true;}
  close(){this.open=false;this.events.get('close')?.();}
  *walk(){yield this;for(const c of this.children)if(c instanceof El)yield* c.walk();}
 }
 const account=new El('div'),document={body:{dataset:{role:'marketer'}},createElement:t=>new El(t),getElementById:()=>null};
 const handlers=new Map(),posts=[],pending=[],observers=[],mapCalls=[];
 let uuid=0;
 const window={addEventListener:(k,v)=>handlers.set(k,v),removeEventListener:(k,v)=>{if(handlers.get(k)===v)handlers.delete(k);},
  KafeNeighborhoodMap:{render:(host,signal,callback)=>{mapCalls.push({host,signal,callback});return Promise.resolve();}}};
 class MutationObserver{constructor(fn){this.fn=fn;observers.push(this);}observe(){}disconnect(){this.closed=true;}}
 const ctx=vm.createContext({document,window,HTMLElement:El,AbortController,MutationObserver,crypto:{randomUUID:()=>String(++uuid).padStart(8,'0')+'-1234-4123-8123-123456789abc'},
  fetch:(url,opts)=>{posts.push({url,opts});return new Promise(resolve=>pending.push(resolve));}});
 script.runInContext(ctx);const dispose=ctx.mount(account);
 const all=()=>[...account.walk()];const byId=id=>all().find(n=>n.id===id);const button=label=>all().find(n=>n.tag==='button'&&n.textContent===label);
 const detail=byId('marketer-registration'),form=all().find(n=>n.tag==='form'),status=all().find(n=>n.tag==='p'&&n!==undefined&&n===detail.children[2]);
 const check=all().find(n=>n.type==='checkbox'),pass=byId('registration-password'),retry=byId('registration-retry-password');
 const reply=(status,data)=>{assert.ok(pending.length);pending.shift()({status,ok:status>=200&&status<300,json:async()=>data});};
 const deferredJson=()=>{assert.ok(pending.length);let go;pending.shift()({status:200,ok:true,json:()=>new Promise(r=>go=r)});return d=>{assert.equal(typeof go,'function');go(d);};};
 function toggle(open){detail.open=open;detail.events.get('toggle')();}
 async function load(){toggle(true);reply(200,cities);await tick();assert.equal(form.hidden,false);}
 function fill(){const data={'registration-city':C,'registration-name':'Synthetic café','registration-address':'Synthetic address','registration-latitude':'28.9','registration-longitude':'50.8','registration-login':'owner-demo','registration-password':'Synthetic-password'};for(const [id,value] of Object.entries(data))byId(id).value=value;button('مرحلهٔ بعد').onclick();button('بازبینی').onclick();check.checked=true;}
 function submit(){return form.events.get('submit')({preventDefault(){}});}
 function hide(){account.hidden=true;for(const o of observers)if(!o.closed)o.fn();}
 return{account,byId,button,posts,pending,reply,deferredJson,load,toggle,fill,submit,detail,form,status,check,pass,retry,handlers,hide,dispose,mapCalls};
}
const payload=x=>JSON.parse(x.opts.body);
test('double submit remains single flight and locks first immutable payload',async()=>{const f=fixture();await f.load();f.fill();const first=f.submit();await f.submit();assert.equal(f.posts.length,2);const p=payload(f.posts[1]);assert.equal(f.posts[1].url,ROOT);assert.equal(f.posts[1].opts.credentials,'same-origin');assert.equal(f.posts[1].opts.redirect,'error');assert.equal(f.pass.value,'');assert.equal(f.retry.value,'');f.reply(503);await first;assert.equal(f.retry.hidden,false);assert.equal(f.button('ویرایش مشخصات').disabled,true);f.byId('registration-name').value='changed';f.retry.value='Synthetic-password';const second=f.submit();assert.deepEqual(payload(f.posts[2]),p);f.reply(200,{...good,replay:true});await second;assert.equal(f.pass.value,'');assert.equal(f.retry.value,'');assert.match(f.status.textContent,/ثبت شد/);});
test('409 conflict requires same locked request ID and retains no password',async()=>{const f=fixture();await f.load();f.fill();const p=f.submit();const original=payload(f.posts[1]);f.reply(409);await p;assert.match(f.status.textContent,/تداخل/);assert.equal(f.retry.value,'');await f.submit();assert.equal(f.posts.length,2);f.retry.value='Synthetic-password';const second=f.submit();assert.deepEqual(payload(f.posts[2]),original);f.reply(409);await second;assert.equal(f.retry.value,'');});
test('malformed success response fails closed and retries same request identity',async()=>{const f=fixture();await f.load();f.fill();const p=f.submit();const original=payload(f.posts[1]);f.reply(200,{branchId:D,state:'published',replay:false});await p;assert.doesNotMatch(f.status.textContent,/ثبت شد/);assert.equal(f.retry.hidden,false);f.retry.value='Synthetic-password';const p2=f.submit();assert.deepEqual(payload(f.posts[2]),original);f.reply(200,good);await p2;assert.match(f.status.textContent,/ثبت شد/);});
test('closed then reopened form ignores stale POST JSON body after transport result',async()=>{const f=fixture();await f.load();f.fill();const p=f.submit();const finish=f.deferredJson();await tick();f.toggle(false);f.toggle(true);f.reply(200,cities);await tick();assert.equal(f.form.hidden,false);finish(good);await p;assert.equal(f.form.hidden,false);assert.doesNotMatch(f.status.textContent,/ثبت شد/);});
test('stale denied status after replacement does not clear new granted city form',async()=>{const f=fixture();await f.load();f.fill();const p=f.submit();f.toggle(false);f.toggle(true);const originalSignal=f.posts[1].opts.signal;assert.equal(originalSignal.aborted,true);const old=f.pending.shift();f.reply(200,cities);await tick();old({status:401,ok:false});await p;assert.equal(f.form.hidden,false);assert.doesNotMatch(f.status.textContent,/نشست یا مجوز ثبت معتبر نیست/);});
test('403 destroys locked retry and requires fresh city fetch/new request identity',async()=>{const f=fixture();await f.load();f.fill();const p=f.submit();const id=payload(f.posts[1]).requestId;f.reply(403);await p;assert.equal(f.form.hidden,true);assert.equal(f.retry.hidden,true);assert.equal(f.pass.value,'');f.toggle(false);await f.load();f.fill();const second=f.submit();assert.notEqual(payload(f.posts.at(-1)).requestId,id);f.reply(200,good);await second;});
test('closed map dialog callback cannot overwrite manual coordinates',async()=>{const f=fixture();await f.load();f.byId('registration-city').value=C;f.byId('registration-latitude').value='28.9';f.byId('registration-longitude').value='50.8';f.button('انتخاب موقعیت روی نقشه').onclick();assert.equal(f.mapCalls.length,1);const old=f.mapCalls[0];f.button('انصراف').onclick();assert.equal(old.signal.aborted,true);old.callback({latitude:11,longitude:22});assert.equal(f.button('تأیید موقعیت').disabled,true);assert.equal(f.byId('registration-latitude').value,'28.9');assert.equal(f.byId('registration-longitude').value,'50.8');});
