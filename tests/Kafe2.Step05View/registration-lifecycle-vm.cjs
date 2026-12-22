"use strict";
// Dependency-free unit fixture. Runs exact production ES module in node:vm, not a browser.
// Fake DOM and intentionally non-canceling asynchronous fetch model only the JS lifecycle.
const assert=require("node:assert/strict"),vm=require("node:vm"),fs=require("node:fs"),path=require("node:path"),crypto=require("node:crypto");
const source=fs.readFileSync(path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot/ui13-marketer-registration.js"),"utf8");
const id="11111111-1111-4111-8111-111111111111",branch="33333333-3333-4333-8333-333333333333";
const cityData=(name="بوشهر",truncated=false)=>({cities:[{id,name}],truncated});
const pending={branchId:branch,state:"pending",replay:false};
const tick=()=>new Promise(resolve=>setImmediate(resolve));
async function flush(){for(let i=0;i<5;i++)await tick();}
async function until(test,label){for(let i=0;i<30;i++){if(test())return;await tick();}assert.fail(label);}
function fixture(role,gate,hidden){
 const observers=new Set(),requests=[],allElements=[];
 let body;
 class FakeElement {
  constructor(tag){this.tagName=tag.toUpperCase();this.children=[];this.parent=null;this.dataset={};this.handlers=new Map();this.attributes=new Map();this._text="";this._value="";this._hidden=false;this._open=false;this.checked=false;this.disabled=false;allElements.push(this);}
  set hidden(value){value=!!value;if(this._hidden===value)return;this._hidden=value;for(const o of observers)if(o.active&&o.target===this&&o.filter.includes("hidden"))queueMicrotask(()=>{if(o.active)o.callback([{attributeName:"hidden",target:this}]);});}
  get hidden(){return this._hidden;}
  set open(value){value=!!value;if(this._open===value)return;this._open=value;if(this.tagName==="DETAILS")queueMicrotask(()=>this.emit("toggle"));}
  get open(){return this._open;}
  set textContent(value){this._text=String(value);this.children=[];}
  get textContent(){return this._text+this.children.map(c=>typeof c==="string"?c:c.textContent).join("");}
  set value(value){this._value=String(value);}
  get value(){return this._value;}
  append(...children){for(const c of children){if(typeof c==="object")c.parent=this;this.children.push(c);}}
  replaceChildren(...children){for(const c of this.children)if(typeof c==="object")c.parent=null;this.children=[];this._text="";this.append(...children);if(this.tagName==="SELECT")this._value=typeof children[0]==="object"?children[0].value:"";}
  remove(){if(this.parent){this.parent.children=this.parent.children.filter(c=>c!==this);this.parent=null;}}
  setAttribute(n,v){this.attributes.set(n,String(v));}
  addEventListener(name,fn){if(!this.handlers.has(name))this.handlers.set(name,[]);this.handlers.get(name).push(fn);}
  removeEventListener(name,fn){this.handlers.set(name,(this.handlers.get(name)||[]).filter(f=>f!==fn));}
  emit(name,event={preventDefault(){}}){const fns=this.handlers.get(name)||[];return Promise.all(fns.map(fn=>fn(event)));}
  focus(){}
  showModal(){this.open=true;}
  close(){this.open=false;void this.emit("close");}
  descendants(){return [this,...this.children.flatMap(n=>typeof n==="object"?n.descendants():[])];}
  reset(){for(const el of this.descendants()){if(el.tagName==="INPUT"){el._value="";el.checked=false;}if(el.tagName==="SELECT")el.value=el.children[0]?.value??"";}}
 }
 class FakeObserver {
  constructor(callback){this.callback=callback;this.active=false;}
  observe(target,opts){this.target=target;this.filter=opts.attributeFilter||[];this.active=true;observers.add(this);}
  disconnect(){this.active=false;observers.delete(this);}
 }
 body=new FakeElement("body");body.dataset.role=role;body.dataset.pendingOwnerOnboarding=gate;
 const account=new FakeElement("section");account.id="portal-account";account.hidden=hidden;body.append(account);
 const win=new FakeElement("window");
 const document={body,createElement:t=>new FakeElement(t),getElementById:id=>body.descendants().find(n=>n.id===id)||null};
 // Deliberately deliver old responses even when AbortController's signal is already aborted.
 // Real fetch commonly rejects on abort; testing the generation and active guards is stronger.
 const fetch=(url,options={})=>new Promise(resolve=>requests.push({url,options,resolve}));
 const context=vm.createContext({document,window:win,HTMLElement:FakeElement,MutationObserver:FakeObserver,fetch,AbortController,crypto:{randomUUID:()=>crypto.randomUUID()},Intl});
 const mod=new vm.SourceTextModule(source,{context});
 const byId=id=>document.getElementById(id);
 const panel=()=>byId("marketer-registration");
 const field=k=>byId("registration-"+k);
 const status=()=>panel()?.descendants().find(n=>n.attributes.get("role")==="status")?.textContent;
 const button=label=>panel()?.descendants().find(n=>n.tagName==="BUTTON"&&n.textContent===label);
 const click=label=>{const b=button(label);assert.ok(b,label);assert.equal(b.disabled,false,label);return b.onclick?.();};
 const open=()=>{assert.ok(panel());panel().open=true;};
 const close=()=>{assert.ok(panel());panel().open=false;};
 const answer=(i,data,status=200)=>{assert.ok(requests[i],"missing request "+i);requests[i].resolve({ok:status>=200&&status<300,status,json:async()=>data});};
 async function setup(){await mod.link(()=>{throw Error("unexpected import");});await mod.evaluate();await flush();}
 function complete(secret){
   field("city").value=id;field("name").value="کافه آزمون";field("address").value="نشانی نمونه";
   field("latitude").value="۲۸٫۹۱";field("longitude").value="۵۰٫۸۵";
   click("مرحلهٔ بعد");field("login").value="owner-fixture";field("password").value=secret;click("بازبینی");
   assert.match(panel().textContent,/نام کاربری owner-fixture/);
   assert.equal(panel().textContent.includes(secret),false);
   const form=panel().descendants().find(n=>n.tagName==="FORM");form.descendants().find(n=>n.type==="checkbox").checked=true;
   return form;
 }
 return {setup,account,requests,panel,field,status,button,click,open,close,answer,complete,flush};
}
(async()=>{
 for(const [role,gate] of [["manager","true"],["marketer","false"]]){
   const f=fixture(role,gate,false);await f.setup();assert.equal(f.panel(),null);assert.equal(f.requests.length,0);
 }
 const f=fixture("marketer","true",true);await f.setup();assert.equal(f.panel(),null);
 f.account.hidden=false;await until(()=>!!f.panel(),"gate did not mount");assert.equal(f.requests.length,0);
 f.open();await until(()=>f.requests.length===1,"city fetch absent");const oldPanel=f.panel(),oldCity=f.field("city");
 f.account.hidden=true;await until(()=>!f.panel(),"old panel not removed");assert.equal(f.requests[0].options.signal.aborted,true);
 f.account.hidden=false;await until(()=>!!f.panel(),"remount absent");f.open();await until(()=>f.requests.length===2,"new city fetch absent");
 f.answer(1,{cities:[],truncated:false});await until(()=>f.status()==="برای این حساب شهر مجازی ثبت نشده است.","empty not shown");
 f.answer(0,cityData("شهر قدیمی"));await flush();
 assert.equal(f.status(),"برای این حساب شهر مجازی ثبت نشده است.");assert.equal(f.field("city").children.length,0);assert.equal(oldCity.children.length,0);assert.equal(oldPanel.parent,null);
 f.close();await flush();f.open();await until(()=>f.requests.length===3,"cap fetch absent");
 const list=Array.from({length:100},(_,i)=>({id:"11111111-1111-4111-8111-"+(i+1).toString(16).padStart(12,"0"),name:"شهر "+(i+1)}));
 f.answer(2,{cities:list,truncated:true});await until(()=>f.field("city").children.length===101,"valid cap not rendered");assert.match(f.status(),/۱۰۰ شهر/);
 f.close();await flush();f.open();await until(()=>f.requests.length===4,"overflow fetch absent");f.answer(3,{cities:[...list,{id,name:"overflow"}],truncated:true});await until(()=>f.status()==="دریافت شهرها ممکن نشد.","overflow accepted");
 f.click("دریافت دوبارهٔ شهرها");await until(()=>f.requests.length===5,"retry fetch absent");
 f.answer(4,{cities:[{id:id.slice(0,-1)+"a",name:"یک"},{id:id.slice(0,-1)+"A",name:"دو"}],truncated:false});await until(()=>f.status()==="دریافت شهرها ممکن نشد.","case-fold duplicate accepted");assert.equal(f.field("city").children.length,0);
 f.click("دریافت دوبارهٔ شهرها");await until(()=>f.requests.length===6,"city reload absent");f.answer(5,cityData());await until(()=>f.field("city").children.length===2,"new city absent");
 const secret="Synthetic-Only-Fixture-A",oldPassword=f.field("password"),first=f.complete(secret);
 // Test actually passes through the production submit event listener.
 void first.emit("submit");await until(()=>f.requests.length===7,"post absent");const req1=JSON.parse(f.requests[6].options.body);
 assert.equal(req1.ownerPassword,secret);assert.equal(req1.latitude,28.91);assert.equal(req1.longitude,50.85);assert.equal(oldPassword.value,"");assert.equal(f.field("retry-password").value,"");
 f.account.hidden=true;await until(()=>!f.panel(),"post-time panel not removed");assert.equal(f.requests[6].options.signal.aborted,true);
 f.account.hidden=false;await until(()=>!!f.panel(),"second remount absent");f.open();await until(()=>f.requests.length===8,"fresh city request absent");
 f.answer(7,cityData());await until(()=>f.field("city").children.length===2,"fresh cities absent");f.answer(6,pending);await flush();
 assert.notEqual(f.status(),"پروندهٔ اولیه ثبت شد؛ در انتظار تکمیل مالک و تأیید مدیر است.");assert.equal(f.field("name").value,"");assert.equal(oldPassword.value,"");assert.equal(f.field("password").value,"");assert.equal(f.field("retry-password").value,"");
 const second=f.complete("Synthetic-Only-Fixture-B");void second.emit("submit");await until(()=>f.requests.length===9,"fresh post absent");const req2=JSON.parse(f.requests[8].options.body);assert.notEqual(req1.requestId,req2.requestId);
 f.answer(8,pending);await until(()=>f.status()==="پروندهٔ اولیه ثبت شد؛ در انتظار تکمیل مالک و تأیید مدیر است.","fresh acceptance not shown");assert.equal(f.field("password").value,"");assert.equal(f.field("retry-password").value,"");
 assert.deepEqual(f.requests.map(r=>r.options.method||"GET"),["GET","GET","GET","GET","GET","GET","POST","GET","POST"]);
 console.log("PASS Step05 JS VM lifecycle: release gate, role isolation, delayed city/post after disposal, 100/101/empty/duplicate city handling, Persian coordinates, secret reset, independent request IDs (fake DOM, no browser/SQL)");
})().catch(err=>{console.error(err.stack);process.exitCode=1;});

