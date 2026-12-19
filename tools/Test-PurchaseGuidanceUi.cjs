"use strict";
const fs=require("node:fs"),os=require("node:os"),path=require("node:path"),{spawn}=require("node:child_process");
const pause=ms=>new Promise(resolve=>setTimeout(resolve,ms));
(async()=>{
 const url=process.argv[2];
 if(!/^http:\/\/127\.0\.0\.1:(519[0-9]|520[012])\/$/.test(url||""))throw Error("Use a new guarded loopback preview");
 const profile=fs.mkdtempSync(path.join(os.tmpdir(),"kafe-guidance-ui-"));
 const chrome=spawn(path.join(process.env.ProgramFiles,"Google/Chrome/Application/chrome.exe"),[
    "--headless=new","--no-first-run","--disable-background-networking","--user-data-dir="+profile,
    "--remote-debugging-port=0","about:blank"],{windowsHide:true});
 chrome.stderr.resume();chrome.stdout.resume();
 let ws;
 try{
  const marker=path.join(profile,"DevToolsActivePort");
  for(let i=0;i<80&&!fs.existsSync(marker);i++)await pause(100);
  const port=fs.readFileSync(marker,"utf8").split(/\r?\n/)[0];
  const pages=await (await fetch("http://127.0.0.1:"+port+"/json/list")).json();
  ws=new WebSocket(pages.find(x=>x.type==="page").webSocketDebuggerUrl);
  await new Promise((ok,bad)=>{ws.addEventListener("open",ok,{once:true});ws.addEventListener("error",bad,{once:true});});
  let id=0;const inflight=new Map(),posts=[];
  ws.addEventListener("message",e=>{
    const p=JSON.parse(e.data);
    if(p.id&&inflight.has(p.id)){const f=inflight.get(p.id);inflight.delete(p.id);f(p);}
    if(p.method==="Network.requestWillBeSent"&&p.params.request.method==="POST")posts.push(new URL(p.params.request.url).pathname);
  });
  const call=(method,params={})=>new Promise(resolve=>{inflight.set(++id,resolve);ws.send(JSON.stringify({id,method,params}));});
  for(const name of ["Network","Runtime","Page"])await call(name+".enable");
  await call("Emulation.setDeviceMetricsOverride",{width:390,height:844,deviceScaleFactor:1,mobile:true});
  await call("Page.navigate",{url});
  const result=await call("Runtime.evaluate",{expression:"("+ (async function(){
   const by=id=>document.getElementById(id);
   const wait=async(test,name)=>{for(let i=0;i<180;i++){if(test())return;await new Promise(r=>setTimeout(r,70));}throw Error(name);};
   const pass=[],check=(truth,name)=>{if(!truth)throw Error(name);pass.push("PASS "+name);};
   await wait(()=>document.querySelector(".venue-choice"),"discovery fixtures absent");
   check(by("purchase-guide").hidden,"comparison hidden until a branch is chosen");
   const cards=[...document.querySelectorAll(".venue-choice")];let slots;
   const available=()=>[...document.querySelectorAll(".slot-chip")];
   for(const card of cards){
      card.click();
      await wait(()=>by("branch-app").textContent!=="در حال گرفتن ظرفیت و منو…","branch response never arrived");
      slots=available();if(slots.length)break;
   }
   check(slots.length>0&& !by("purchase-guide").hidden,"selected branch exposes comparison next to actual slots on mobile");
   by("purchase-guide").open=true;
   const phrase=by("guide-phrase"),button=by("guide-submit"),msg=by("guide-status"),list=by("guide-results");
   const enter=value=>{phrase.value=value;phrase.dispatchEvent(new Event("input",{bubbles:true}));button.click();};
   enter("برای دو نفر تا ۷۰۰ هزار تومان");
   check(msg.textContent.includes("سانس")&&!list.children.length,"an unchosen slot cannot send a comparison");
   slots[0].click();enter("صبحانه");
   await wait(()=>msg.textContent.includes("تعداد نفر و سقف بودجه"),"ambiguous request did not explain required fields: "+msg.textContent);
   check(list.children.length===0,"real server clarifies insufficient information without showing misleading options");
   enter("برای دو نفر تا ۱ تومان");
   await wait(()=>msg.textContent.includes("گزینهٔ تأییدشده‌ای پیدا نشد"),"low budget response missing: "+msg.textContent);
   check(list.children.length===0,"real server shows no verified option for infeasible budget");
   enter("برای دو نفر تا ۷۰۰ هزار تومان");
   await wait(()=>list.querySelector(".guide-option"),"real server options missing: "+msg.textContent);
   check(list.textContent.includes("تومان")&&msg.textContent.includes("هنوز رزروی ثبت نشده"),"real server displays calculated amount and no-reservation notice");
   check(!by("purchase-auth").hidden&&by("start-purchase").hidden,"comparison works without customer login");
   const destination=list.querySelector("button");
   check(destination&&destination.type==="button","a visible offer links back to the existing branch flow");
   // Delay the next response after reaching the local endpoint; clear via edit, then release the old response.
   const real=window.fetch;let release;
   window.fetch=async (...args)=>{
     const response=await real(...args);
     if(args[0]==="/api/v1/search/purchase-guidance")await new Promise(r=>{release=r;});
     return response;
   };
   enter("برای دو نفر تا ۷۰۰ هزار تومان");
   await wait(()=>typeof release==="function","did not observe pending guide response");
   phrase.value="برای دو نفر تا ۵۰۰ هزار تومان";
   phrase.dispatchEvent(new Event("input",{bubbles:true}));
   release();await new Promise(r=>setTimeout(r,160));window.fetch=real;
   check(!msg.textContent&&!list.children.length&&!button.disabled,"an old response cannot overwrite edited intent");
   by("branch-back").click();
   check(by("purchase-guide").hidden&&!phrase.value,"return to map clears phrase and results");
   const names=()=>[...document.querySelectorAll(".venue-choice .venue-copy strong")].map(x=>x.textContent);
   const initial=names();
   const cafe=initial.find(n=>n.includes("\u06a9\u0627\u0641\u0647"));
   if(!cafe)throw Error("Expected a visible cafe in the synthetic catalogue");
   const q=by("query"),form=by("filters"), fetchSearch=window.fetch;
   const observations=[];
   window.fetch=async (...args)=>{
     const response=await fetchSearch(...args);
     if(typeof args[0]==="string"&&args[0].startsWith("/api/discovery?")){
       const key=new URL(args[0],location.origin).searchParams.get("q");
       const parsed=await response.clone().json();
       observations.push({key,offers:parsed.offers});
     }
     return response;
   };
   const submit=value=>{q.value=value;q.dispatchEvent(new Event("input",{bubbles:true}));form.requestSubmit();};
   submit(cafe);
   await wait(()=>observations.some(x=>x.key===cafe)&&names().length>0&&names().every(n=>n===cafe),"Visible cafe search did not return its matching result");
   check(observations.find(x=>x.key===cafe).offers.some(x=>x.branchName===cafe),"visible cafe can be found through the real search form and server");
   const unknown="nonexistent-zhtwq7425";
   submit(unknown);
   await wait(()=>observations.some(x=>x.key===unknown)&&!names().length,"No-match search did not empty results");
   check(observations.find(x=>x.key===unknown).offers.length===0,"non-matching search leaves no result cards or server matches");
   by("clear-search").click();
   await wait(()=>observations.some(x=>x.key==="")&&names().length===initial.length,"Clear did not restore catalogue");
   check(q.value===""&&JSON.stringify(names())===JSON.stringify(initial),"clearing the query restores the original result list");
   window.fetch=fetchSearch;
   return pass;
  }).toString()+")()",awaitPromise:true,returnByValue:true});
  if(result.result?.exceptionDetails)throw Error(result.result.exceptionDetails.exception?.description??result.result.exceptionDetails.text);
  const lines=result.result?.result?.value;if(!Array.isArray(lines)||lines.length!==13)throw Error("Browser assertion count unexpected: "+JSON.stringify(lines));
  for(const line of lines)console.log(line);
  if(posts.length!==4||posts.some(x=>x!=="/api/v1/search/purchase-guidance"))throw Error("Unexpected browser POST count or side effects: "+posts.join(","));
  console.log("PASS only four read-only guidance POST requests; no login, reservation, checkout or payment POSTs");
 } finally {ws?.close();chrome.kill();}
})().catch(error=>{console.error(error.message);process.exitCode=1;});