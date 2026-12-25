'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const root=path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot');
const src=fs.readFileSync(path.join(root,'ui13-customer.js'),'utf8'),nav=fs.readFileSync(path.join(root,'ui13-step09-mobile-nav.mjs'),'utf8');
// Run exact customer script; substitute only the dynamic import transport, with actual controller export loaded in same VM.
assert.equal((src.match(/import\("\/ui13-step09-mobile-nav\.mjs"\)/g)||[]).length,1);
assert.equal((nav.match(/export function createMobileNavigation/g)||[]).length,1);
const appScript=new vm.Script(src.replace('import("/ui13-step09-mobile-nav.mjs")','loadNavModule()'),{filename:'ui13-customer.js'});
const navScript=new vm.Script(nav.replace('export function createMobileNavigation','function createMobileNavigation')+'\nglobalThis.navigationModule={createMobileNavigation};',{filename:'ui13-step09-mobile-nav.mjs'});
const S={sessions:[{isCurrent:true,issuedUtc:'2026-12-23T00:00:00Z',expiresUtc:'2026-12-23T08:00:00Z'}],lastSuccessfulLoginUtc:'2026-12-23T00:00:00Z'};
const tick=async()=>{for(let i=0;i<3;i++)await new Promise(r=>setImmediate(r));};
function fixture({deferImport=false}={}){
 class El{
  constructor(tag='div'){this.tag=tag;this.children=[];this.hidden=true;this.disabled=false;this.value='';this._text='';this.events=new Map();this.attributes={};this.dataset={};}
  set textContent(t){this._text=t;this.children=[];}
  get textContent(){return this._text+this.children.map(c=>typeof c==='string'?c:c.textContent).join('');}
  append(...items){this.children.push(...items);}
  replaceChildren(...items){this.children=items;}
  setAttribute(k,v){this.attributes[k]=v;}
  removeAttribute(k){delete this.attributes[k];}
  addEventListener(k,v){this.events.set(k,v);}
  querySelectorAll(){return [];}
  focus(){this.focused=true;}
 }
 const nodes={},ids=['portal-customer-phone','portal-customer-code','portal-customer-account','customer-mobile','customer-code','customer-status','customer-mobile-nav','customer-last-login','customer-revoke','customer-sessions','customer-account-title','customer-logout','customer-session-retry','customer-edit'];
 for(const id of ids)nodes[id]=new El();
 const docEvents=new Map(),winEvents=new Map(),posts=[],pending=[];
 const document={body:{dataset:{}},visibilityState:'visible',querySelectorAll:()=>[],getElementById:id=>nodes[id]??null,createElement:t=>new El(t),addEventListener:(k,v)=>docEvents.set(k,v)};
 const window={addEventListener:(k,v)=>winEvents.set(k,v)};
 let release,imports=0,ctx;
 const ctxObj={document,window,URLSearchParams,fetch:(url,opts)=>{posts.push({url,opts});return new Promise(resolve=>pending.push(resolve));},loadNavModule:()=>{imports++;return deferImport?new Promise(r=>release=()=>r(ctx.navigationModule)):Promise.resolve(ctx.navigationModule);}};
 ctx=vm.createContext(ctxObj);navScript.runInContext(ctx);appScript.runInContext(ctx);
 const reply=async(status,value)=>{assert.ok(pending.length);pending.shift()({status,ok:status>=200&&status<300,json:async()=>value});await tick();};
 const navNode=nodes['customer-mobile-nav'];
 const click=async node=>{let prevented=false;await node.events.get('click')?.({preventDefault(){prevented=true;}});return prevented;};
 const visibility=async state=>{document.visibilityState=state;docEvents.get('visibilitychange')();await tick();};
 return{nodes,nav:navNode,posts,pending,reply,click,visibility,imports:()=>imports,release:async()=>{assert.equal(typeof release,'function');release();await tick();},winEvents};
}
test('real customer integration reuses one authoritative sessions GET, exact controller mounts three links and account focuses locally',async()=>{const f=fixture();assert.equal(f.nav.hidden,true);assert.equal(f.posts.length,1);await f.reply(200,S);assert.equal(f.posts.length,1);assert.equal(f.posts[0].url,'/ui13/customer/sessions');assert.equal(f.imports(),1);assert.equal(f.nav.hidden,false);assert.deepEqual(f.nav.children.map(a=>a.href),['/','/#query','/login#portal-customer-account']);const account=f.nav.children[2];assert.equal(account.attributes['aria-current'],'page');assert.equal(await f.click(account),true);assert.equal(f.nodes['customer-account-title'].focused,true);assert.equal(await f.click(f.nav.children[0]),false);});
test('failed or ambiguous initial session proof never imports or renders nav',async()=>{for(const [status,value] of [[401,null],[503,null],[200,{...S,sessions:[...S.sessions,...S.sessions]}]]){const f=fixture();await f.reply(status,value);assert.equal(f.nav.hidden,true);assert.equal(f.nav.children.length,0);assert.equal(f.imports(),0);}});
test('visibility hide clears old links and prevents a click on detached stale link',async()=>{const f=fixture();await f.reply(200,S);const stale=f.nav.children[0];await f.visibility('hidden');assert.equal(f.nav.hidden,true);assert.equal(f.nav.children.length,0);assert.equal(await f.click(stale),true);await f.visibility('visible');assert.equal(f.posts.length,2);await f.reply(200,S);assert.equal(f.nav.children.length,3);assert.equal(f.imports(),1);});
test('late module import after hidden page cannot mount until a new current session confirms',async()=>{const f=fixture({deferImport:true});await f.reply(200,S);assert.equal(f.imports(),1);await f.visibility('hidden');await f.release();assert.equal(f.nav.hidden,true);assert.equal(f.nav.children.length,0);await f.visibility('visible');await f.reply(200,S);assert.equal(f.nav.hidden,false);assert.equal(f.posts.length,2);assert.equal(f.imports(),1);});
test('logout clears navigation synchronously before request and old links cannot navigate',async()=>{const f=fixture();await f.reply(200,S);const stale=f.nav.children[1];const p=f.click(f.nodes['customer-logout']);await tick();assert.equal(f.posts.at(-1).url,'/ui13/customer/signout');assert.equal(f.nav.hidden,true);assert.equal(await f.click(stale),true);await f.reply(204);await p;assert.equal(f.nav.children.length,0);assert.equal(f.nodes['portal-customer-phone'].hidden,false);});
test('pagehide and persisted pageshow revalidate without duplicate navigation GET',async()=>{const f=fixture();await f.reply(200,S);f.winEvents.get('pagehide')();await tick();assert.equal(f.nav.hidden,true);f.winEvents.get('pageshow')({persisted:true});await tick();assert.equal(f.posts.length,2);await f.reply(200,S);assert.equal(f.nav.hidden,false);assert.equal(f.posts.length,2);assert.equal(f.imports(),1);});

// New normal-card scenarios use the actual wallet controller too. Only import
// transport and DOM/network are controlled; no replacement of product logic.
const walletSrc=fs.readFileSync(path.join(root,'ui13-customer-wallet.js'),'utf8');
assert.equal((src.match(/import\("\/ui13-customer-wallet\.js"\)/g)||[]).length,1);
const normalApps=new vm.Script(src.replace('import("/ui13-step09-mobile-nav.mjs")','loadNavModule()')
  .replace('import("/ui13-customer-wallet.js")','loadWalletModule()'),{filename:'ui13-customer.js'});
const walletScript=new vm.Script(walletSrc.replace('export function mountCustomerWallet','function mountCustomerWallet')
  +'\nglobalThis.walletModule={mountCustomerWallet};',{filename:'ui13-customer-wallet.js'});
function normalFixture({history=true,wallet=true,deferWallet=false}={}){
 const topics=new Map(),docEvents=new Map(),winEvents=new Map(),posts=[],pending=[];
 class Node{
  constructor(tag='div',text=''){this.tag=tag;this.children=[];this.parentElement=null;this.hidden=false;this.disabled=false;this.dataset={};this.attributes={};this.events=new Map();this.id='';this.value='';this._text=text;}
  get isConnected(){return this===body||Boolean(this.parentElement?.isConnected)}
  get nextElementSibling(){const a=this.parentElement?.children??[];return a[a.indexOf(this)+1]??null;}
  set textContent(t){this.replaceChildren();this._text=String(t)}
  get textContent(){return this._text+this.children.map(n=>n.textContent).join('')}
  setAttribute(k,v){this.attributes[k]=String(v)}removeAttribute(k){delete this.attributes[k]}
  addEventListener(k,v){this.events.set(k,v)}removeEventListener(k){this.events.delete(k)}
  remove(){if(this.parentElement){const p=this.parentElement;p.children=p.children.filter(n=>n!==this);this.parentElement=null;}}
  append(...items){for(let item of items){if(typeof item==='string')item=new Node('#text',item);item.remove();item.parentElement=this;this.children.push(item)}}
  insertBefore(item,anchor){item.remove();const i=this.children.indexOf(anchor);assert.ok(i>=0);item.parentElement=this;this.children.splice(i,0,item)}
  replaceChildren(...items){for(const x of this.children)x.parentElement=null;this.children=[];this._text='';this.append(...items)}
  matches(sel){return sel.startsWith('#')?this.id===sel.slice(1):sel==='[data-customer-wallet-panel]'?this.dataset.customerWalletPanel==='true':this.tag===sel}
  querySelectorAll(sel){if(sel.startsWith(':scope > '))return this.children.filter(c=>c.matches(sel.slice(9)));return this.children.flatMap(c=>[...(c.matches(sel)?[c]:[]),...c.querySelectorAll(sel)])}
  querySelector(sel){return this.querySelectorAll(sel)[0]??null}
  focus(){document.activeElement=this}
 }
 const body=new Node('body'),nodes={};
 body.dataset.customerWallet=wallet?'true':'false';
 const node=(id,parent=body,tag='div')=>{const n=new Node(tag);n.id=id;nodes[id]=n;parent.append(n);return n};
 for(const id of ['portal-customer-phone','portal-customer-code','portal-customer-account','customer-status','customer-session-retry'])node(id).hidden=true;
 const account=nodes['portal-customer-account'];node('customer-mobile',nodes['portal-customer-phone'],'input');node('customer-code',nodes['portal-customer-code'],'input');
 node('customer-edit',nodes['portal-customer-code'],'button');
 for(const id of ['customer-mobile-nav','customer-last-login','customer-revoke','customer-sessions','customer-account-title','customer-logout'])node(id,account,id.includes('logout')||id.includes('revoke')?'button':'div');
 const hp=node('customer-reservation-history',account,'section');hp.hidden=true;hp.dataset.enabled=history?'true':'false';
 for(const id of ['customer-history-title','customer-history-list','customer-history-status','customer-history-reload','customer-history-more','customer-history-past-list','customer-history-current-empty','customer-history-past-empty'])node(id,hp,id.includes('reload')||id.includes('more')?'button':'div');
 const add=(m,k,v)=>m.set(k,[...(m.get(k)??[]),v]),remove=(m,k,v)=>m.set(k,(m.get(k)??[]).filter(x=>x!==v));
 const document={body,visibilityState:'visible',hidden:false,activeElement:null,querySelectorAll:()=>[],getElementById:id=>body.querySelector('#'+id),createElement:t=>new Node(t),createTextNode:t=>new Node('#text',String(t)),addEventListener:(k,v)=>add(docEvents,k,v),removeEventListener:(k,v)=>remove(docEvents,k,v)};
 const window={addEventListener:(k,v)=>add(winEvents,k,v),removeEventListener:(k,v)=>remove(winEvents,k,v)};
 class MutationObserver{constructor(fn){this.cb=fn}observe(){}disconnect(){}}
 let release,imports=0,ctx;
 const ctxObj={document,window,URLSearchParams,AbortController,MutationObserver,fetch:(url,opts)=>{posts.push({url,opts});return new Promise(resolve=>pending.push(resolve));},loadNavModule:()=>Promise.resolve(ctx.navigationModule),
 loadWalletModule:()=>{imports++;return deferWallet?new Promise(r=>release=()=>r(ctx.walletModule)):Promise.resolve(ctx.walletModule)}};
 ctx=vm.createContext(ctxObj);navScript.runInContext(ctx);walletScript.runInContext(ctx);normalApps.runInContext(ctx);
 const reply=async(status,data,index=0)=>{assert.ok(pending[index]);pending.splice(index,1)[0]({status,ok:status>=200&&status<300,redirected:false,json:async()=>data});await tick();};
 const click=async target=>{let prevented=false;await target.events.get('click')?.({preventDefault(){prevented=true;}});await tick();return prevented;};
 const visibility=async state=>{document.hidden=state!=='visible';document.visibilityState=state;for(const fn of docEvents.get('visibilitychange')??[])fn();await tick();};
 return{document,nodes,nav:nodes['customer-mobile-nav'],posts,pending,reply,click,visibility,imports:()=>imports,release:async()=>{assert.equal(typeof release,'function');release();await tick();},walletButton:()=>account.querySelector('[data-customer-wallet-panel]')?.querySelector('button'),links:()=>nodes['customer-mobile-nav'].children.map(n=>n.href),winEvents};
}
const THREE=['/','/#query','/login#portal-customer-account'];
const FOUR=['/','/#query','#customer-history-title','/login#portal-customer-account'];
const FIVE=['/','/#query','#customer-history-title','#customer-wallet-title','/login#portal-customer-account'];

test('both existing confirmed normal cards yield five ordered local controls without extra GET or data loads; focus headings',async()=>{
 const f=normalFixture();assert.equal(f.posts.length,1);await f.reply(200,S);
 assert.deepEqual(f.links(),FIVE);assert.equal(f.posts.length,1);assert.equal(f.imports(),1);
 const [res,wallet]=f.nav.children.slice(2,4);
 for(const [l,id] of [[res,'customer-history-title'],[wallet,'customer-wallet-title']]){
  assert.equal(await f.click(l),true);assert.equal(f.document.activeElement.id,id);
  assert.equal(f.document.activeElement.attributes.tabindex,'-1');
 }
 assert.equal(f.posts.length,1);
});
test('normal card feature gates remain exact; unavailable wallet does not become a guessed shortcut',async()=>{
 const without=normalFixture({history:false,wallet:false});await without.reply(200,S);assert.deepEqual(without.links(),THREE);assert.equal(without.posts.length,1);
 const historyOnly=normalFixture({wallet:false});await historyOnly.reply(200,S);assert.deepEqual(historyOnly.links(),FOUR);assert.equal(historyOnly.posts.length,1);
 const walletOnly=normalFixture({history:false});await walletOnly.reply(200,S);assert.deepEqual(walletOnly.links(),['/','/#query','#customer-wallet-title','/login#portal-customer-account']);assert.equal(walletOnly.posts.length,1);
});
test('delayed wallet appends only its link, never replaces map/search/account/reservation nodes or causes another fetch',async()=>{
 const f=normalFixture({deferWallet:true});await f.reply(200,S);assert.deepEqual(f.links(),FOUR);
 const previous=[...f.nav.children];await f.click(previous[2]);const focused=f.document.activeElement;
 await f.release();assert.deepEqual(f.links(),FIVE);assert.deepEqual(f.nav.children.filter(x=>x.href!=='#customer-wallet-title'),previous);
 assert.equal(f.document.activeElement,focused);assert.equal(f.posts.length,1);
});
test('late wallet import after visibility hide cannot reconnect stale shortcut; fresh verified session restores it',async()=>{
 const f=normalFixture({deferWallet:true});await f.reply(200,S);const stale=f.nav.children[2];await f.visibility('hidden');await f.release();
 assert.deepEqual(f.links(),[]);assert.equal(await f.click(stale),true);assert.notEqual(f.document.activeElement?.id,'customer-history-title');
 await f.visibility('visible');assert.equal(f.posts.length,2);await f.reply(200,S);assert.deepEqual(f.links(),FIVE);assert.equal(f.posts.length,2);
});
test('actual wallet controller 403 immediately removes only wallet shortcut; stale link cannot focus or request',async()=>{
 const f=normalFixture();await f.reply(200,S);const stale=f.nav.children[3],prev=[...f.nav.children];await f.click(f.walletButton());
 assert.equal(f.posts.at(-1).url,'/ui13/customer/sessions');await f.reply(200,S);assert.equal(f.posts.at(-1).url,'/ui13/customer/wallet');await f.reply(403,{});
 assert.deepEqual(f.links(),FOUR);assert.deepEqual(f.nav.children,prev.filter(x=>x!==stale));const count=f.posts.length;
 assert.equal(await f.click(stale),true);assert.notEqual(f.document.activeElement?.id,'customer-wallet-title');assert.equal(f.posts.length,count);
});
test('history 401 clears all actions and detached old links cannot focus any private panel',async()=>{
 const f=normalFixture();await f.reply(200,S);const stale=f.nav.children[2];await f.click(f.nodes['customer-history-reload']);
 assert.match(f.posts.at(-1).url,/^\/ui13\/customer\/reservation-history\?/);await f.reply(401,null);assert.deepEqual(f.links(),[]);
 assert.equal(await f.click(stale),true);assert.notEqual(f.document.activeElement?.id,'customer-history-title');
});
test('logout clears both local buttons before request and stale wallet/reservations cannot restore visibility',async()=>{
 const f=normalFixture();await f.reply(200,S);const locals=f.nav.children.slice(2,4);const out=f.click(f.nodes['customer-logout']);await tick();
 assert.equal(f.posts.at(-1).url,'/ui13/customer/signout');assert.deepEqual(f.links(),[]);
 for(const l of locals)assert.equal(await f.click(l),true);
 await f.reply(204);await out;assert.deepEqual(f.links(),[]);assert.equal(f.nodes['portal-customer-phone'].hidden,false);
});

test('late wallet 401 from retired proof cannot withdraw a newer confirmed wallet shortcut',async()=>{
 const f=normalFixture();await f.reply(200,S);const stale=f.nav.children[3];await f.click(f.walletButton());await f.reply(200,S);
 assert.equal(f.posts.at(-1).url,'/ui13/customer/wallet');await f.visibility('hidden');await f.visibility('visible');
 assert.equal(f.posts.at(-1).url,'/ui13/customer/sessions');await f.reply(200,S,1);assert.deepEqual(f.links(),FIVE);
 const latest=f.nav.children[3];assert.notEqual(latest,stale);await f.reply(401,{});assert.deepEqual(f.links(),FIVE);assert.equal(f.nav.children[3],latest);
 assert.equal(await f.click(stale),true);assert.notEqual(f.document.activeElement?.id,'customer-wallet-title');
 assert.equal(await f.click(latest),true);assert.equal(f.document.activeElement.id,'customer-wallet-title');assert.equal(f.posts.length,4);
});
