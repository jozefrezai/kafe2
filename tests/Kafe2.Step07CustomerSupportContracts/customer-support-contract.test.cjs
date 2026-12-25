'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot/ui13-customer-support.js'),'utf8');
assert.equal((src.match(/export function mountCustomerSupport/g)||[]).length,1);
const script=new vm.Script(src.replace('export function mountCustomerSupport','function mountCustomerSupport')+'\nglobalThis.mount=mountCustomerSupport;', {filename:'ui13-customer-support.js'});
const B='abcdefab-1111-4111-8111-111111111111', R='22222222-2222-4222-8222-222222222222';
const API='/ui13/customer';
const row={id:B,subject:'Synthetic <b> ticket',state:'pending',openedUtc:'2026-12-23T12:00:00Z'};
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
  querySelector(sel){return [...this.walk()].find(n=>sel==='[data-customer-support-panel]'?n.dataset.customerSupportPanel!==undefined:sel==='#customer-reservation-history'?n.id==='customer-reservation-history':false);}
  setAttribute(){}
  addEventListener(k,v){this.events.set(k,v);}
  removeEventListener(k,v){if(this.events.get(k)===v)this.events.delete(k);}
  *walk(){yield this;for(const c of this.children)if(c instanceof El)yield* c.walk();}
 }
 const account=new El('div'),history=new El('section');history.id='customer-reservation-history';account.id=accountId;account.append(history);
 const docEvents=new Map(),winEvents=new Map(),pending=[],posts=[],observers=[];
 const document={hidden:false,body:{dataset:{customerSupport:gate}},createElement:t=>new El(t),addEventListener:(k,v)=>docEvents.set(k,v),removeEventListener:(k,v)=>{if(docEvents.get(k)===v)docEvents.delete(k);}};
 const window={addEventListener:(k,v)=>winEvents.set(k,v),removeEventListener:(k,v)=>{if(winEvents.get(k)===v)winEvents.delete(k);}};
 class MutationObserver{constructor(fn){this.fn=fn;observers.push(this);}observe(){}disconnect(){this.closed=true;}}
 const ctx=vm.createContext({document,window,AbortController,MutationObserver,fetch:(url,opts)=>{posts.push({url,opts});return new Promise(resolve=>pending.push(resolve));}});
 script.runInContext(ctx);const mounted=ctx.mount(account),panel=account.querySelector('[data-customer-support-panel]');
 const button=panel?.children.find(n=>n.tag==='button'),status=panel?.children[3],list=panel?.children[4];
 function click(){button.events.get('click')();}
 const reply=async(status,value,redirected=false)=>{assert.ok(pending.length);pending.shift()({status,redirected,json:async()=>value});await tick();};
 async function read(value=report()){click();await reply(200,session);assert.equal(posts.at(-1).url,API+'/support-tickets');await reply(200,value);if(pending.length)await reply(200,session);}
 function hide(){account.hidden=true;for(const o of observers)if(!o.closed)o.fn();}
 return{account,history,document,mounted,panel,button,status,list,posts,pending,click,reply,read,hide,mountAgain:()=>ctx.mount(account),docEvents,winEvents};
}
test('read-only state and safe literal subject rendered; null redacted subject truthful, no reply action',async()=>{const f=fixture();assert.equal(f.mounted.confirmSession(session),true);await f.read(report([row,{id:R,subject:null,state:'resolved',openedUtc:'2026-12-23T11:00:00Z'}]));assert.equal(f.list.children.length,2);assert.match(f.list.textContent,/Synthetic <b> ticket/);assert.match(f.list.textContent,/در انتظار بررسی/);assert.match(f.list.textContent,/عنوان قابل نمایش نیست/);assert.match(f.list.textContent,/رسیدگی‌شده/);assert.equal(f.list.children[0].children[0].tag,'bdi');assert.equal(f.list.children[0].children[0].children.length,0);assert.match(f.list.textContent,new RegExp(B));assert.match(f.panel.textContent,/امکان ارسال درخواست جدید در این بخش وجود ندارد/);assert.equal([...f.panel.walk()].filter(x=>x.tag==='button').length,1);for(const q of f.posts){assert.equal(q.opts.method,'GET');assert.equal(q.opts.cache,'no-store');assert.equal(q.opts.credentials,'same-origin');assert.equal(q.opts.redirect,'error');}});
test('private message/reply fields reject whole response, never render',async()=>{const f=fixture();f.mounted.confirmSession(session);await f.read(report([{...row,message:'SYNTHETIC-PRIVATE-MESSAGE'}]));assert.equal(f.list.children.length,0);assert.doesNotMatch(f.panel.textContent,/SYNTHETIC-PRIVATE-MESSAGE/);assert.match(f.status.textContent,/دریافت درخواست‌ها ممکن نشد/);await f.read(report([{...row,reply:'SYNTHETIC-PRIVATE-REPLY'}]));assert.equal(f.list.children.length,0);assert.doesNotMatch(f.panel.textContent,/SYNTHETIC-PRIVATE-REPLY/);});
test('newest-first requirement rejects ascending records and impossible date, duplicate ID case',async()=>{const f=fixture();f.mounted.confirmSession(session);for(const items of [[{...row,openedUtc:'2026-12-23T11:00:00Z'},{...row,id:R}],[{...row,openedUtc:'2026-02-30T12:00:00Z'}],[row,{...row,id:B.toUpperCase()}]]){await f.read(report(items));assert.equal(f.list.children.length,0);assert.match(f.status.textContent,/دریافت درخواست‌ها ممکن نشد/);}});
test('unrecognized status neither coerces to open nor permits prototype property',async()=>{const f=fixture();f.mounted.confirmSession(session);for(const state of ['answered','__proto__','constructor']){await f.read(report([{...row,state}]));assert.equal(f.list.children.length,0);assert.match(f.status.textContent,/دریافت درخواست‌ها ممکن نشد/);}});
test('invalid short hasMore rejects then exact cap shows truthful 25',async()=>{const f=fixture();f.mounted.confirmSession(session);await f.read(report([row],true));assert.equal(f.list.children.length,0);const many=Array.from({length:25},(_,i)=>({...row,id:String(i+1).padStart(8,'0')+'-1234-4123-8123-123456789abc'}));await f.read(report(many,true));assert.equal(f.list.children.length,25);assert.match(f.status.textContent,/فقط ۲۵ مورد اخیر/);});
test('hidden account aborts old ticket response and new proof alone owns display',async()=>{const f=fixture();f.mounted.confirmSession(session);f.click();await f.reply(200,session);f.hide();assert.equal(f.posts.at(-1).opts.signal.aborted,true);f.account.hidden=false;assert.equal(f.mounted.confirmSession(session),true);const old=f.pending.shift();await f.read(report([{id:R,subject:'New synthetic ticket',state:'closed',openedUtc:'2026-12-23T12:00:00Z'}]));old({status:200,redirected:false,json:async()=>report()});await tick();assert.match(f.list.textContent,/New synthetic ticket/);assert.doesNotMatch(f.list.textContent,/Synthetic <b> ticket/);});
test('401 on recheck clears prior ticket and disables retry pending new proof',async()=>{const f=fixture();f.mounted.confirmSession(session);await f.read();assert.equal(f.list.children.length,1);f.click();assert.equal(f.list.children.length,0);await f.reply(200,session);await f.reply(200,report());await f.reply(401);assert.equal(f.list.children.length,0);assert.equal(f.button.disabled,true);assert.match(f.status.textContent,/نشست تغییر کرده/);const count=f.posts.length;f.click();assert.equal(f.posts.length,count);});
test('unavailable status is not empty, exact zero shown only after both session stamps',async()=>{const f=fixture();f.mounted.confirmSession(session);await f.read();f.click();await f.reply(200,session);await f.reply(503);assert.equal(f.list.children.length,0);assert.match(f.status.textContent,/فعلاً در دسترس نیست/);assert.doesNotMatch(f.status.textContent,/ثبت نشده/);f.click();await f.reply(200,session);await f.reply(200,report([]));assert.doesNotMatch(f.status.textContent,/ثبت نشده/);await f.reply(200,session);assert.match(f.status.textContent,/درخواست پشتیبانی برای نمایش ثبت نشده/);});
