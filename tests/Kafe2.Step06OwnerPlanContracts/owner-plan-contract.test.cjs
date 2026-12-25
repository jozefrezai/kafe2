'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot/ui13-owner-plan-readonly.js'),'utf8');
assert.equal((src.match(/export (?:async )?function /g)||[]).length,3);
const script=new vm.Script(src.replace(/export ((?:async )?function )/g,'$1')+'\nglobalThis.direct=mountOwnerRestaurantPlan;globalThis.picker=mountOwnerRestaurantHallPicker;globalThis.unmount=unmountOwnerRestaurantPlan;', {filename:'ui13-owner-plan-readonly.js'});
const B='abcdefab-1111-4111-8111-111111111111', H='22222222-2222-4222-8222-222222222222', F='abcdefac-3333-4333-8333-333333333333', S='abcdefad-4444-4444-8444-444444444444';
const BASE='/ui13/organization/owner/branches/'+B;
const floor={floorId:F,label:'Synthetic floor',level:0,widthMm:1000,heightMm:1000},seat={seatId:S,label:'Synthetic seat',capacity:2,widthMm:300,depthMm:400},placement={floorId:F,seatId:S,xMm:500,yMm:500,rotationDegrees:45};
const plan={hallLabel:'Synthetic hall',latestRevision:2,publishedRevision:1,viewingRevision:2,floors:[floor],inventory:[seat],placements:[placement]};
const tick=()=>new Promise(r=>setImmediate(r));
function fixture(){
 class El{
  constructor(tag){this.tag=tag;this.children=[];this._text='';this._value='';this.dataset={};this.events=new Map();this.attributes={};this.style={};}
  set value(v){this._value=v;}
  get value(){return this._value;}
  set textContent(t){this._text=t;this.children=[];}
  get textContent(){return this._text+this.children.map(c=>typeof c==='string'?c:c.textContent).join('');}
  append(...items){if(this.tag==='select'&&this.children.length===0&&items.length)this.value=items[0].value;this.children.push(...items);}
  replaceChildren(...items){this.children=[];this.append(...items);}
  setAttribute(k,v){this.attributes[k]=String(v);}
  addEventListener(k,v){this.events.set(k,v);}
  *walk(){yield this;for(const c of this.children)if(c instanceof El)yield* c.walk();}
 }
 const host=new El('div'),posts=[],pending=[];
 const document={createElement:t=>new El(t),createElementNS:(ns,t)=>{assert.equal(ns,'http://www.w3.org/2000/svg');return new El(t);}};
 const ctx=vm.createContext({document,HTMLElement:El,AbortController,fetch:(url,opts)=>{posts.push({url,opts});return new Promise(resolve=>pending.push(resolve));}});
 script.runInContext(ctx);
 const reply=async(status,value)=>{assert.ok(pending.length);pending.shift()({status,ok:status>=200&&status<300,json:async()=>value});await tick();};
 async function direct(data=plan,branchId=B,hallId=H){const p=ctx.direct(host,{branchId,hallId});if(pending.length)await reply(200,data);await p;}
 async function picker(halls){const p=ctx.picker(host,{branchId:B});await reply(200,{halls});await p;}
 const all=()=>[...host.walk()];
 return{host,posts,pending,reply,direct,picker,ctx,all};
}
test('missing/all-zero branch or hall IDs never issue request',async()=>{const f=fixture();for(const args of [{branchId:undefined,hallId:H},{branchId:B,hallId:'00000000-0000-0000-0000-000000000000'},{branchId:'bad',hallId:H}]){await f.ctx.direct(f.host,args);assert.equal(f.host.children[0].dataset.planState,'error');assert.equal(f.host.children[0].attributes['aria-busy'],'false');}assert.equal(f.posts.length,0);});
test('case-insensitive duplicate floor/inventory and duplicate seat placement reject snapshot',async()=>{const f=fixture();for(const data of [{...plan,floors:[floor,{...floor,floorId:F.toUpperCase()}]},{...plan,inventory:[seat,{...seat,seatId:S.toUpperCase()}]},{...plan,placements:[placement,{...placement,xMm:600}]}]){await f.direct(data);assert.equal(f.host.children[0].dataset.planState,'error');assert.equal(f.all().filter(n=>n.tag==='svg').length,0);}});
test('orphan floor/seat references and one missing dimension fail whole plan',async()=>{const f=fixture();for(const data of [{...plan,placements:[{...placement,floorId:B}]},{...plan,placements:[{...placement,seatId:H}]},{...plan,floors:[{...floor,widthMm:null}]}]){await f.direct(data);assert.equal(f.host.children[0].dataset.planState,'error');assert.equal(f.all().filter(n=>n.tag==='svg').length,0);}});
test('rotated diagonal extents permit fully bounded 45 degrees but reject colliding edge',async()=>{const f=fixture();await f.direct({...plan,placements:[{...placement,xMm:248,yMm:248}]});assert.equal(f.host.children[0].dataset.planState,'ready');assert.equal(f.all().find(n=>Object.hasOwn(n.dataset,'planSeat')).attributes.transform,'translate(248 248) rotate(45)');await f.direct({...plan,placements:[{...placement,xMm:247,yMm:247}]});assert.equal(f.host.children[0].dataset.planState,'error');assert.equal(f.all().filter(n=>n.tag==='svg').length,0);});
test('viewing null with placements and revision above latest reject; empty no-placement is truthful',async()=>{const f=fixture();for(const data of [{...plan,viewingRevision:null},{...plan,publishedRevision:3},{...plan,viewingRevision:3}]){await f.direct(data);assert.equal(f.host.children[0].dataset.planState,'error');}await f.direct({...plan,latestRevision:0,publishedRevision:null,viewingRevision:null,floors:[],inventory:[],placements:[]});assert.equal(f.host.children[0].dataset.planState,'ready');assert.match(f.host.textContent,/هنوز پلانی برای نمایش ثبت نشده/);assert.match(f.host.textContent,/هنوز طبقه‌ای ثبت نشده/);assert.equal(f.all().filter(n=>n.tag==='svg').length,0);});
test('hall choices reject normalized duplicate; tampered choice cannot issue plan GET',async()=>{const f=fixture();await f.picker([{hallId:F,label:'one'},{hallId:F.toUpperCase(),label:'two'}]);assert.equal(f.host.children[0].dataset.hallsState,'error');await f.picker([{hallId:H,label:'Valid hall'}]);const picker=f.all().find(n=>n.tag==='select');assert.equal(f.host.children[0].dataset.hallsState,'ready');const count=f.posts.length;picker.value=S;picker.events.get('change')();await tick();assert.equal(f.posts.length,count);assert.equal(f.all().some(n=>Object.hasOwn(n.dataset,'ownerPlan')),false);});
test('unexpected private response data not emitted, literal labels only and GET policy',async()=>{const f=fixture();await f.direct({...plan,hallLabel:'Literal <script> hall',privateOwner:'SYNTHETIC-PRIVATE',inventory:[{...seat,privatePhone:'SYNTHETIC-PHONE'}]});assert.equal(f.host.children[0].dataset.planState,'ready');assert.match(f.host.textContent,/Literal <script> hall/);assert.equal(f.all().some(n=>n.tag==='script'),false);assert.doesNotMatch(f.host.textContent,/SYNTHETIC-PRIVATE|SYNTHETIC-PHONE/);const q=f.posts[0];assert.equal(q.url,BASE+'/halls/'+H+'/restaurant-plan');assert.equal(q.opts.method,'GET');assert.equal(q.opts.credentials,'same-origin');assert.equal(q.opts.cache,'no-store');assert.equal(q.opts.redirect,'error');});
