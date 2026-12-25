'use strict';
const assert=require('node:assert/strict'),test=require('node:test'),vm=require('node:vm'),path=require('node:path'),fs=require('node:fs');
const root=path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot');
const code=fs.readFileSync(path.join(root,'ui13-enter.js'),'utf8'),html=fs.readFileSync(path.join(root,'ui13-enter.html'),'utf8'),css=fs.readFileSync(path.join(root,'ui13-enter.css'),'utf8');
function fixture({ready='true',protocol='https:',status=401,reply='{"role":"owner"}'}={}){
 const writes=[],requests=[],destinations=[],listeners=new Map(),docEvents=new Map();
 function node(){return {type:'',value:'',checked:false,hidden:true,disabled:false,open:false,textContent:'',focused:false,attrs:{},events:new Map(),setAttribute(k,v){this.attrs[k]=v},addEventListener(k,v){this.events.set(k,v)},focus(){this.focused=true}};}
 const names=['status','role-entrances','code','login','password','remember','password-reveal'];const nodes=Object.fromEntries(names.map(x=>[x,node()]));nodes.password.type='password';nodes['password-reveal'].textContent='نمایش رمز';nodes['password-reveal'].attrs['aria-pressed']='false';
 const button=node(),form=node();form.querySelector=s=>['button','button[type=submit]'].includes(s)?button:undefined;
 const document={querySelector:s=>{assert.equal(s,'form');return form},getElementById:s=>nodes[s],documentElement:{dataset:{}},body:{dataset:{ready}},hidden:false,addEventListener:(k,v)=>docEvents.set(k,v)};
 const response={status,headers:{get:()=> 'application/json'},text:async()=>reply};
 const location={protocol,replace:x=>destinations.push(x)};
 const f={document,location,localStorage:{getItem:()=> 'dark',setItem:(...args)=>writes.push(args)},window:{addEventListener:(k,v)=>listeners.set(k,v)},fetch:async(url,opts)=>{requests.push({url,opts});return response;}};
 const context=vm.createContext(f);new vm.Script(code).runInContext(context);
 function fill(c='۱۲٣٤۵۶'){nodes.login.value=' test-user ';nodes.password.value='synthetic-only-password';nodes.code.value=c;nodes.remember.checked=true}
 async function submit(){let prevented=false;await form.events.get('submit')?.({preventDefault(){prevented=true}});return prevented}
 function click(){const handler=nodes['password-reveal'].events.get('click');assert.ok(handler,'reveal listener missing');handler()}
 return {nodes,button,form,document,context,requests,destinations,writes,listeners,docEvents,fill,submit,click};
}
test('unified masked password has labelled native non-submit reveal control and separate explicit submit selector',()=>{
 assert.ok(/<input id="password" type="password"[^>]*autocomplete="current-password"[^>]*required>/.test(html));
 assert.ok(/<button id="password-reveal" type="button" aria-controls="password" aria-pressed="false">نمایش رمز<\/button>/.test(html));
 assert.ok(/form\.querySelector\("button\[type=submit\]"\)/.test(code));
 assert.ok(/\.entry-secret\{[^}]*grid-template-columns:minmax\(0,1fr\) auto/.test(css));
});
test('secure ready form toggles masked field and pressed label without changing value, focus, credentials or request count',()=>{
 const f=fixture();f.fill();assert.equal(f.nodes.password.type,'password');f.click();assert.equal(f.nodes.password.type,'text');assert.equal(f.nodes['password-reveal'].attrs['aria-pressed'],'true');assert.equal(f.nodes['password-reveal'].textContent,'پنهان کردن رمز');assert.equal(f.nodes.password.value,'synthetic-only-password');
 f.click();assert.equal(f.nodes.password.type,'password');assert.equal(f.nodes['password-reveal'].attrs['aria-pressed'],'false');assert.equal(f.nodes['password-reveal'].textContent,'نمایش رمز');assert.equal(f.requests.length,0);assert.equal(f.writes.length,0);
});
test('disabled or insecure page keeps existing hidden form and has no reveal action',()=>{
 for(const params of [{ready:'false'},{protocol:'http:'}]){const f=fixture(params);assert.equal(f.form.hidden,true);assert.equal(f.nodes['password-reveal'].events.has('click'),false);assert.equal(f.nodes.password.type,'password');assert.equal(f.requests.length,0);}
});
test('submit remasks even for invalid code, and preserves existing familiar input correction behavior',async()=>{
 const f=fixture();f.fill('۱۲۳۴۵');f.click();assert.ok(f.form.events.has('invalid'));f.form.events.get('invalid')();assert.equal(f.nodes.password.type,'password');f.click();await f.submit();assert.equal(f.nodes.password.type,'password');assert.equal(f.nodes.password.value,'synthetic-only-password');assert.equal(f.nodes['password-reveal'].attrs['aria-pressed'],'false');assert.equal(f.nodes.code.focused,true);assert.equal(f.requests.length,0);assert.equal(f.button.disabled,false);
});
test('revealed valid submission sends exact original normal credentials once and wipes inputs before completion',async()=>{
 const f=fixture({status:200});f.fill();f.click();let resolve;
 f.context.fetch=(url,opts)=>{f.requests.push({url,opts});return new Promise(r=>resolve=r)};
 const pending=f.submit();assert.equal(f.nodes.password.type,'password');assert.equal(f.nodes.password.value,'');assert.equal(f.nodes.code.value,'');assert.equal(f.nodes['password-reveal'].disabled,true);f.click();assert.equal(f.nodes.password.type,'password');
 await f.submit();assert.equal(f.requests.length,1);assert.deepEqual(JSON.parse(f.requests[0].opts.body),{login:'test-user',password:'synthetic-only-password',code:'123456',rememberBrowser:true});
 assert.equal(f.requests[0].opts.method,'POST');assert.equal(f.requests[0].opts.redirect,'error');assert.equal(f.requests[0].opts.cache,'no-store');
 resolve({status:200,headers:{get:()=> 'application/json'},text:async()=> '{"role":"owner"}'});await pending;assert.deepEqual(f.destinations,['/owner/login']);assert.equal(f.writes.length,0);
});
test('failed sign-in restores reveal control only masked and empty with same generic role fallback',async()=>{
 const f=fixture();f.fill();f.click();await f.submit();assert.equal(f.nodes.password.type,'password');assert.equal(f.nodes.password.value,'');assert.equal(f.nodes.code.value,'');assert.equal(f.nodes['password-reveal'].disabled,false);assert.equal(f.nodes['password-reveal'].attrs['aria-pressed'],'false');assert.equal(f.nodes['role-entrances'].open,true);assert.equal(f.nodes.password.focused,true);assert.deepEqual(f.destinations,[]);
});
test('pagehide and hidden document remask instantly, no request or storage and no secret change from mere conceal',()=>{
 for(const method of ['pagehide','blur','visibilitychange']){const f=fixture();f.fill();f.click();if(method!=='visibilitychange'){assert.ok(f.listeners.has(method));f.listeners.get(method)()}else{assert.ok(f.docEvents.has(method));f.document.hidden=true;f.docEvents.get(method)()}assert.equal(f.nodes.password.type,'password');assert.equal(f.nodes['password-reveal'].attrs['aria-pressed'],'false');assert.equal(f.nodes.password.value,'synthetic-only-password');assert.equal(f.requests.length,0);assert.equal(f.writes.length,0);}
});
