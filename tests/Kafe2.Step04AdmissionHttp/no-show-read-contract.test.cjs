"use strict";
const assert=require("node:assert/strict"),vm=require("node:vm"),fs=require("node:fs"),path=require("node:path"),crypto=require("node:crypto");
const source=fs.readFileSync(process.argv[2]||path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot/ui13-manager-no-show-refunds.js"),"utf8");
console.log("SOURCE_SHA256",crypto.createHash("sha256").update(source).digest("hex"));
const base="/ui13/organization/manager/no-show-refunds",prefix="manager-no-show-refunds",utc="2026-12-22T12:00:00+00:00";
const item=extra=>({branchName:"شعبه آزمون",state:0,openedUtc:utc,resolvedUtc:null,...extra});
const view=(cases=[item()],extra={})=>({cases,truncated:false,...extra});
const response=(status,body,redirected=false)=>({status,ok:status>=200&&status<300,redirected,json:async()=>body});
const deferred=()=>{let resolve;const promise=new Promise(r=>resolve=r);return{promise,resolve}};
const flush=()=>new Promise(r=>setImmediate(r));
class Target{constructor(){this.handlers={}}addEventListener(n,f){(this.handlers[n]??=[]).push(f)}removeEventListener(n,f){this.handlers[n]=(this.handlers[n]??[]).filter(x=>x!==f)}fire(n,e={}){for(const f of this.handlers[n]??[])f({preventDefault(){},...e})}}
class Element extends Target{
 constructor(tag,doc){super();this.tag=tag;this.doc=doc;this.children=[];this.parent=null;this.attrs={};this.hidden=false;this.disabled=false;this.value="";this._text="";this.id=""}
 setAttribute(k,v){this.attrs[k]=String(v);if(k==="hidden")this.hidden=true;if(k==="disabled")this.disabled=true;if(k==="id")this.id=String(v);if(k==="value")this.value=String(v)}
 append(...nodes){for(const node of nodes){node.remove();node.parent=this;this.children.push(node)}}
 remove(){if(this.parent){const p=this.parent;p.children=p.children.filter(n=>n!==this);this.parent=null}}
 replaceChildren(...nodes){for(const n of this.children)n.parent=null;this.children=[];this._text="";this.append(...nodes)}
 contains(node){return node===this||this.children.some(c=>c.contains(node))}
 get isConnected(){return this.doc.body?.contains(this)??false}
 get textContent(){return this._text+this.children.map(c=>c.textContent).join("")}set textContent(t){this.replaceChildren();this._text=String(t)}
 focus(){this.doc.activeElement=this}
 matches(s){if(s.startsWith("#"))return this.id===s.slice(1);return this.tag===s}
 querySelectorAll(s){return this.children.flatMap(c=>[...(c.matches(s)?[c]:[]),...c.querySelectorAll(s)])}
 querySelector(s){return this.querySelectorAll(s)[0]??null}
 reset(){for(const t of ["input","select"])for(const n of this.querySelectorAll(t))n.value=""}requestSubmit(){this.fire("submit")}
}
async function harness({role="manager",access=204}={}){
 const document=new Target(),window=new Target(),observers=[],calls=[],replies=[];
 document.hidden=false;document.createElement=t=>new Element(t,document);document.body=document.createElement("body");document.body.dataset={role};document.activeElement=document.body;
 const account=document.createElement("section"),logout=document.createElement("button");logout.setAttribute("id","portal-logout");document.body.append(account);account.append(logout);
 class MutationObserver{constructor(fn){this.fn=fn;this.observed=[];observers.push(this)}observe(target,options){this.observed.push({target,options})}disconnect(){this.observed=[]}}
 const mutation=(target,name)=>{for(const o of observers)if(o.observed.some(x=>x.target===target&&x.options.attributes&&(!x.options.attributeFilter||x.options.attributeFilter.includes(name))))o.fn([{target,attributeName:name}])};
 let unauthorized=0;replies.push([base+"/access",response(access)]);
 const fetch=async(url,options)=>{calls.push({url,options});const item=replies.shift();if(!item||url!==item[0])throw Error("unexpected "+url);return item[1]};
 const sandbox={document,window,MutationObserver,fetch,AbortController,URLSearchParams,Intl,Date};
 vm.runInNewContext(source.replace("export function mount(","function mount(")+"\n;globalThis.testMount=mount;",sandbox,{filename:"ui13-manager-no-show-refunds.js"});
 sandbox.testMount(account,()=>unauthorized++);await flush();
 const by=s=>account.querySelector("#"+prefix+"-"+s);
 return{document,window,account,logout,calls,replies,by,rows:()=>by("rows"),status:()=>by("status")?.textContent??"",unauthorized:()=>unauthorized,
 enqueue(...rs){replies.push(...rs)},async open(){by("open").fire("click");await flush()},async refresh(){by("refresh").fire("click");await flush()},async set(s,v){by(s).value=v;by(s).fire(s==="filter"?"change":"input");await flush()},async submit(){by("filters").fire("submit");await flush()},async role(r){document.body.dataset.role=r;mutation(document.body,"data-role");await flush()},async changeVisibility(){document.hidden=true;document.fire("visibilitychange");window.fire("pagehide");await flush()},async recheck(){mutation(account,"hidden");await flush()}};
}
let pass=0,fail=0;async function test(n,f){try{await f();pass++;console.log("PASS",n)}catch(e){fail++;console.log("FAIL",n,e.message.slice(0,600))}}
const malformed=[["private extra row data",view([item({customerId:"synthetic-private",amountRial:123})])],["private extra top-level field",view([item()],{privateReason:"synthetic-private"})],["truncated without full page",view([item()],{truncated:true})],["over 100 rows",view(Array.from({length:101},()=>item()))],["blank branch name",view([item({branchName:" "})])],["null openedUtc",view([item({openedUtc:null})])],["accepted without resolution",view([item({state:1})])],["pending with resolution",view([item({resolvedUtc:utc})])],["resolution before opened",view([item({state:2,resolvedUtc:"2026-12-21T12:00:00+00:00"})])]];
(async()=>{
 await test("role gate, valid read-only wire and literal branch",async()=>{const wrong=await harness({role:"owner"});assert.equal(wrong.calls.length,0);assert.ok(!wrong.by("open"));const h=await harness();h.enqueue([base,response(200,view([item({branchName:"<img src=x onerror=alert(1)>"}),item({state:1,resolvedUtc:utc})]))]);await h.open();assert.equal(h.rows().children.length,2);assert.match(h.rows().textContent,/<img/);assert.equal(h.rows().querySelectorAll("img").length,0);assert.equal(h.rows().querySelectorAll("button").length,0);for(const c of h.calls){assert.equal(c.options.method??"GET","GET");assert.equal(c.options.mode,"same-origin");assert.equal(c.options.redirect,"error");assert.equal(c.options.cache,"no-store");assert.equal("body"in c.options,false)}});
 await test("empty unfiltered and filtered zero vs service unavailable",async()=>{const h=await harness();h.enqueue([base,response(200,view([]))]);await h.open();assert.equal(h.rows().children.length,0);assert.match(h.status(),/درخواستی در محدودهٔ این حساب ثبت نشده/);await h.set("filter","accepted");h.enqueue([base+"?status=accepted",response(200,view([]))]);await h.submit();assert.match(h.status(),/با این فیلتر/);h.enqueue([base+"?status=accepted",response(503,{})]);await h.refresh();assert.equal(h.rows().children.length,0);assert.match(h.status(),/دریافت نشد/)});
 await test("malformed date local and mismatched filtered state denied",async()=>{const h=await harness();h.enqueue([base,response(200,view([]))]);await h.open();await h.set("from","۱۴۰۵/۰۱/۰۱");const n=h.calls.length;await h.submit();assert.equal(h.calls.length,n);assert.match(h.status(),/هر دو تاریخ شمسی/);await h.set("through","۱۴۰۵/۰۱/۰۲");await h.set("filter","accepted");await h.set("query","   Synthetic  ");const query=new URLSearchParams({status:"accepted",q:"Synthetic",from:"۱۴۰۵/۰۱/۰۱",through:"۱۴۰۵/۰۱/۰۲"});h.enqueue([base+"?"+query,response(200,view())]);await h.submit();assert.equal(h.rows().children.length,0);assert.match(h.status(),/دریافت نشد/)});
 await test("active 401 and 403 hide, session callback differs",async()=>{for(const s of [401,403]){const h=await harness();h.enqueue([base,response(s,{})]);await h.open();assert.ok(!h.by("open"));assert.equal(h.unauthorized(),s===401?1:0);assert.equal(h.document.activeElement,h.logout)}});
 await test("close clears and aborts delayed old request",async()=>{const h=await harness(),d=deferred();h.enqueue([base,d.promise]);await h.open();const old=h.calls[1].options.signal;await h.open();assert.equal(old.aborted,true);d.resolve(response(200,view()));await flush();assert.equal(h.rows().children.length,0);assert.equal(h.by("panel").hidden,true)});
 await test("exact successful 200 required for queue data",async()=>{const h=await harness();h.enqueue([base,response(206,view())]);await h.open();assert.equal(h.rows().children.length,0);assert.match(h.status(),/دریافت نشد/)});
 await test("strict private DTO, cap, state and timestamp contract",async()=>{const accepted=[];for(const[n,payload]of malformed){const h=await harness();h.enqueue([base,response(200,payload)]);await h.open();if(h.rows().children.length!==0||!/دریافت نشد/.test(h.status()))accepted.push(n)}assert.deepEqual(accepted,[],"accepted malformed payloads: "+accepted.join(", "))});
 await test("late private JSON after role loss cannot persist or display",async()=>{const h=await harness(),d=deferred();h.enqueue([base,{status:200,ok:true,redirected:false,json:()=>d.promise}]);await h.open();await h.role("marketer");d.resolve(view());await flush();assert.ok(!h.by("open"),"old queue nav survives role loss")});
 await test("pagehide/hidden clears old rows and rejects delayed reply",async()=>{const h=await harness();h.enqueue([base,response(200,view())]);await h.open();assert.equal(h.rows().children.length,1);const d=deferred();h.enqueue([base,d.promise]);await h.refresh();await h.changeVisibility();d.resolve(response(200,view()));await flush();assert.ok(!h.by("open"),"old queue nav survives pagehide")});
 await test("failed new access check removes previously mounted list",async()=>{const h=await harness();h.enqueue([base,response(200,view())]);await h.open();assert.equal(h.rows().children.length,1);h.enqueue([base+"/access",response(503,{})]);await h.recheck();assert.ok(!h.by("open"),"old queue nav survives failed access")});
 await test("valid full 100 row bounded page and explicit truncation",async()=>{const h=await harness();h.enqueue([base,response(200,view(Array.from({length:100},()=>item()),{truncated:true}))]);await h.open();assert.equal(h.rows().children.length,100);assert.match(h.status(),/۱۰۰ درخواست اول/)});
 await test("exact tick ordering across offsets accepts equal UTC and rejects preceding tick",async()=>{const h=await harness();h.enqueue([base,response(200,view([item({state:2,openedUtc:"2026-12-22T12:00:00.0000002+03:30",resolvedUtc:"2026-12-22T08:30:00.0000002Z"})]))]);await h.open();assert.equal(h.rows().children.length,1);h.enqueue([base,response(200,view([item({state:2,openedUtc:"2026-12-22T12:00:00.0000002+03:30",resolvedUtc:"2026-12-22T08:30:00.0000001Z"})]))]);await h.refresh();assert.equal(h.rows().children.length,0);assert.match(h.status(),/دریافت نشد/)});
 await test("fresh exact access reopens after suspended page but never old list",async()=>{const h=await harness();h.enqueue([base,response(200,view())]);await h.open();await h.changeVisibility();assert.ok(!h.by("open"));h.document.hidden=false;h.enqueue([base+"/access",response(204)]);h.window.fire("pageshow");await flush();assert.ok(h.by("open"));assert.equal(h.by("panel").hidden,true);assert.equal(h.rows().children.length,0);h.enqueue([base,response(200,view([]))]);await h.open();assert.match(h.status(),/درخواستی در محدوده/)});
 console.log("TOTAL",pass+fail,"PASS",pass,"FAIL",fail);if(fail)process.exitCode=1;
})().catch(e=>{console.error(e);process.exitCode=2});
