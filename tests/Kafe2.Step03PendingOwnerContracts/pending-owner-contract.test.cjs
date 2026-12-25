'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot/ui13-owner-identity.js'),'utf8');
assert.equal((src.match(/export function mountPendingOwnerIdentity/g)||[]).length,1);
const script=new vm.Script(src.replace('export function mountPendingOwnerIdentity','function mountPendingOwnerIdentity')+'\nglobalThis.mount=mountPendingOwnerIdentity;', {filename:'ui13-owner-identity.js'});
const C='11111111-1111-4111-8111-111111111111', E='22222222-2222-4222-8222-222222222222', K='ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
function fixture(phone='۰۹۱۲۰۰۰۰۰۰۰',profileEvidence='proof-A'){
 class El{
  constructor(tag){this.tag=tag;this.children=[];this.hidden=false;this.disabled=false;this.textContent='';this.value='';this.checked=false;}
  append(...items){this.children.push(...items);}
  replaceChildren(...items){this.children=items;}
  setAttribute(){}
  reset(){for(const x of this.walk())if(x.tag==='input'){x.value='';x.checked=false;}}
  *walk(){yield this;for(const c of this.children)if(c instanceof El)yield* c.walk();}
 }
 const host=new El('div'),handlers=new Map(),posts=[],pending=[];
 const document={hidden:false,body:{dataset:{role:'owner'}},createElement:t=>new El(t),addEventListener:(k,v)=>handlers.set(k,v),removeEventListener:(k,v)=>{if(handlers.get(k)===v)handlers.delete(k);}};
 let completes=0,denials=0,visibleLosses=0,displayed=true;
 const window={addEventListener:(k,v)=>handlers.set(k,v),removeEventListener:(k,v)=>{if(handlers.get(k)===v)handlers.delete(k);}};
 const context=vm.createContext({document,window,HTMLElement:El,AbortController,
  localStorage:{setItem(){throw Error('unexpected storage write');}},sessionStorage:{setItem(){throw Error('unexpected storage write');}},
  fetch:(url,opts)=>{posts.push({url,opts});return new Promise(resolve=>pending.push(resolve));}});
 script.runInContext(context);
 let dispose=context.mount(host,{phone,profileEvidence,isCurrent:()=>displayed,onComplete:()=>completes++,onUnauthorized:()=>denials++,onVisibilityLost:()=>visibleLosses++});
 const all=()=>[...host.walk()];
 const nodes={challenge:()=>all().find(n=>n.tag==='button'&&n.onclick&&n.textContent.includes('کد')),verify:()=>all().find(n=>n.id==='owner-identity-phone-code'),
 begin:()=>all().find(n=>n.tag==='button'&&n.textContent==='فعال‌سازی برنامهٔ احراز هویت'),key:()=>all().find(n=>n.id==='owner-identity-pairing-key'),
 login:()=>all().find(n=>n.id==='owner-identity-login'),password:()=>all().find(n=>n.id==='owner-identity-password'),totp:()=>all().find(n=>n.id==='owner-identity-totp'),check:()=>all().find(n=>n.type==='checkbox'),
 phoneForm:()=>all().find(n=>n.tag==='form'&&n.children.some(c=>c.id==='owner-identity-phone-code')),
 finish:()=>all().find(n=>n.tag==='form'&&n.children.some(c=>c.id==='owner-identity-login'))};
 const click=n=>n.onclick(),submit=n=>n.onsubmit({preventDefault(){}});
 const reply=(status,data)=>{assert.ok(pending.length);pending.shift()({status,ok:status>=200&&status<300,json:async()=>data});};
 async function challenge(){const p=click(nodes.challenge());reply(200,{challengeId:C});await p;}
 async function verify(){nodes.verify().value='123456';const p=submit(nodes.phoneForm());reply(204);await p;}
 async function pairing(){await challenge();await verify();const p=click(nodes.begin());reply(200,{enrollmentId:E,pairingKey:K});await p;}
 function fill(){nodes.login().value='owner-demo';nodes.password().value='Synthetic-only-password';nodes.totp().value='123456';nodes.check().checked=true;}
 return{host,document,nodes,posts,handlers,reply,click,submit,challenge,verify,pairing,fill,dispose:()=>dispose(),completes:()=>completes,denials:()=>denials,visibleLosses:()=>visibleLosses,changeContext:()=>{displayed=false;}};
}
test('pending challenge single flight and exact request policy',async()=>{const f=fixture();const p=f.click(f.nodes.challenge());await f.click(f.nodes.challenge());assert.equal(f.posts.length,1);const o=f.posts[0].opts;assert.equal(f.posts[0].url,'/api/discovery/cafe-enrollment/phone/challenge');assert.equal(o.method,'POST');assert.equal(o.credentials,'same-origin');assert.equal(o.mode,'same-origin');assert.equal(o.redirect,'error');assert.equal(o.cache,'no-store');assert.deepEqual(JSON.parse(o.body),{phone:'+989120000000',profileEvidence:'proof-A'});f.reply(429);await p;assert.equal(f.nodes.challenge().disabled,false);assert.equal(f.nodes.phoneForm().hidden,true);});
test('pagehide aborts challenge and ignores late success',async()=>{const f=fixture();const p=f.click(f.nodes.challenge());f.handlers.get('pagehide')();assert.equal(f.posts[0].opts.signal.aborted,true);f.reply(200,{challengeId:C});await p;assert.equal(f.host.hidden,true);assert.equal(f.host.children.length,0);assert.equal(f.completes(),0);});
test('disposed verify ignores late 401 and never invokes unauthorized callback',async()=>{const f=fixture();await f.challenge();f.nodes.verify().value='123456';const p=f.submit(f.nodes.phoneForm());f.dispose();f.reply(401);await p;assert.equal(f.denials(),0);assert.equal(f.host.children.length,0);assert.equal(f.posts.at(-1).opts.signal.aborted,true);});
test('expired pairing resets challenge; stale complete cannot submit',async()=>{const f=fixture();await f.challenge();await f.verify();const p=f.click(f.nodes.begin());f.reply(409);await p;assert.equal(f.nodes.begin().hidden,true);assert.equal(f.nodes.key().textContent,'');f.fill();await f.submit(f.nodes.finish());assert.equal(f.posts.length,3);});
test('complete single flight clears factors before result and delayed completion after dispose is ignored',async()=>{const f=fixture();await f.pairing();f.fill();const p=f.submit(f.nodes.finish());assert.equal(f.nodes.password().value,'');assert.equal(f.nodes.totp().value,'');await f.submit(f.nodes.finish());assert.equal(f.posts.length,4);f.dispose();f.reply(204);await p;assert.equal(f.completes(),0);assert.equal(f.host.hidden,true);});
test('complete conflict destroys pairing; repeat submit cannot reuse old enrollment',async()=>{const f=fixture();await f.pairing();f.fill();const p=f.submit(f.nodes.finish());f.reply(409);await p;assert.equal(f.nodes.key().textContent,'');assert.equal(f.nodes.check().checked,false);assert.equal(f.nodes.challenge().hidden,false);f.fill();await f.submit(f.nodes.finish());assert.equal(f.posts.length,4);});
test('malformed phone never initiates delivery',async()=>{const f=fixture('not-a-phone');assert.equal(f.nodes.challenge().disabled,true);await f.click(f.nodes.challenge());assert.equal(f.posts.length,0);});

test('all four identity writes carry only exact displayed profile evidence; no branch selector',async()=>{
 const f=fixture();await f.pairing();f.fill();const p=f.submit(f.nodes.finish());f.reply(204);await p;
 assert.equal(f.completes(),1);assert.equal(f.posts.length,4);
 for(const post of f.posts){const body=JSON.parse(post.opts.body);assert.equal(body.profileEvidence,'proof-A');assert.equal('branchId' in body,false);assert.equal('ownerId' in body,false);}
});
for(const action of ['challenge','verify','begin','complete'])test('stale displayed context 409 on '+action+' clears factor and blocks retry',async()=>{
 const f=fixture();let p;
 if(action==='challenge')p=f.click(f.nodes.challenge());
 if(action==='verify'){await f.challenge();f.nodes.verify().value='123456';p=f.submit(f.nodes.phoneForm());}
 if(action==='begin'){await f.challenge();await f.verify();p=f.click(f.nodes.begin());}
 if(action==='complete'){await f.pairing();f.fill();p=f.submit(f.nodes.finish());}
 const key=f.nodes.key(),password=f.nodes.password(),button=f.nodes.challenge();
 f.reply(409,{error:'profile_context_changed'});await p;
 const count=f.posts.length;assert.equal(f.denials(),1);assert.equal(f.completes(),0);assert.equal(key.textContent,'');
 assert.equal(password.value,'');assert.equal(f.host.children.length,0);await f.click(button);assert.equal(f.posts.length,count);
});
test('visibility lost while pairing clears key/password and aborts response',async()=>{
 const f=fixture();await f.pairing();f.fill();const prior=f.nodes.key(),secret=f.nodes.password(),otp=f.nodes.totp();
 const p=f.submit(f.nodes.finish());f.document.hidden=true;f.handlers.get('visibilitychange')();
 assert.equal(prior.textContent,'');assert.equal(secret.value,'');assert.equal(otp.value,'');assert.equal(f.posts.at(-1).opts.signal.aborted,true);
 f.reply(204);await p;assert.equal(f.completes(),0);assert.equal(f.host.children.length,0);assert.equal(f.visibleLosses(),1);
});
test('changed displayed proof context cannot issue challenge from stale UI or render late key',async()=>{
 const f=fixture();await f.challenge();await f.verify();const p=f.click(f.nodes.begin());const key=f.nodes.key();f.changeContext();
 f.reply(200,{enrollmentId:E,pairingKey:K});await p;assert.equal(key.textContent,'');assert.equal(f.host.children.length,0);
});
test('malformed/missing proof prevents any identity mount',()=>{
 for(const proof of ['',null,'bad+','x'.repeat(513)]){const f=fixture('+12025550183',proof);assert.equal(f.host.children.length,0);assert.equal(f.posts.length,0);}
});
