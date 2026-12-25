'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot/ui13-customer-favorites.js'),'utf8');
assert.equal((src.match(/export function mountCustomerFavorites/g)||[]).length,1);
const script=new vm.Script(src.replace('export function mountCustomerFavorites','function mountCustomerFavorites')+'\nglobalThis.mount=mountCustomerFavorites;', {filename:'ui13-customer-favorites.js'});
const B='abcdefab-1111-4111-8111-111111111111', R='22222222-2222-4222-8222-222222222222';
const API='/ui13/customer';
const row={branchId:B,name:'Synthetic <b> cafe',kind:'cafe'};
const report=(items=[row],hasMore=false)=>({items,hasMore});
const session={lastSuccessfulLoginUtc:'2026-12-23T00:00:00Z',sessions:[{isCurrent:true,issuedUtc:'2026-12-23T00:00:00Z',expiresUtc:'2026-12-23T08:00:00Z'}]};
const tick=()=>new Promise(r=>setImmediate(r));
function fixture({gate='true',accountId='portal-customer-account'}={}){
 class El{
  constructor(tag){this.tag=tag;this.children=[];this.hidden=false;this.disabled=false;this._text='';this.dataset={};this.events=new Map();this.style={};}
  set textContent(t){this._text=t;this.children=[];}
  get textContent(){return this._text+this.children.map(c=>typeof c==='string'?c:c.textContent).join('');}
  append(...items){this.children.push(...items);for(const n of items)if(n instanceof El)n.parentElement=this;}
  insertBefore(child,ref){assert.ok(this.children.includes(ref));child.parentElement=this;this.children.splice(this.children.indexOf(ref),0,child);}
  replaceChildren(...items){this.children=[];this.append(...items);}
  remove(){if(this.parentElement)this.parentElement.children=this.parentElement.children.filter(x=>x!==this);}
  querySelector(sel){return [...this.walk()].find(n=>sel==='[data-customer-favorites-panel]'?n.dataset.customerFavoritesPanel!==undefined:sel==='#customer-reservation-history'?n.id==='customer-reservation-history':false);}
  setAttribute(){}
  addEventListener(k,v){this.events.set(k,v);}
  removeEventListener(k,v){if(this.events.get(k)===v)this.events.delete(k);}
  *walk(){yield this;for(const c of this.children)if(c instanceof El)yield* c.walk();}
 }
 const account=new El('div'),history=new El('section');history.id='customer-reservation-history';account.id=accountId;account.append(history);
 const docEvents=new Map(),winEvents=new Map(),pending=[],posts=[],observers=[];
 const document={hidden:false,body:{dataset:{customerFavorites:gate}},createElement:t=>new El(t),addEventListener:(k,v)=>docEvents.set(k,v),removeEventListener:(k,v)=>{if(docEvents.get(k)===v)docEvents.delete(k);}};
 const window={addEventListener:(k,v)=>winEvents.set(k,v),removeEventListener:(k,v)=>{if(winEvents.get(k)===v)winEvents.delete(k);}};
 class MutationObserver{constructor(fn){this.fn=fn;observers.push(this);}observe(){}disconnect(){this.closed=true;}}
 const ctx=vm.createContext({document,window,AbortController,MutationObserver,fetch:(url,opts)=>{posts.push({url,opts});return new Promise(resolve=>pending.push(resolve));}});
 script.runInContext(ctx);const mounted=ctx.mount(account),panel=account.querySelector('[data-customer-favorites-panel]');
 const button=panel?.children.find(n=>n.tag==='button'),status=panel?.children[3],list=panel?.children[4];
 function click(){button.events.get('click')();}
 const reply=async(status,value,redirected=false)=>{assert.ok(pending.length);pending.shift()({status,redirected,json:async()=>value});await tick();};
 async function read(value=report()){click();await reply(200,session);assert.equal(posts.at(-1).url,API+'/favorites');await reply(200,value);if(pending.length)await reply(200,session);}
 function hide(){account.hidden=true;for(const o of observers)if(!o.closed)o.fn();}
 return{account,history,document,mounted,panel,button,status,list,posts,pending,click,reply,read,hide,mountAgain:()=>ctx.mount(account),docEvents,winEvents};
}
test('mount requires gate/account identity and inserts once before history without fetching',()=>{for(const opts of [{gate:'false'},{accountId:'other-account'}]){const f=fixture(opts);assert.equal(f.mounted,null);assert.equal(f.posts.length,0);}const f=fixture();assert.equal(f.account.children[0],f.panel);assert.equal(f.account.children[1],f.history);assert.equal(f.mountAgain(),null);assert.equal(f.panel.hidden,true);assert.equal(f.posts.length,0);});
test('ambiguous session refuses activation; valid matching proof enables GET-only and no IDs rendered',async()=>{const f=fixture();assert.equal(f.mounted.confirmSession({...session,sessions:[...session.sessions,...session.sessions]}),false);assert.equal(f.panel.hidden,true);f.click();assert.equal(f.posts.length,0);assert.equal(f.mounted.confirmSession(session),true);await f.read(report([row,{branchId:R,name:'Synthetic restaurant',kind:'restaurant'}]));assert.equal(f.list.children.length,2);assert.match(f.list.textContent,/Synthetic <b> cafe/);assert.doesNotMatch(f.list.textContent,new RegExp(B));assert.doesNotMatch(f.list.textContent,new RegExp(R));assert.equal(f.list.children[0].children[0].tag,'bdi');assert.equal(f.list.children[0].children[0].children.length,0);for(const q of f.posts){assert.equal(q.opts.method,'GET');assert.equal(q.opts.cache,'no-store');assert.equal(q.opts.credentials,'same-origin');assert.equal(q.opts.redirect,'error');}});
test('valid capped list shows truthful limit while short hasMore response rejected',async()=>{const f=fixture();f.mounted.confirmSession(session);await f.read(report([row],true));assert.equal(f.list.children.length,0);assert.match(f.status.textContent,/دریافت علاقه‌مندی‌ها ممکن نشد/);const many=Array.from({length:25},(_,i)=>({...row,branchId:String(i+1).padStart(8,'0')+'-1234-4123-8123-123456789abc'}));await f.read(report(many,true));assert.equal(f.list.children.length,25);assert.match(f.status.textContent,/فقط ۲۵ مورد اخیر/);});
test('canonical duplicate ID and extra private data refuse entire response',async()=>{const f=fixture();f.mounted.confirmSession(session);await f.read(report([row,{...row,branchId:B.toUpperCase()}]));assert.equal(f.list.children.length,0);assert.match(f.status.textContent,/دریافت علاقه‌مندی‌ها ممکن نشد/);await f.read(report([{...row,privateCustomer:'DO-NOT-RENDER'}]));assert.equal(f.list.children.length,0);assert.doesNotMatch(f.panel.textContent,/DO-NOT-RENDER/);});
test('hidden account kills in-flight response; replacement proof cannot be overwritten by old session response',async()=>{const f=fixture();f.mounted.confirmSession(session);f.click();await f.reply(200,session);f.hide();assert.equal(f.posts.at(-1).opts.signal.aborted,true);f.account.hidden=false;assert.equal(f.mounted.confirmSession(session),true);const old=f.pending.shift();await f.read(report([{branchId:R,name:'New synthetic cafe',kind:'cafe'}]));old({status:200,redirected:false,json:async()=>report()});await tick();assert.match(f.list.textContent,/New synthetic cafe/);assert.doesNotMatch(f.list.textContent,/Synthetic <b> cafe/);});
test('changed second session stamp suppresses rows and requires fresh confirmation',async()=>{const f=fixture();f.mounted.confirmSession(session);f.click();await f.reply(200,session);await f.reply(200,report());await f.reply(200,{...session,lastSuccessfulLoginUtc:'2026-12-23T00:00:01Z'});assert.equal(f.list.children.length,0);assert.equal(f.button.disabled,true);assert.match(f.status.textContent,/نشست تغییر کرده/);f.click();assert.equal(f.posts.length,3);});
test('503 clears prior favorites and differs from proven empty list',async()=>{const f=fixture();f.mounted.confirmSession(session);await f.read();assert.equal(f.list.children.length,1);f.click();assert.equal(f.list.children.length,0);await f.reply(200,session);await f.reply(503);assert.match(f.status.textContent,/فعلاً در دسترس نیست/);assert.doesNotMatch(f.status.textContent,/ثبت نشده/);await f.read(report([]));assert.match(f.status.textContent,/ثبت نشده/);assert.equal(f.list.children.length,0);});
test('dispose aborts outstanding request and disconnects panel/handlers',async()=>{const f=fixture();f.mounted.confirmSession(session);f.click();f.mounted.dispose();assert.equal(f.posts[0].opts.signal.aborted,true);await f.reply(200,session);assert.equal(f.account.children.length,1);assert.equal(f.docEvents.size,0);assert.equal(f.winEvents.size,0);assert.equal(f.mounted.confirmSession(session),false);});
