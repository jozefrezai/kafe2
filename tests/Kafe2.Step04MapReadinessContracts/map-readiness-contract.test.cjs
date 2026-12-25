'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot/ui13-manager-map-readiness.js'),'utf8');
assert.equal((src.match(/export function mount\(/g)||[]).length,1);
const script=new vm.Script(src.replace('export function mount(','function mount(')+'\nglobalThis.mount=mount;', {filename:'ui13-manager-map-readiness.js'});
const BASE='/ui13/organization/manager/map-readiness';
const row={branchName:'Synthetic <b> cafe',mapStatus:'pending',hasValidCoordinates:true};
const report=(branches=[row],truncated=false)=>({branches,truncated});
const tick=()=>new Promise(r=>setImmediate(r));
function fixture(role='manager'){
 let document;
 class El{
  constructor(tag){this.tag=tag;this.children=[];this.hidden=false;this.disabled=false;this._text='';this.value='';this.dataset={};this.events=new Map();this.attributes={};}
  set textContent(t){this._text=t;this.children=[];}
  get textContent(){return this._text+this.children.map(c=>typeof c==='string'?c:c.textContent).join('');}
  append(...items){this.children.push(...items);for(const n of items)if(n instanceof El)n.parent=this;}
  replaceChildren(...items){this.children=[];this.append(...items);}
  remove(){if(this.parent){this.parent.children=this.parent.children.filter(x=>x!==this);this.parent=null;}}
  get isConnected(){return this===account||!!this.parent?.isConnected;}
  setAttribute(k,v){this.attributes[k]=v;if(k==='id')this.id=v;if(k==='hidden')this.hidden=true;}
  addEventListener(k,v){this.events.set(k,v);}
  focus(){document.activeElement=this;}
  contains(n){return [...this.walk()].includes(n);}
  querySelector(q){return [...this.walk()].find(n=>q==='#'+n.id);}
  reset(){for(const n of this.walk())if(n.tag==='input')n.value='';}
  requestSubmit(){this.events.get('submit')({preventDefault(){}});}
  *walk(){yield this;for(const c of this.children)if(c instanceof El)yield* c.walk();}
 }
 const account=new El('div'),logout=new El('button');logout.id='portal-logout';account.append(logout);
 const posts=[],pending=[],observers=[];let denied=0;
 document={body:{dataset:{role}},createElement:t=>new El(t),activeElement:null};
 class MutationObserver{constructor(fn){this.fn=fn;observers.push(this);}observe(){}}
 const ctx=vm.createContext({document,AbortController,MutationObserver,URLSearchParams,fetch:(url,opts)=>{posts.push({url,opts});return new Promise(resolve=>pending.push(resolve));}});
 script.runInContext(ctx);ctx.mount(account,()=>denied++);
 const byId=s=>account.querySelector('#manager-map-readiness-'+s);
 const reply=async(status,value)=>{assert.ok(pending.length);pending.shift()({status,ok:status>=200&&status<300,json:async()=>value});await tick();};
 async function access(){assert.equal(posts.at(-1).url,BASE+'/access');await reply(204);assert.ok(byId('open'));}
 function click(s){byId(s).events.get('click')();}
 async function open(data=report()){click('open');assert.equal(posts.at(-1).url,BASE);await reply(200,data);}
 function query(value){byId('query').value=value;byId('query').events.get('input')();}
 function submit(){byId('filters').requestSubmit();}
 function hide(){account.hidden=true;for(const o of observers)o.fn();}
 return{account,logout,document,posts,pending,byId,reply,access,click,open,query,submit,hide,denied:()=>denied};
}
test('access gate 204 only and no map data request before explicit open',async()=>{const wrong=fixture('owner');assert.equal(wrong.posts.length,0);const denied=fixture();await denied.reply(403);assert.equal(denied.byId('open'),undefined);const f=fixture();await f.access();assert.equal(f.posts.length,1);assert.equal(f.byId('panel').hidden,true);await f.open();assert.equal(f.posts.length,2);for(const q of f.posts){assert.equal(q.opts.cache,'no-store');assert.equal(q.opts.mode,'same-origin');assert.equal(q.opts.redirect,'error');assert.equal(q.opts.method,undefined);}});
test('valid coordinates does not imply approved location; review and coordinate truth separate',async()=>{const f=fixture();await f.access();await f.open(report([row,{branchName:'Synthetic accepted',mapStatus:'accepted',hasValidCoordinates:false},{branchName:'Synthetic unknown',mapStatus:'unknown',hasValidCoordinates:true}]));const items=f.byId('rows').children;assert.equal(items.length,3);assert.match(items[0].textContent,/در انتظار بررسی موقعیت/);assert.match(items[0].textContent,/مقادیر مختصات معتبر است/);assert.match(items[1].textContent,/موقعیت تأییدشده/);assert.match(items[1].textContent,/مختصات ثبت نشده یا نامعتبر است/);assert.match(items[2].textContent,/وضعیت نامشخص/);assert.match(f.byId('panel').textContent,/به معنای تأیید موقعیت یا انتشار شعبه نیست/);assert.equal(items[0].children[0].children.length,0);assert.match(items[0].textContent,/Synthetic <b> cafe/);});
test('raw coordinate fields and private identifiers never displayed or linked',async()=>{const f=fixture();await f.access();await f.open(report([{...row,latitude:'SYNTHETIC-LAT',longitude:'SYNTHETIC-LONG',branchId:'SYNTHETIC-ID'}]));assert.doesNotMatch(f.byId('panel').textContent,/SYNTHETIC-LAT|SYNTHETIC-LONG|SYNTHETIC-ID/);assert.equal([...f.byId('panel').walk()].filter(n=>n.tag==='a').length,0);});
test('malformed state, nonboolean coordinate flag and oversized payload fail with no rows',async()=>{const f=fixture();await f.access();await f.open(report([{...row,mapStatus:'__proto__'}]));assert.equal(f.byId('rows').children.length,0);assert.match(f.byId('status').textContent,/دریافت نشد/);for(const d of [report([{...row,hasValidCoordinates:'true'}]),report(Array(101).fill(row)),{branches:[row],truncated:'false'}]){f.click('refresh');await f.reply(200,d);assert.equal(f.byId('rows').children.length,0);assert.match(f.byId('status').textContent,/دریافت نشد/);}});
test('stale in-flight search cannot replace new list and user input encoded literally',async()=>{const f=fixture();await f.access();f.click('open');f.query(' x&scope=other ');assert.equal(f.posts.at(-1).opts.signal.aborted,true);const old=f.pending.shift();f.submit();assert.equal(f.posts.at(-1).url,BASE+'?q=x%26scope%3Dother');await f.reply(200,report([{...row,branchName:'New synthetic cafe'}]));old({status:200,ok:true,json:async()=>report()});await tick();assert.match(f.byId('rows').textContent,/New synthetic cafe/);assert.doesNotMatch(f.byId('rows').textContent,/Synthetic <b> cafe/);});
test('scope lost removes panel and 401 invokes signout only for authoritative response',async()=>{for(const status of [401,403]){const f=fixture();await f.access();await f.open();f.click('refresh');await f.reply(status);assert.equal(f.byId('panel'),undefined);assert.equal(f.denied(),status===401?1:0);}});
test('fetch unavailable not mistaken for empty, filtered no-match and truncation truthful',async()=>{const f=fixture();await f.access();f.click('open');await f.reply(503);assert.match(f.byId('status').textContent,/دریافت نشد/);f.click('refresh');await f.reply(200,report([]));assert.match(f.byId('status').textContent,/در محدودهٔ این حساب وجود ندارد/);f.query('synthetic');f.submit();await f.reply(200,report([]));assert.match(f.byId('status').textContent,/با این نام/);f.click('refresh');await f.reply(200,report(Array(100).fill(row),true));assert.match(f.byId('status').textContent,/۱۰۰ شعبهٔ اول/);});
