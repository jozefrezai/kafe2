'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot/ui13-customer-initial-purchases.js'),'utf8');
assert.equal((src.match(/export function mountCustomerInitialPurchases/g)||[]).length,1);
const script=new vm.Script(src.replace('export function mountCustomerInitialPurchases','function mountCustomerInitialPurchases')+'\nglobalThis.mount=mountCustomerInitialPurchases;', {filename:'ui13-customer-initial-purchases.js'});
const B='abcdefab-1111-4111-8111-111111111111', R='22222222-2222-4222-8222-222222222222';
const API='/ui13/customer';
const row={id:B,purchasedUtc:'2026-12-23T12:00:00Z',kind:'credit',nominalRial:'101',payableRial:'91',discountBasisPoints:1000,state:'received',initialProof:true};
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
  querySelector(sel){return [...this.walk()].find(n=>sel==='[data-customer-initial-purchases-panel]'?n.dataset.customerInitialPurchasesPanel!==undefined:sel==='#customer-reservation-history'?n.id==='customer-reservation-history':false);}
  setAttribute(){}
  addEventListener(k,v){this.events.set(k,v);}
  removeEventListener(k,v){if(this.events.get(k)===v)this.events.delete(k);}
  *walk(){yield this;for(const c of this.children)if(c instanceof El)yield* c.walk();}
 }
 const account=new El('div'),history=new El('section');history.id='customer-reservation-history';account.id=accountId;account.append(history);
 const docEvents=new Map(),winEvents=new Map(),pending=[],posts=[],observers=[];
 const document={hidden:false,body:{dataset:{customerInitialPurchases:gate}},createElement:t=>new El(t),createTextNode:t=>String(t),addEventListener:(k,v)=>docEvents.set(k,v),removeEventListener:(k,v)=>{if(docEvents.get(k)===v)docEvents.delete(k);}};
 const window={addEventListener:(k,v)=>winEvents.set(k,v),removeEventListener:(k,v)=>{if(winEvents.get(k)===v)winEvents.delete(k);}};
 class MutationObserver{constructor(fn){this.fn=fn;observers.push(this);}observe(){}disconnect(){this.closed=true;}}
 const ctx=vm.createContext({document,window,AbortController,MutationObserver,fetch:(url,opts)=>{posts.push({url,opts});return new Promise(resolve=>pending.push(resolve));}});
 script.runInContext(ctx);const mounted=ctx.mount(account),panel=account.querySelector('[data-customer-initial-purchases-panel]');
 const button=panel?.children.find(n=>n.tag==='button'),status=panel?.children[3],list=panel?.children[4];
 function click(){button.events.get('click')();}
 const reply=async(status,value,redirected=false)=>{assert.ok(pending.length);pending.shift()({status,redirected,json:async()=>value});await tick();};
 async function read(value=report()){click();await reply(200,session);assert.equal(posts.at(-1).url,API+'/initial-purchases');await reply(200,value);if(pending.length)await reply(200,session);}
 function hide(){account.hidden=true;for(const o of observers)if(!o.closed)o.fn();}
 return{account,history,document,mounted,panel,button,status,list,posts,pending,click,reply,read,hide,mountAgain:()=>ctx.mount(account),docEvents,winEvents};
}
test('round-half-up rial formula, truthful initial evidence and exact displayed toman, GET-only',async()=>{const f=fixture();f.mounted.confirmSession(session);await f.read(report([row,{...row,id:R,kind:'preorder',nominalRial:'1',payableRial:'1',discountBasisPoints:5000,purchasedUtc:'2026-12-23T11:00:00Z'}]));assert.equal(f.list.children.length,2);assert.match(f.list.textContent,/۱۰٫۱ تومان/);assert.match(f.list.textContent,/۹٫۱ تومان/);assert.match(f.list.textContent,/۰٫۱ تومان/);assert.match(f.list.textContent,/مدرک مالی اولیه موجود است/);assert.match(f.panel.textContent,/فاکتور نهایی، مانده پس از برگشت یا مبلغ تسویه نیست/);for(const q of f.posts){assert.equal(q.opts.method,'GET');assert.equal(q.opts.credentials,'same-origin');assert.equal(q.opts.cache,'no-store');assert.equal(q.opts.redirect,'error');}});
test('full discount proof distinguished from received without proof and uncertain state',async()=>{const f=fixture();f.mounted.confirmSession(session);await f.read(report([{...row,payableRial:'0',discountBasisPoints:10000},{...row,id:R,initialProof:false,purchasedUtc:'2026-12-23T11:00:00Z'}]));assert.match(f.list.children[0].textContent,/اثبات خرید بدون مبلغ قابل پرداخت ثبت شده/);assert.match(f.list.children[1].textContent,/مدرک اولیه کافی نیست/);await f.read(report([{...row,state:'uncertain',initialProof:false}]));assert.match(f.list.textContent,/نامشخص/);assert.doesNotMatch(f.list.textContent,/مدرک مالی اولیه موجود است|اثبات خرید/);});
test('rejects formula mismatch, inappropriate proof state, non-full-discount zero proof',async()=>{const f=fixture();f.mounted.confirmSession(session);for(const data of [{...row,payableRial:'90'},{...row,state:'declined'},{...row,nominalRial:'1',payableRial:'0',discountBasisPoints:9999}]){await f.read(report([data]));assert.equal(f.list.children.length,0);assert.match(f.status.textContent,/دریافت خریدها ممکن نشد/);}});
test('exact signed 64-bit max amount uses BigInt and rejects out-of-range or numeric amount',async()=>{const f=fixture();f.mounted.confirmSession(session);const max='9223372036854775807';await f.read(report([{...row,nominalRial:max,payableRial:max,discountBasisPoints:0}]));const expected=new Intl.NumberFormat('fa-IR').format(BigInt(max)/10n)+'٫۷ تومان';assert.match(f.list.textContent,new RegExp(expected));assert.ok([...f.list.walk()].some(n=>n.tag==='wbr'));for(const bad of [{...row,nominalRial:'9223372036854775808',payableRial:'9223372036854775808',discountBasisPoints:0},{...row,nominalRial:101},{...row,nominalRial:'0101'}]){await f.read(report([bad]));assert.equal(f.list.children.length,0);assert.match(f.status.textContent,/دریافت خریدها ممکن نشد/);}});
test('extra payment private field and malformed status refuse entire result',async()=>{const f=fixture();f.mounted.confirmSession(session);for(const data of [{...row,paymentToken:'SYNTHETIC-PRIVATE'},{...row,state:'paid'},{...row,state:'__proto__'}]){await f.read(report([data]));assert.equal(f.list.children.length,0);assert.doesNotMatch(f.panel.textContent,/SYNTHETIC-PRIVATE/);assert.match(f.status.textContent,/دریافت خریدها ممکن نشد/);}});
test('hidden account aborts old receipt payload and only new confirmed proof renders',async()=>{const f=fixture();f.mounted.confirmSession(session);f.click();await f.reply(200,session);f.hide();assert.equal(f.posts.at(-1).opts.signal.aborted,true);f.account.hidden=false;assert.equal(f.mounted.confirmSession(session),true);const old=f.pending.shift();await f.read(report([{...row,id:R}]));old({status:200,redirected:false,json:async()=>report()});await tick();assert.match(f.list.textContent,new RegExp(R));assert.doesNotMatch(f.list.textContent,new RegExp(B));});
test('503 clears old purchases and verified zero only after final stamp',async()=>{const f=fixture();f.mounted.confirmSession(session);await f.read();f.click();assert.equal(f.list.children.length,0);await f.reply(200,session);await f.reply(503);assert.match(f.status.textContent,/فعلاً در دسترس نیست/);assert.doesNotMatch(f.status.textContent,/ثبت نشده/);f.click();await f.reply(200,session);await f.reply(200,report([]));assert.doesNotMatch(f.status.textContent,/ثبت نشده/);await f.reply(200,session);assert.match(f.status.textContent,/خرید اولیه‌ای برای نمایش ثبت نشده/);});
