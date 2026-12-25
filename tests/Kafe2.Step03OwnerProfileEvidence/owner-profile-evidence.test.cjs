'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot/ui13-owner-invitation.js'),'utf8');
const script=new vm.Script(src.replace('export function attachOwnerInvitation','function attachOwnerInvitation'),{filename:'ui13-owner-invitation.js'});
const A='11111111-1111-4111-8111-111111111111',B='22222222-2222-4222-8222-222222222222';
const flush=()=>new Promise(resolve=>setImmediate(resolve));
function fixture(){
 class El{
  constructor(tag){this.tag=tag;this.children=[];this.handlers={};this.hidden=false;this.disabled=false;this.value='';this.textContent='';this.open=false;}
  append(...items){this.children.push(...items);}
  after(node){this.sibling=node;}
  replaceChildren(...items){this.children=items;}
  setAttribute(){}
  addEventListener(name,fn){this.handlers[name]=fn;}
  reset(){for(const x of this.walk())if(x.tag==='input'||x.tag==='textarea')x.value='';}
  *walk(){yield this;for(const c of this.children)if(c instanceof El)yield* c.walk();}
 }
 const account=new El('section');account.hidden=true;const normal=new El('form');
 const windowHandlers={},requests=[],pending=[];
 const context=vm.createContext({document:{body:{dataset:{role:'owner'}},createElement:t=>new El(t),getElementById:id=>id==='portal-account'?account:normal},
  window:{addEventListener:(k,v)=>windowHandlers[k]=v,removeEventListener(){}},
  MutationObserver:class{observe(){}disconnect(){}},AbortController,
  localStorage:{setItem(){throw Error('unexpected storage');}},sessionStorage:{setItem(){throw Error('unexpected storage');}},
  fetch:(url,opts)=>{requests.push({url,opts});return new Promise(resolve=>pending.push(resolve));}});
 script.runInContext(context);
 const details=normal.sibling,all=()=>[...details.walk()],node=id=>all().find(x=>x.id===id);
 const forms=()=>all().filter(x=>x.tag==='form');
 const status=()=>details.children[2].textContent;
 const reply=(status,data)=>{assert.ok(pending.length);pending.shift()({status,ok:status>=200&&status<300,json:async()=>data});};
 async function open(data){details.open=true;details.handlers.toggle();assert.equal(requests.at(-1).url,'/api/discovery/cafe-enrollment/profile');reply(data?200:401,data);await flush();}
 function submit(){return forms()[1].handlers.submit({preventDefault(){}});}
 function fill(){node('owner-invite-name').value='Synthetic owner';node('owner-invite-phone').value='+12025550183';node('owner-invite-description').value='Synthetic note';}
 return{details,all,node,forms,status,reply,open,submit,fill,requests,windowHandlers};
}
const profile=(branchId=A,profileEvidence='proof-A')=>({branchId,cafeName:'Synthetic cafe',ownerName:null,contactPhone:null,description:null,profileEvidence});
test('valid displayed proof is sent exactly once with no branch selector or storage',async()=>{
 const f=fixture();await f.open(profile());assert.equal(f.forms()[1].hidden,false);f.fill();const p=f.submit();
 const sent=JSON.parse(f.requests.at(-1).opts.body);assert.deepEqual(sent,{ownerName:'Synthetic owner',contactPhone:'+12025550183',description:'Synthetic note',profileEvidence:'proof-A'});
 assert.equal(f.requests.at(-1).opts.cache,'no-store');f.reply(200,{saved:true});await p;
 assert.match(f.status(),/ذخیره شد/);assert.equal(f.forms()[1].hidden,false);
});
test('missing or malformed evidence never displays writable profile',async()=>{
 for(const bad of [null,'','bad\n','bad+','x'.repeat(513)]){
  const f=fixture();await f.open(profile(A,bad));assert.equal(f.forms()[1].hidden,true);assert.equal(f.forms()[0].hidden,false);
  const count=f.requests.length;await f.submit();assert.equal(f.requests.length,count);
 }
});
test('actual 409 clears stale form and never auto-reads another session',async()=>{
 const f=fixture();await f.open(profile());f.fill();const p=f.submit();const count=f.requests.length;
 f.reply(409);await p;assert.equal(f.requests.length,count);assert.equal(f.forms()[1].hidden,true);assert.equal(f.forms()[0].hidden,false);
 assert.equal(f.node('owner-invite-description').value,'');assert.equal(f.node('owner-invite-name').value,'');
 assert.match(f.status(),/نشست این پرونده تغییر کرده/);await f.submit();assert.equal(f.requests.length,count);
});
test('explicit new login uses only newly observed B evidence',async()=>{
 const f=fixture();await f.open(profile());f.fill();const p=f.submit();f.reply(409);await p;
 f.node('owner-invite-login').value='synthetic-b';f.node('owner-invite-password').value='Synthetic-only-password';
 const signin=f.forms()[0].handlers.submit({preventDefault(){}});f.reply(200,{branchId:B});await flush();
 f.reply(200,profile(B,'proof-B'));await signin;f.fill();const save=f.submit();
 assert.equal(JSON.parse(f.requests.at(-1).opts.body).profileEvidence,'proof-B');f.reply(200,{saved:true});await save;
});
test('pagehide aborts in-flight save and cannot reuse cleared proof',async()=>{
 const f=fixture();await f.open(profile());f.fill();const p=f.submit();const sent=f.requests.at(-1);
 f.windowHandlers.pagehide();assert.equal(sent.opts.signal.aborted,true);f.reply(200,{saved:true});await p;
 assert.equal(f.forms()[1].hidden,true);const count=f.requests.length;await f.submit();assert.equal(f.requests.length,count);
});
