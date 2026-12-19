"use strict";
const http=require("node:http"),fs=require("node:fs"),path=require("node:path"),os=require("node:os"),{spawn}=require("node:child_process");
const root=path.resolve(__dirname,"../src/Kafe2.Web/wwwroot"),host="127.0.0.1",manual=process.argv.includes("--serve"), fallback=process.argv.includes("--fallback"),checkout=process.argv.includes("--checkout"),pwa=process.argv.includes("--pwa");
if(pwa&&!fallback)throw Error("Run optional-install proof only with the offline map fallback.");
const assets={".html":"text/html",".css":"text/css",".js":"text/javascript",".json":"application/json",".woff2":"font/woff2",".svg":"image/svg+xml",".png":"image/png",".webmanifest":"application/manifest+json"};
const permit=new Set(["openfreemap.js","vendor/maplibre-5.24.0/maplibre-gl-csp.js","vendor/maplibre-5.24.0/maplibre-gl-csp-worker.js","vendor/maplibre-5.24.0/maplibre-gl.css","index.html","typography.css","discovery.css","theme.js","discovery.js","street-map.js","app-install.js","form-feedback.js","sw.js","offline.html","fonts/Vazirmatn.woff2","maps/bushehr-streets.json","cafe-icon.svg","cafe-192.png","cafe-512.png","manifest.webmanifest"]);
const offer=(i,latitude,longitude)=>({branchId:"demo-"+i,offerId:"deal-"+i,branchName:"\u06a9\u0627\u0641\u0647\u0654 \u0646\u0645\u0648\u0646\u0647 "+i,address:"\u0628\u0648\u0634\u0647\u0631",discountBasisPoints:1500,distanceKilometers:i,latitude,longitude,venueType:1});
const offers=[offer(1,28.9709,50.8364),offer(2,28.9626,50.835)];
const test="("+ (async function(fallback,checkout,pwa){
  const wait=async(test)=>{for(let i=0;i<220;i++){let result=test();if(result)return result;await new Promise(r=>setTimeout(r,80));}throw Error("Timed out waiting for expected UI");};
  const check=(ok,name)=>{if(!ok)throw Error(name);};
  try{
    await wait(()=>document.querySelector("#map.osm-ready")&&document.querySelectorAll(".result button").length===2);
    await wait(()=>fallback ? document.querySelector("#openfreemap").childElementCount===0 : document.querySelector("#openfreemap.open-map-ready canvas"));
    if(!fallback) {
      const area=document.querySelector("#openfreemap");
      const canvas=area.querySelector("canvas");
      check(canvas.getBoundingClientRect().width>=innerWidth*.95 && canvas.getBoundingClientRect().height>=innerHeight*.95,
        "Live map canvas occupies the actual screen, not an empty or zero-height element");
      await wait(()=>area.dataset.center==="50.83720,28.97100"&&Number(area.dataset.zoom)>14);
      const zoom=Number(area.dataset.zoom);
      document.querySelector("#zoom-in").click();
      await wait(()=>Number(area.dataset.zoom)>zoom);
      document.querySelector("#map-reset").click();
      await wait(()=>area.dataset.center==="50.83720,28.97100"&&Number(area.dataset.zoom)===zoom);
    }else document.querySelector("#zoom-in").click();
    check(fallback ? getComputedStyle(document.querySelector("#map")).visibility==="visible" : getComputedStyle(document.querySelector("#map")).visibility==="hidden","Correct map visible");
    check(document.querySelectorAll("script[src*=google]").length===0,"No Google SDK mounted");
    const route=document.querySelector("#route");
    check(route.hidden,"No directions before a branch is chosen");
    function destination(expected){
      const a=route.querySelector("a"), u=new URL(a.href);
      check(!route.hidden&&route.children.length===1&&route.querySelectorAll("button,a").length===1,"One directions action");
      check(a.target==="_blank"&&a.relList.contains("noopener")&&a.relList.contains("noreferrer"),"Separate, isolated tab");
      check(u.origin==="https://www.google.com"&&u.pathname==="/maps/dir/"&&u.searchParams.get("api")==="1"&&u.searchParams.get("destination")===expected&&[...u.searchParams.keys()].length===2,"Only selected destination, no user origin");
      check(a.getBoundingClientRect().height>=44,"Tap target height");
    }

    const search=document.querySelector("#query"), clear=document.querySelector("#clear-search");
    search.value="Sample";search.dispatchEvent(new Event("input",{bubbles:true}));
    check(!clear.hidden,"A typed search shows its clear control");
    clear.click();check(search.value===""&&clear.hidden,"Search clears without changing its filter");
    await wait(()=>document.querySelectorAll(".result .venue-choice").length===2);
    document.querySelectorAll(".result button")[0].click();destination("28.9709,50.8364");
    await wait(()=>document.querySelectorAll(".slot-chip").length===2);
    check(document.querySelector("#slot-select").value==="","No time is silently selected");
    document.querySelectorAll(".slot-chip")[1].click();
    check(document.querySelector("#slot-select").value==="2026-12-15T15:00:00Z"&&document.querySelectorAll(".slot-chip")[1].getAttribute("aria-pressed")==="true","Slot card updates checkout time and pressed state");
    document.querySelector("#party-plus").click();
    await wait(()=>document.querySelectorAll(".slot-chip").length===1);
    check(document.querySelector("#party").value==="3"&&document.querySelector("#slot-select").value==="","Party change replaces times and resets selection");
    document.querySelector("#party-minus").click();
    await wait(()=>document.querySelectorAll(".slot-chip").length===2);
    check(document.querySelector("#party").value==="2","Party controls work in both directions");
    check(document.documentElement.scrollWidth<=innerWidth+1,"No sideways overflow");
    if(checkout){
      const auth=document.querySelector("#purchase-auth"),wallet=document.querySelector("#wallet-use");
      await wait(()=>auth.getBoundingClientRect().height>0&&wallet.hidden);
      auth.click();
      check(!document.querySelector("#account-access").hidden,"Logged-out customer can open the test sign-in panel from reservation");
      document.querySelector("#account-close").click();
      check(document.querySelector("#account-access").hidden,"Reservation sign-in can be dismissed");
    }

    document.querySelector("#branch-back").click();check(route.hidden,"No stale direction after closing");
    if(fallback)document.querySelectorAll(".pin")[1].dispatchEvent(new KeyboardEvent("keydown",{key:"Enter",bubbles:true}));else document.querySelectorAll(".open-map-pin")[1].click();destination("28.9626,50.835");
    await wait(()=>document.querySelector(".slot-chip"));
    document.querySelector(".slot-chip").click();
    check(document.querySelector("#slot-status").textContent.length>0,"Slot selection sends a visible status");
    if(pwa){
      const worker=await Promise.race([navigator.serviceWorker.ready,new Promise(resolve=>setTimeout(()=>resolve(null),3000))]);
      check(worker?.active&&new URL(worker.scope).origin===location.origin,"public service worker is active on test origin");
      const manifest=await (await fetch(document.querySelector('link[rel="manifest"]').href)).json();
      check(manifest.dir==="rtl"&&manifest.lang==="fa"&&manifest.start_url==="/"&&manifest.display==="standalone"&&
        manifest.icons.some(i=>i.sizes==="192x192")&&manifest.icons.some(i=>i.sizes==="512x512"),"public optional install manifest");
      const opener=document.querySelector("#app-tools-open"), btn=document.querySelector("#app-install"), panel=document.querySelector("#app-tools");
      opener.click();
      check(!panel.hidden&&opener.getAttribute("aria-expanded")==="true","open optional install help");
      let asked=0;
      const installEvent=new Event("beforeinstallprompt",{cancelable:true});
      installEvent.prompt=async()=>{asked++;};installEvent.userChoice=Promise.resolve({outcome:"dismissed"});
      window.dispatchEvent(installEvent);
      check(installEvent.defaultPrevented&&asked===0&&!btn.hidden,"never prompts until explicit button press");
      btn.click();
      await wait(()=>document.querySelector("#app-install-note").textContent.includes("نصب لغو شد"));
      check(asked===1&&btn.hidden,"dismissed install leaves the site usable");
      document.dispatchEvent(new KeyboardEvent("keydown",{key:"Escape",bubbles:true}));
      check(panel.hidden&&document.activeElement===opener,"keyboard closes install panel and restores focus");
      document.body.dataset.pwaResult="PASS-optional-install";
    }

    check(performance.getEntriesByType("resource").every(e=>[location.origin,"https://tiles.openfreemap.org"].includes(new URL(e.name).origin)),"No unsupported map provider");
    document.body.dataset.testResult=fallback?"PASS-openfreemap-fallback":"PASS-openfreemap-live";
  }catch(e){document.body.dataset.testResult="FAIL "+e.message;}
}).toString()+")("+JSON.stringify(fallback)+","+JSON.stringify(checkout)+","+JSON.stringify(pwa)+");";
const server=http.createServer((req,res)=>{
  let origin="http://"+host+":"+server.address().port;
  const send=(code,v,t)=>{res.writeHead(code,{"Content-Type":t+"; charset=utf-8","Cache-Control":"no-store","Referrer-Policy":"no-referrer","Content-Security-Policy":"default-src 'self'; worker-src 'self'; img-src 'self' data: blob: "+(fallback?"":"https://tiles.openfreemap.org")+"; connect-src 'self' "+(fallback?"":"https://tiles.openfreemap.org")});res.end(v);};
  if(req.method!=="GET"||req.headers.host!==new URL(origin).host)return send(403,"{}","application/json");
  const u=new URL(req.url,origin),p=u.pathname;
  if(p==="/api/discovery")return send(200,JSON.stringify({preview:checkout,offers}),"application/json");
  if(/^\/api\/discovery\/branch\/demo-[12]$/.test(p)){
     const list=[
        {time:"18:00",startsUtc:"2026-12-15T14:30:00Z",tables:1,minimumRial:2300000},
        {time:"18:30",startsUtc:"2026-12-15T15:00:00Z",tables:2,minimumRial:2500000}
     ];
     return send(200,JSON.stringify({menu:[],slots:Number(u.searchParams.get("party"))>=3?list.slice(0,1):list,preview:checkout}),"application/json");
  }
  if(p==="/api/discovery/preview/session")return send(200,'{"signedIn":false}',"application/json");
  if(!manual&&p==="/test.js")return send(200,test,"text/javascript");
  let f=p==="/"?"index.html":p.slice(1);
  if(!permit.has(f))return send(404,"","text/plain");
  let body=fs.readFileSync(path.join(root,f));
  if(!manual&&f==="index.html")body=body.toString("utf8").replace("</body>",'<script src="/test.js" defer></script></body>');
  send(200,body,assets[path.extname(f)]);
});
server.listen(manual?5214:0,host,async()=>{
  console.log("Local directions preview: http://"+host+":"+server.address().port+"/");
  if(manual)return;
  try{
    const exe=path.join(process.env.ProgramFiles,"Google/Chrome/Application/chrome.exe");
    const profile=fs.mkdtempSync(path.join(os.tmpdir(),"kafe-directions-"));

    const child=spawn(exe,["--headless=new","--use-gl=angle","--use-angle=swiftshader","--enable-unsafe-swiftshader","--no-first-run","--disable-background-networking",...(fallback?["--no-proxy-server","--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1"]:[]),"--user-data-dir="+profile,"--window-size=1360,900","--remote-debugging-port=0","about:blank"],{windowsHide:true});
    child.on("error",e=>console.error(e.message));
    child.stderr.resume();child.stdout.resume();
    const sleep=ms=>new Promise(r=>setTimeout(r,ms));
    let ws;
    try{
       const active=path.join(profile,"DevToolsActivePort");
       for(let i=0;i<80&&!fs.existsSync(active);i++)await sleep(100);
       const port=fs.readFileSync(active,"utf8").split(/\r?\n/)[0];
       const targets=await (await fetch("http://127.0.0.1:"+port+"/json/list")).json();
       ws=new WebSocket(targets.find(x=>x.type==="page").webSocketDebuggerUrl);
       await new Promise((ok,bad)=>{ws.addEventListener("open",ok,{once:true});ws.addEventListener("error",bad,{once:true});});
       let id=0;const inflight=new Map(),notes=[];
       ws.addEventListener("message",e=>{
          const p=JSON.parse(e.data);
          if(p.id&&inflight.has(p.id)){const f=inflight.get(p.id);inflight.delete(p.id);f(p);}
          if(p.method==="Log.entryAdded" && p.params.entry.level==="error")notes.push(p.params.entry.text);
          if(p.method==="Runtime.exceptionThrown")notes.push(p.params.exceptionDetails.exception?.description??p.params.exceptionDetails.text);
          if(p.method==="Runtime.consoleAPICalled" && p.params.type==="error")notes.push(p.params.args.map(a=>a.description??a.value).join(" "));
       });
       const call=(method,params={})=>new Promise(resolve=>{inflight.set(++id,resolve);ws.send(JSON.stringify({id,method,params}));});
       for(const domain of ["Page","Runtime","Log"])await call(domain+".enable");
       if(process.argv.includes("--mobile"))await call("Emulation.setDeviceMetricsOverride",{width:390,height:844,deviceScaleFactor:1,mobile:true});
       await call("Page.navigate",{url:"http://"+host+":"+server.address().port+"/"});
       let value;
       for(let i=0;i<150;i++){
          value=(await call("Runtime.evaluate",{expression:"document.body?.dataset.testResult||''",returnByValue:true})).result?.result?.value;
          if(value)break;
          await sleep(200);
       }
       if(value!==(fallback?"PASS-openfreemap-fallback":"PASS-openfreemap-live")){
          console.error(notes.slice(0,12));
          const state=await call("Runtime.evaluate",{expression:"JSON.stringify({ready:document.querySelector('#openfreemap')?.className, map:typeof maplibregl, count:document.querySelectorAll('.result button').length, info:performance.getEntriesByType('resource').map(e=>[new URL(e.name).pathname,e.responseStatus]).slice(-25)})",returnByValue:true});
          console.error(state.result?.result?.value);
          process.exitCode=1;
       }
       if(value==="PASS-openfreemap-live" && process.env.KAFE2_CITY_SCREENSHOT==="1"){
          const out=await call("Page.captureScreenshot",{format:"png",fromSurface:true});
          fs.writeFileSync(path.resolve(__dirname,"../artifacts/discovery-controls-"+(process.argv.includes("--mobile")?"mobile":"desktop")+".png"),Buffer.from(out.result.data,"base64"));
       }
       console.log(value??"FAIL: No browser result");
    }finally{ws?.close();child.kill();server.close();}

  }catch(e){console.error(e.message);process.exitCode=1;server.close();}
});
