'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const root=path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot');
const src=fs.readFileSync(path.join(root,'ui13-organization.js'),'utf8'),nav=fs.readFileSync(path.join(root,'ui13-step09-mobile-nav.mjs'),'utf8');
const start=src.indexOf('    // NORMAL_ORGANIZATION_NAV_BEGIN'),end=src.indexOf('    // NORMAL_ORGANIZATION_NAV_END');
assert.ok(start>=0&&end>start,'candidate helper not found');
const helper=src.slice(start,end);
assert.equal((helper.match(/import\("\/ui13-step09-mobile-nav\.mjs"\)/g)||[]).length,1);
const S={sessions:[{isCurrent:true,issuedUtc:'2026-12-23T00:00:00Z',expiresUtc:'2026-12-23T08:00:00Z'}]};
function fixture(role='manager',initialOrganizationOnly=false,defer=false){
 class El{
  constructor(tag='div'){this.tag=tag;this.children=[];this.hidden=false;this.disabled=false;this.events=new Map();this.attributes={};this.textContent='';}
  append(...nodes){this.children.push(...nodes);}
  replaceChildren(...nodes){this.children=nodes;}
  insertBefore(el){this.children.push(el);}
  setAttribute(k,v){this.attributes[k]=String(v);}
  addEventListener(k,v){this.events.set(k,v);}
  focus(){this.focused=true;}
  click(){this.clicked=true;}
 }
 const nodes=Object.fromEntries(['portal-account-title','portal-branches-title','manager-report-title'].map(id=>[id,new El()]));
 const document={body:{dataset:{role}},hidden:false,createElement:t=>new El(t)};
 const account=new El(),branches=new El(),reportNav=new El(),reportOpen=new El('button'),reportPanel=new El();
 reportPanel.hidden=true;let imports=0,release,ctx;
 const ctxObj={document,account,branches,reportNav,reportOpen,reportPanel,initialOrganizationOnly,api:'/ui13/organization/'+role,by:id=>nodes[id],
  fetch:()=>{throw Error('direct network forbidden');},loadNavModule:()=>{imports++;return defer?new Promise(r=>release=()=>r(ctx.navigationModule)):Promise.resolve(ctx.navigationModule);}};
 ctx=vm.createContext(ctxObj);
 new vm.Script(nav.replace('export function createMobileNavigation','function createMobileNavigation')+'\nglobalThis.navigationModule={createMobileNavigation};').runInContext(ctx);
 new vm.Script(helper.replace('import("/ui13-step09-mobile-nav.mjs")','loadNavModule()')+'\nglobalThis.clear=clearOrganizationNavigation;globalThis.render=renderOrganizationNavigation;globalThis.denied=onOrganizationReportDenied;').runInContext(ctx);
 const read=allowed=>ctx.render(ctx.clear(),S,allowed),links=()=>account.children[0]?.children??[];
 function click(link){let prevented=false;link.events.get('click')({preventDefault(){prevented=true;}});return prevented;}
 return{document,account,branches,reportNav,reportOpen,reportPanel,nodes,ctx,read,links,click,imports:()=>imports,release:()=>release()};
}
test('initial-only never creates nav or imports module even with valid receipt',async()=>{const f=fixture('manager',true);await f.read(true);assert.equal(f.account.children.length,0);assert.equal(f.imports(),0);});
test('normal role entries limited by the actual successful probe, account always local',async()=>{for(const role of ['manager','marketer','owner'])for(const allowed of [true,false]){const f=fixture(role);await f.read(allowed);const links=f.links();const home=role==='manager'?'/admin/login':role==='marketer'?'/marketer/login':'/owner/login';const href=role==='manager'?home+'#manager-report-open':home+'#portal-branches';assert.deepEqual(links.map(a=>a.href),role==='marketer'||!allowed?[home+'#portal-account']:[href,home+'#portal-account']);assert.equal(f.click(links.at(-1)),true);assert.equal(f.nodes['portal-account-title'].focused,true);}});
test('normal manager report and owner branches use existing control, no link navigation after scope loss',async()=>{const m=fixture();await m.read(true);const report=m.links()[0];assert.equal(m.click(report),true);assert.equal(m.reportOpen.clicked,true);m.reportOpen.clicked=false;m.reportNav.hidden=true;assert.equal(m.click(report),true);assert.equal(m.reportOpen.clicked,false);const o=fixture('owner');await o.read(true);assert.equal(o.click(o.links()[0]),true);assert.equal(o.nodes['portal-branches-title'].focused,true);});
test('ambiguous session cannot import or render; rejected probe never promoted by target href',async()=>{const f=fixture();await f.ctx.render(f.ctx.clear(),{sessions:[...S.sessions,...S.sessions]},true);assert.equal(f.imports(),0);assert.equal(f.account.children.length,0);await f.read(false);assert.equal(f.links().length,1);});
test('clear before late import blocks mount; old links after clearing cannot act',async()=>{const f=fixture('owner',false,true);const p=f.read(true);f.ctx.clear();f.release();await p;assert.equal(f.account.children.length,0);const g=fixture('owner');await g.read(true);const stale=g.links()[0];g.ctx.clear();assert.equal(g.click(stale),true);assert.equal(g.nodes['portal-branches-title'].focused,undefined);assert.equal(g.account.children[0].hidden,true);});
test('full manager denial invalidates pending module import; partial denial does not revoke all nav',async()=>{const f=fixture('manager',false,true);const p=f.read(true);f.ctx.denied({detail:'all'});f.release();await p;assert.equal(f.account.children.length,0);const g=fixture('manager');await g.read(true);g.ctx.denied({detail:'finance'});assert.equal(g.links().length,2);g.ctx.denied({detail:'all'});assert.equal(g.links().length,0);});
test('probe visibility rechecked after import, not merely earlier successful receipt',async()=>{for(const role of ['owner','manager']){const f=fixture(role,false,true);const p=f.read(true);if(role==='owner')f.branches.hidden=true;else f.reportNav.hidden=true;f.release();await p;assert.equal(f.links().length,1);assert.match(f.links()[0].href,/#portal-account$/);}});
function lifecycleFixture(role='manager'){
 const extract=(begin,end)=>{const a=src.indexOf(begin),b=src.indexOf(end,a+begin.length);assert.ok(a>=0&&b>a);return src.slice(a,b);};
 // Exact candidate read/resume/report functions; minimal surrounding existing portal stubs.
 const read=extract('    async function read(resumeOnly=false){','    // Actual ASP.NET DateTimeOffset serializer');
 const invalidate=extract('    function invalidateNormalSessionRead(){','    function clearOrganizationNavigation(){');
 const denied=extract('    function onOrganizationReportDenied(event){','    async function renderOrganizationNavigation(');
 const suspend=extract('    function suspendOwnerNotices(){','    function resumeOwnerNotices(){');
 const report=extract('    async function readManagerReportAccess(){','    if(orgNavEnabled&&orgNavRole==="manager")window.addEventListener');
 const resume=extract('    function resumeOwnerNotices(){','    window.addEventListener("pagehide",suspendOwnerNotices)');
 const pending=[],calls=[],events=[],counters={regions:0,gateway:0,assignments:0,alternate:0,notices:0,closed:0,reportClosed:0,rendered:0};
 const element=()=>({hidden:false,disabled:false,textContent:'',replaceChildren(){},focus(){}});
 const account=element(),form=element(),recovery=element(),list=element(),revoke=element(),retrySession=element(),branches=element(),reportNav=element(),status=element();
 let ctx;const win={KafeManagerAssignments:{refresh(){counters.assignments++;}},dispatchEvent(e){events.push(e);ctx.denied(e);}};
 const nodes=new Map();
 ctx=vm.createContext({document:{hidden:false,body:{dataset:{role}},createElement:()=>element()},account,form,recovery,list,revoke,retrySession,branches,reportNav,status,window:win,
  counters,calls,pending,events,api:'/ui13/organization/'+role,initialOrganizationOnly:false,orgNavEnabled:true,orgNavRole:role,
  time:{format:()=>''},by:id=>{if(!nodes.has(id))nodes.set(id,element());return nodes.get(id);},CustomEvent:class{constructor(type,options){this.type=type;this.detail=options.detail;}},
  fetch:(url,opts)=>{calls.push(url);return new Promise((resolve,reject)=>pending.push({resolve,reject}));},queueMicrotask,
  loadRegions:()=>{counters.regions++;},readGateway:()=>{counters.gateway++;},readAlternateRoles:async()=>{counters.alternate++;},
  clearOwnerNotices:()=>0,confirmOwnerNotices:()=>{counters.notices++;},readInitialSessionReceipt:()=>{throw Error('no initial path');}});
 new vm.Script(`
 let initialReadRevision=0,initialActionEvidence=null,initialSuspended=false,orgNavReadActive=0,normalSessionEpoch=0,
     orgNavRevision=0,orgNavResume=false,orgNavOwnProbeDenial=null,ownerNoticeEnabled=false,ownerNoticeResume=false,pending=false,reportGeneration=0,reportAccessGeneration=0,branchGeneration=0;
 function clearOrganizationNavigation(){return ++orgNavRevision;}
 function closed(){invalidateNormalSessionRead();clearOrganizationNavigation();account.hidden=true;counters.closed++;}
 function closeManagerReport(){reportGeneration++;reportAccessGeneration++;reportNav.hidden=true;counters.reportClosed++;}
 async function readOwnerBranches(){if(orgNavRole!=="owner")return;const generation=++branchGeneration;return await globalThis.ownerProbe(generation);}
 function renderOrganizationNavigation(ticket,payload,allowed){if(ticket===orgNavRevision){counters.rendered++;counters.lastAllowed=allowed;}}
 `+invalidate+'\n'+denied+'\n'+suspend+'\n'+read+'\n'+report+'\n'+resume+`
 globalThis.read=read;globalThis.report=readManagerReportAccess;globalThis.denied=onOrganizationReportDenied;globalThis.suspend=()=>{document.hidden=true;suspendOwnerNotices();};globalThis.show=()=>{document.hidden=false;resumeOwnerNotices();};globalThis.invalidate=invalidateNormalSessionRead;globalThis.resume=()=>{orgNavResume=true;resumeOwnerNotices();};globalThis.resumeAgain=resumeOwnerNotices;
 globalThis.setOwnerProbe=fn=>globalThis.ownerProbe=fn;
 `).runInContext(ctx);
 // Use captured external queue; lexical portal pending flag intentionally tracks action lifecycle.
 const tick=()=>new Promise(r=>setImmediate(r));
 async function reply(index,status,value){const p=pending.splice(index,1)[0];assert.ok(p);p.resolve({status,ok:status>=200&&status<300,redirected:false,json:async()=>value});await tick();}
 async function fail(index){const p=pending.splice(index,1)[0];assert.ok(p);p.reject(Error('synthetic error'));await tick();}
 const initial={...S,lastSuccessfulLoginUtc:'2026-12-23T00:00:00Z'};
 return{ctx,account,branches,reportNav,pending,calls,counters,events,reply,fail,initial,tick};
}
test('out-of-order report access old denial/error cannot hide newer success',async()=>{for(const late of ['deny','error']){const f=lifecycleFixture();const a=f.ctx.report(),b=f.ctx.report();await f.reply(1,204);assert.equal(await b,true);assert.equal(f.reportNav.hidden,false);if(late==='deny')await f.reply(0,403);else await f.fail(0);assert.equal(await a,false);assert.equal(f.reportNav.hidden,false);assert.equal(f.counters.reportClosed,0);assert.equal(f.events.length,0);}});
test('normal read invalidation after request and after deferred JSON blocks stale DOM, newer read wins',async()=>{const f=lifecycleFixture();f.account.hidden=true;let oldJSON;const p=f.ctx.read(true);const old=f.pending.shift();old.resolve({status:200,ok:true,redirected:false,json:()=>new Promise(r=>oldJSON=r)});await f.tick();assert.equal(typeof oldJSON,'function');f.ctx.invalidate();oldJSON(f.initial);assert.equal(await p,false);assert.equal(f.account.hidden,true);assert.equal(f.counters.notices,0);const a=f.ctx.read(true),b=f.ctx.read(true);await f.reply(1,200,f.initial);assert.equal(await b,true);await f.reply(1,204);await f.reply(0,401);assert.equal(await a,false);assert.equal(f.account.hidden,false);assert.equal(f.counters.closed,0);});
test('resume-only read one session and manager scope probe, no unrelated manager refetch; concurrent resume queues once',async()=>{const f=lifecycleFixture();f.ctx.resume();f.ctx.resumeAgain();assert.deepEqual(f.calls,['/ui13/organization/manager/sessions']);await f.reply(0,200,f.initial);assert.equal(f.calls[1],'/ui13/organization/manager/reports/access');f.ctx.resumeAgain();await f.reply(0,204);assert.equal(f.counters.regions,0);assert.equal(f.counters.gateway,0);assert.equal(f.counters.assignments,0);assert.equal(f.counters.alternate,0);assert.equal(f.calls.length,2);});
test('old owner branch failure after newer successful read does not hide current branches',async()=>{const f=lifecycleFixture('owner');let oldReject,newResolve;let count=0;f.ctx.setOwnerProbe(()=>new Promise((resolve,reject)=>{if(count++===0)oldReject=reject;else newResolve=resolve;}));const a=f.ctx.read(true);await f.reply(0,200,f.initial);assert.equal(await a,true);const b=f.ctx.read(true);await f.reply(0,200,f.initial);assert.equal(await b,true);f.branches.hidden=false;newResolve(true);await f.tick();oldReject(Error('old owner branch error'));await f.tick();assert.equal(f.branches.hidden,false);});
test('normal first read while account hidden survives hide-before-receipt and revalidates once on show',async()=>{const f=lifecycleFixture();f.account.hidden=true;const first=f.ctx.read(true);assert.deepEqual(f.calls,['/ui13/organization/manager/sessions']);f.ctx.suspend();await f.reply(0,200,f.initial);assert.equal(await first,true);assert.equal(f.account.hidden,false);assert.equal(f.calls.length,1);assert.equal(f.counters.rendered,0);f.ctx.show();assert.deepEqual(f.calls,['/ui13/organization/manager/sessions','/ui13/organization/manager/sessions']);await f.reply(0,200,f.initial);assert.equal(f.calls[2],'/ui13/organization/manager/reports/access');await f.reply(0,204);assert.equal(f.counters.rendered,1);assert.equal(f.counters.lastAllowed,true);assert.equal(f.calls.length,3);});
test('manager session with own report access denied still produces account-only receipt and preserves layout event',async()=>{const f=lifecycleFixture();const first=f.ctx.read(true);await f.reply(0,200,f.initial);assert.equal(await first,true);await f.reply(0,403);assert.equal(f.reportNav.hidden,true);assert.equal(f.counters.rendered,1);assert.equal(f.counters.lastAllowed,false);assert.equal(f.events.length,1);assert.equal(f.events[0].detail,'all');assert.equal(f.calls.length,2);const g=fixture('manager');await g.read(false);assert.equal(g.links().length,1);assert.match(g.links()[0].href,/#portal-account$/);});
test('manager report 401 after session200 invalidates nav, unlike permission-only 403',async()=>{const f=lifecycleFixture();const first=f.ctx.read(true);await f.reply(0,200,f.initial);assert.equal(await first,true);await f.reply(0,401);assert.equal(f.reportNav.hidden,true);assert.equal(f.counters.rendered,0);assert.equal(f.events.length,1);assert.equal(f.events[0].detail,'all');});
test('owner branch 401 clears nav only if generation is current, 403 does not erase account navigation',async()=>{const a=src.indexOf('    async function readOwnerBranches(){'),b=src.indexOf('    const alternate=',a);assert.ok(a>=0&&b>a);const read=src.slice(a,b);
 for(const status of [401,403]){const account={hidden:false},branches={hidden:false};const calls=[];let cleared=0;const ctx=vm.createContext({document:{body:{dataset:{role:'owner'}}},account,branches,initialOrganizationOnly:false,api:'/ui13/organization/owner',clearOrganizationNavigation:()=>cleared++,fetch:async(url)=>{calls.push(url);return {status,ok:false};}});new vm.Script('let branchGeneration=0;\n'+read+'\nglobalThis.read=readOwnerBranches;').runInContext(ctx);await ctx.read();assert.equal(branches.hidden,true);assert.equal(cleared,status===401?1:0);assert.deepEqual(calls,['/ui13/organization/owner/branches']);}
 const account={hidden:false},branches={hidden:false};let resolve,cleared=0;const ctx=vm.createContext({document:{body:{dataset:{role:'owner'}}},account,branches,initialOrganizationOnly:false,api:'/ui13/organization/owner',clearOrganizationNavigation:()=>cleared++,fetch:()=>new Promise(r=>resolve=r)});new vm.Script('let branchGeneration=0;\n'+read+'\nglobalThis.read=readOwnerBranches;globalThis.invalidate=()=>branchGeneration++;').runInContext(ctx);const p=ctx.read();ctx.invalidate();resolve({status:401,ok:false});await p;assert.equal(cleared,0);assert.equal(branches.hidden,false);});
