"use strict";
const fs=require("node:fs"),os=require("node:os"),path=require("node:path"),{spawn}=require("node:child_process");
const pause=ms=>new Promise(r=>setTimeout(r,ms));
(async()=>{
const dir=fs.mkdtempSync(path.join(os.tmpdir(),"kafe-live-nav-"));
const child=spawn(path.join(process.env.ProgramFiles,"Google/Chrome/Application/chrome.exe"),["--headless=new","--use-gl=angle","--use-angle=swiftshader","--enable-unsafe-swiftshader","--no-first-run","--disable-background-networking","--user-data-dir="+dir,"--remote-debugging-port=0","about:blank"],{windowsHide:true});
child.stderr.resume();child.stdout.resume();
let ws;
try{
 const marker=path.join(dir,"DevToolsActivePort");
 for(let i=0;i<80&&!fs.existsSync(marker);i++)await pause(100);
 const port=fs.readFileSync(marker,"utf8").split(/\r?\n/)[0];
 const targets=await (await fetch("http://127.0.0.1:"+port+"/json/list")).json();
 ws=new WebSocket(targets.find(x=>x.type==="page").webSocketDebuggerUrl);
 await new Promise((ok,bad)=>{ws.addEventListener("open",ok,{once:true});ws.addEventListener("error",bad,{once:true});});
 let i=0;const inflight=new Map(),notes=[];
 ws.addEventListener("message",e=>{
  const p=JSON.parse(e.data);
  if(p.id&&inflight.has(p.id)){const f=inflight.get(p.id);inflight.delete(p.id);f(p);}
  if(p.method==="Log.entryAdded"&&p.params.entry.level==="error")notes.push(p.params.entry.text);
  if(p.method==="Runtime.consoleAPICalled"&&p.params.type==="error")notes.push(p.params.args.map(a=>a.description??a.value).join(" "));
  if(p.method==="Runtime.exceptionThrown")notes.push(p.params.exceptionDetails.exception?.description??p.params.exceptionDetails.text);
 });
 const call=(method,params={})=>new Promise(resolve=>{inflight.set(++i,resolve);ws.send(JSON.stringify({id:i,method,params}));});
 const probe="JSON.stringify({path:location.pathname, active:!!document.querySelector('#openfreemap.open-map-ready canvas'), map:typeof maplibregl, center:document.querySelector('#openfreemap')?.dataset.center, adapter:[...document.scripts].find(s=>s.src.includes('openfreemap.js'))?.src, links:document.querySelectorAll('#my-bookings-open').length, style:performance.getEntriesByName('https://tiles.openfreemap.org/styles/liberty').length})";
 for(const domain of ["Page","Runtime","Log"])await call(domain+".enable");
 await call("Page.navigate",{url:"http://127.0.0.1:5219/?view=terms"});
 let state;
 for(let retry=0;retry<70;retry++){
   let value=(await call("Runtime.evaluate",{expression:probe,returnByValue:true})).result?.result?.value;
   if(value){state=JSON.parse(value);if(state.active&&state.center)break;}
   await pause(250);
 }
 console.log(JSON.stringify({state,errors:notes.slice(0,5)}));
 if(!state?.active||!state.center)process.exitCode=1;
}finally{ws?.close();child.kill();}
})().catch(e=>{console.error(e.message);process.exitCode=1;});
