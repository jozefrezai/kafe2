"use strict";
const assert=require("node:assert/strict"),fs=require("node:fs"),path=require("node:path"),os=require("node:os"),{spawn}=require("node:child_process");
const target=process.argv[2];
if(!target||!/^http:\/\/127\.0\.0\.1:\d+\/$|^https?:\/\/kafe2\.runasp\.net\/$/.test(target))throw Error("Pass the prepared loopback or exact preview URL.");
const exe=[process.env.KAFE2_CHROMIUM,"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe","C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe","C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe"].find(x=>x&&fs.existsSync(x));
if(!exe)throw Error("Chromium not available.");
const profile=fs.mkdtempSync(path.join(os.tmpdir(),"Kafe2-Hosted-UI-"));
const child=spawn(exe,["--headless=new","--use-gl=angle","--use-angle=swiftshader","--enable-unsafe-swiftshader","--no-first-run","--disable-background-networking","--user-data-dir="+profile,"--window-size=1360,900","--remote-debugging-port=0","about:blank"],{windowsHide:true});
child.stderr.resume();child.stdout.resume();
const sleep=ms=>new Promise(r=>setTimeout(r,ms));
let socket;
(async()=>{
  const ready=path.join(profile,"DevToolsActivePort");
  for(let i=0;i<80&&!fs.existsSync(ready);i++)await sleep(100);
  const cdp=fs.readFileSync(ready,"utf8").split(/\r?\n/)[0];
  const pages=await (await fetch("http://127.0.0.1:"+cdp+"/json/list")).json();
  socket=new WebSocket(pages.find(x=>x.type==="page").webSocketDebuggerUrl);
  await new Promise((ok,no)=>{socket.addEventListener("open",ok,{once:true});socket.addEventListener("error",no,{once:true});});
  let id=0;const inflight=new Map(), unsafe=[], errors=[];
  socket.addEventListener("message",e=>{
    const d=JSON.parse(e.data);
    if(d.id&&inflight.has(d.id)){inflight.get(d.id)(d);inflight.delete(d.id);}
    if(d.method==="Runtime.exceptionThrown")errors.push(d.params.exceptionDetails.text);
    if(d.method==="Network.requestWillBeSent"&&(d.params.request.method!=="GET"||new URL(d.params.request.url).pathname.startsWith("/api/")))unsafe.push(d.params.request.method);
  });
  const call=(method,params={})=>new Promise(resolve=>{inflight.set(++id,resolve);socket.send(JSON.stringify({id,method,params}));});
  const run=async(expression)=>{let r=await call("Runtime.evaluate",{expression,returnByValue:true});if(r.result?.exceptionDetails)throw Error(r.result.exceptionDetails.exception?.description??"page error");return r.result?.result?.value;};
  await call("Runtime.enable");await call("Network.enable");await call("Page.enable");
  if(process.argv.includes("--mobile"))await call("Emulation.setDeviceMetricsOverride",{width:390,height:844,deviceScaleFactor:1,mobile:true});
  await call("Page.navigate",{url:target});
  for(let i=0;i<80;i++){if(await run("document.querySelectorAll('#results li').length===3"))break;await sleep(100);}
  const check=async(expr,label)=>{assert.equal(await run(expr),true,label);console.log("PASS: "+label);};
  await check("document.querySelectorAll('#results li').length===3&&document.querySelectorAll('#schematic-pins button').length===3","Three explicitly synthetic venue cards and pins.");
  await check("document.querySelector('#orders').hidden && document.querySelectorAll('input[type=password],input[type=tel]').length===0","No real credentials or private input.");
  await run("document.querySelector('[data-kind=restaurant]').click()");
  await check("document.querySelectorAll('#results li').length===1","Restaurant filter leaves one item.");
  await run("document.querySelector('#results button').click()");
  await check("document.querySelectorAll('#menu li').length===3&&document.querySelector('#reserve').disabled","Menu visible; reservation requires an explicit slot.");
  await run("document.querySelector('#slots button').click();document.querySelector('#reserve').click()");
  await check("document.querySelector('#result-status').textContent.length>0&&document.querySelector('#orders-list').children.length===0","Cannot book before fake sign in.");
  await run("document.querySelector('#signin').click();document.querySelector('#reserve').click();document.querySelector('#orders-toggle').click()");
  await check("document.querySelector('#orders-list').textContent.includes('D-1001')&&!document.querySelector('#orders').hidden","Fake sign-in, booking and history work.");
  await run("document.querySelector('#orders-list button').click()");
  await check("!document.querySelector('#orders-list button')&&document.querySelector('#wallet').textContent.length>20","Cancellation remains in history and updates simulated wallet.");
  await run("document.querySelector('#orders-close').click();document.querySelector('[data-kind=all]').click();let e=document.querySelector('#query');e.value='ماهور';e.dispatchEvent(new Event('input',{bubbles:true}));");
  await check("document.querySelectorAll('#results li').length===1&&document.documentElement.scrollWidth<=innerWidth+1","Persian search and responsive width.");
  await call("Page.reload");
  for(let i=0;i<60;i++){if(await run("!!document.querySelector('#results button')"))break;await sleep(100);}
  await run("document.querySelector('#orders-toggle').click()");
  await check("document.querySelector('#orders-list').textContent.includes('D-1001')","Synthetic session and history stay in this tab after reload.");
  assert.deepEqual(unsafe,[],"No application API or outgoing writes may be made.");assert.deepEqual(errors,[],"No page exceptions.");
  console.log("PASS: test made no application API writes or personal data requests.");
})().catch(e=>{console.error(e.message);process.exitCode=1;}).finally(()=>{socket?.close();child.kill();});
