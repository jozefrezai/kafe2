'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot/ui13-marketer-commission-records.js'),'utf8');
assert.equal((src.match(/export function mountMarketerCommissionRecords/g)||[]).length,1);
const script=new vm.Script(src.replace('export function mountMarketerCommissionRecords','function mountMarketerCommissionRecords')+'\nglobalThis.mount=mountMarketerCommissionRecords;', {filename:'ui13-marketer-commission-records.js'});
const B='abcdefab-1111-4111-8111-111111111111', R='22222222-2222-4222-8222-222222222222';
const API='/ui13/organization/marketer';
const rows={branches:[{id:B,name:'Synthetic cafe'}],truncated:false};
const configured={branchId:B,asOfUtc:'2026-12-23T12:00:00Z',status:'configured',revision:2,bands:[{minimumRialInclusive:'0',maximumRialInclusive:'10',rateBasisPoints:125},{minimumRialInclusive:'11',maximumRialInclusive:null,rateBasisPoints:10000}]};
const session={lastSuccessfulLoginUtc:'2026-12-23T00:00:00Z',sessions:[{isCurrent:true,issuedUtc:'2026-12-23T00:00:00Z',expiresUtc:'2026-12-23T08:00:00Z'}]};
const other={lastSuccessfulLoginUtc:'2026-12-23T00:00:01Z',sessions:[{isCurrent:true,issuedUtc:'2026-12-23T00:00:01Z',expiresUtc:'2026-12-23T08:00:01Z'}]};
const tick=()=>new Promise(r=>setImmediate(r));
function fixture(){
 class El{
  constructor(tag){this.tag=tag;this.children=[];this.hidden=false;this.disabled=false;this._text='';this.value='';this.isConnected=true;this.dataset={};this.events=new Map();}
  set textContent(t){this._text=t;this.children=[];}
  get textContent(){return this._text+this.children.map(c=>typeof c==='string'?c:c.textContent).join('');}
  append(...items){this.children.push(...items);for(const n of items)if(n instanceof El)n.parent=this;}
  replaceChildren(...items){this.children=[];this.append(...items);if(this.tag==='select')this.value=items[0]?.value??'';}
  remove(){if(this.parent)this.parent.children=this.parent.children.filter(x=>x!==this);}
  setAttribute(){}
  addEventListener(k,v){this.events.set(k,v);}
  removeEventListener(k,v){if(this.events.get(k)===v)this.events.delete(k);}
  *walk(){yield this;for(const c of this.children)if(c instanceof El)yield* c.walk();}
 }
 class Option extends El{constructor(name,value){super('option');this.textContent=name;this.value=value;}}
 const account=new El('div'),logout=new El('button'),revoke=new El('button');
 const docEvents=new Map(),winEvents=new Map(),pending=[],posts=[];
 const document={hidden:false,body:{dataset:{role:'marketer',marketerCommissionRecords:'true'}},createElement:t=>new El(t),
  getElementById:id=>({'portal-logout':logout,'portal-revoke':revoke}[id]??null),
  addEventListener:(k,v)=>docEvents.set(k,v),removeEventListener:(k,v)=>{if(docEvents.get(k)===v)docEvents.delete(k);}};
 const window={addEventListener:(k,v)=>winEvents.set(k,v),removeEventListener:(k,v)=>{if(winEvents.get(k)===v)winEvents.delete(k);}};
 const ctx=vm.createContext({document,window,AbortController,URLSearchParams,Option,fetch:(url,opts)=>{posts.push({url,opts});return new Promise(resolve=>pending.push(resolve));}});
 script.runInContext(ctx);const dispose=ctx.mount(account);
 const panel=account.children[0],search=panel.children[2].children[1],find=panel.children[2].children[2],select=panel.children[3].children[1],status=panel.children[4],detail=panel.children[5];
 function click(){find.events.get('click')();}
 function change(value){select.value=value;select.events.get('change')();}
 const reply=async(status,value,redirected=false)=>{assert.ok(pending.length);pending.shift()({status,redirected,json:async()=>value});await tick();};
 async function list(value=rows){click();await reply(200,session);await reply(200,value);if(pending.length)await reply(200,session);}
 async function read(value=configured){change(B);await reply(200,session);await reply(200,value);if(pending.length)await reply(200,session);}
 function filter(value){search.value=value;search.events.get('input')();}
 return{account,logout,revoke,document,panel,search,find,select,status,detail,posts,pending,click,change,reply,list,read,filter,dispose,docEvents,winEvents};
}
test('encodes trimmed filter as one GET parameter and renders branches only after stable session',async()=>{const f=fixture();f.filter('  x&other=?  ');f.click();await f.reply(200,session);assert.equal(f.posts.at(-1).url,API+'/commission-records?q=x%26other%3D%3F');await f.reply(200,rows);assert.equal(f.select.disabled,true);await f.reply(200,session);assert.equal(f.select.disabled,false);for(const q of f.posts){assert.equal(q.opts.method,'GET');assert.equal(q.opts.credentials,'same-origin');assert.equal(q.opts.redirect,'error');assert.equal(q.opts.cache,'no-store');}});
test('rejects unknown branch before requesting session or detail',async()=>{const f=fixture();await f.list();const n=f.posts.length;f.change(R);await tick();assert.equal(f.posts.length,n);assert.equal(f.detail.children.length,0);});
test('exact contiguous rial boundaries and basis points formatted without rounding or earnings claim',async()=>{const f=fixture();await f.list();await f.read(configured);assert.equal(f.detail.children.length,2);assert.match(f.detail.children[0].textContent,/۰ تومان تا ۱ تومان · ۱٫۲۵٪/);assert.match(f.detail.children[1].textContent,/۱٫۱ تومان و بیشتر · ۱۰۰٪/);assert.match(f.panel.textContent,/درآمد بازاریاب یا تسویه بانکی نیست/);assert.match(f.status.textContent,/نسخهٔ ثبت‌شده ۲/);});
test('long integer conversion preserves exact tenth of toman beyond JS number precision',async()=>{const f=fixture();await f.list();const n='9223372036854775806';const expected=new Intl.NumberFormat('fa-IR').format(BigInt(n)/10n)+'٫۶ تومان';await f.read({...configured,bands:[{minimumRialInclusive:'0',maximumRialInclusive:n,rateBasisPoints:10},{minimumRialInclusive:'9223372036854775807',maximumRialInclusive:null,rateBasisPoints:0}]});assert.match(f.detail.children[0].textContent,new RegExp(expected));assert.match(f.detail.children[0].textContent,/۰٫۱٪/);});
test('invalid band gap and different branch identity reject full detail rather than showing rates',async()=>{const f=fixture();await f.list();await f.read({...configured,bands:[configured.bands[0],{...configured.bands[1],minimumRialInclusive:'12'}]});assert.equal(f.detail.children.length,0);assert.match(f.status.textContent,/دریافت اطلاعات پورسانت ممکن نشد/);await f.read({...configured,branchId:R});assert.equal(f.detail.children.length,0);assert.match(f.status.textContent,/دریافت اطلاعات پورسانت ممکن نشد/);});
test('unconfigured status never displays zero rate and 503 is distinguishable',async()=>{const f=fixture();await f.list();await f.read({...configured,status:'unconfigured',revision:null,bands:[]});assert.equal(f.detail.children.length,0);assert.match(f.status.textContent,/ثبت نشده/);f.change(B);await f.reply(200,session);await f.reply(503);assert.equal(f.detail.children.length,0);assert.match(f.status.textContent,/فعلاً در دسترس نیست/);});
test('new filter aborts stale result and stale private names cannot reappear',async()=>{const f=fixture();f.click();await f.reply(200,session);f.filter('new');assert.equal(f.posts.at(-1).opts.signal.aborted,true);const old=f.pending.shift();await f.list({branches:[{id:R,name:'New synthetic cafe'}],truncated:false});old({status:200,redirected:false,json:async()=>rows});await tick();assert.match(f.select.textContent,/New synthetic cafe/);assert.doesNotMatch(f.select.textContent,/Synthetic cafe/);});
test('scope list final changed session clears all branches and blocks refresh',async()=>{const f=fixture();f.click();await f.reply(200,session);await f.reply(200,rows);await f.reply(200,other);assert.equal(f.select.disabled,true);assert.equal(f.find.disabled,true);assert.doesNotMatch(f.select.textContent,/Synthetic cafe/);assert.match(f.status.textContent,/نشست تغییر کرد/);});
test('privacy contract: changing account between successful list and detail must invalidate former account choices',async()=>{const f=fixture();await f.list();f.change(B);await f.reply(200,other);if(f.pending.length){await f.reply(200,configured);if(f.pending.length)await f.reply(200,other);}assert.doesNotMatch(f.select.textContent,/Synthetic cafe/);assert.equal(f.detail.children.length,0);});
