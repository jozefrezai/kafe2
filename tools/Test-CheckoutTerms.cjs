"use strict";
const http=require("node:http"),fs=require("node:fs"),path=require("node:path"),os=require("node:os"),{spawn}=require("node:child_process");
const root=path.resolve(__dirname,"../src/Kafe2.Web/wwwroot"),host="127.0.0.1",manual=process.argv.includes("--serve"), fallback=process.argv.includes("--fallback"),checkout=true;
const assets={".html":"text/html",".css":"text/css",".js":"text/javascript",".json":"application/json",".woff2":"font/woff2",".svg":"image/svg+xml",".png":"image/png",".webmanifest":"application/manifest+json"};
const permit=new Set(["openfreemap.js","vendor/maplibre-5.24.0/maplibre-gl-csp.js","vendor/maplibre-5.24.0/maplibre-gl-csp-worker.js","vendor/maplibre-5.24.0/maplibre-gl.css","index.html","typography.css","discovery.css","theme.js","discovery.js","street-map.js","app-install.js","form-feedback.js","sw.js","offline.html","fonts/Vazirmatn.woff2","maps/bushehr-streets.json","cafe-icon.svg","cafe-192.png","cafe-512.png","manifest.webmanifest"]);
const offer=(i,latitude,longitude)=>({branchId:"demo-"+i,offerId:"deal-"+i,branchName:"\u06a9\u0627\u0641\u0647\u0654 \u0646\u0645\u0648\u0646\u0647 "+i,address:"\u0628\u0648\u0634\u0647\u0631",discountBasisPoints:1500,distanceKilometers:i,latitude,longitude,venueType:1});
const offers=[offer(1,28.9709,50.8364),{...offer(2,28.9626,50.835),branchName:"رستوران نمونه",venueType:2,discountBasisPoints:2000}];
const test="("+ (async function(fallback,checkout){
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

    const pinSelector=fallback?".pin":".open-map-pin";
    function findKind(kind){return document.querySelector(pinSelector+'[data-venue-kind="'+kind+'"]');}
    const cafe=await wait(()=>findKind("cafe")),restaurant=await wait(()=>findKind("restaurant"));
    check(cafe.querySelector(".ui-icon path").getAttribute("d")!==restaurant.querySelector(".ui-icon path").getAttribute("d"),"Cafe and restaurant use different SVG shapes");
    check(cafe.getAttribute("aria-label").startsWith("\u06a9\u0627\u0641\u0647")&&
      restaurant.getAttribute("aria-label").startsWith("\u0631\u0633\u062a\u0648\u0631\u0627\u0646"),"Each pin names its business category for screen readers");
    check(cafe.querySelector(fallback?".pin-discount":".open-pin-discount").textContent.includes("٪")&&
      restaurant.querySelector(fallback?".pin-discount":".open-pin-discount").textContent.includes("٪"),"Both pins retain their discount badges");
    document.querySelector('button[data-venue="2"]').click();
    await wait(()=>document.querySelectorAll(pinSelector).length===1 && findKind("restaurant")&&!findKind("cafe"));
    check(document.querySelector('button[data-venue="2"]').getAttribute("aria-pressed")==="true","Restaurant filter shows its own marker only");
    document.querySelector('button[data-venue=""]').click();
    await wait(()=>findKind("cafe")&&findKind("restaurant")&&document.querySelectorAll(".result button").length===2);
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
    const menu=document.querySelector("#branch-menu");
    const mode=document.querySelector("#order-mode");
    await wait(()=>mode.options.length===3&&menu.children.length===4);
    check(menu.textContent.includes("\u0627\u0633\u067e\u0631\u0633\u0648")&&menu.textContent.includes("\u0646\u0627\u0645\u0648\u062c\u0648\u062f"),
      "Menu shows item prices and sold-out status");
    check(![...mode.options].some(o=>o.value==="cake-out"),"Sold-out item cannot be selected for preorder");
    mode.value="breakfast-1";mode.dispatchEvent(new Event("change",{bubbles:true}));
    document.querySelectorAll(".slot-chip")[0].click();
    document.querySelector("#purchase-auth").click();
    check(document.querySelector("#test-receipt").textContent.includes("\u0627\u0646\u062a\u062e\u0627\u0628 \u0622\u0632\u0645\u0627\u06cc\u0634\u06cc")&&
      document.querySelector("#account-access").hidden,"Selecting a menu item and time gives a local review, not a login or financial action");

    document.querySelector("#branch-back").click();check(route.hidden,"No stale direction after closing");
    if(fallback)document.querySelectorAll(".pin")[1].dispatchEvent(new KeyboardEvent("keydown",{key:"Enter",bubbles:true}));else document.querySelectorAll(".open-map-pin")[1].click();destination("28.9626,50.835");
    await wait(()=>document.querySelector(".slot-chip"));
    document.querySelector(".slot-chip").click();
    check(document.querySelector("#slot-status").textContent.length>0,"Slot selection sends a visible status");
    check(performance.getEntriesByType("resource").every(e=>[location.origin,"https://tiles.openfreemap.org"].includes(new URL(e.name).origin)),"No unsupported map provider");

    const color=(e,p)=>getComputedStyle(e)[p];
    check(color(document.querySelector(".map-chips button[aria-pressed=true]"),"backgroundColor")==="rgb(11, 87, 208)","Blue active map filter");
    if(!fallback)check(color(document.querySelector(".open-map-pin"),"backgroundColor")==="rgb(11, 87, 208)"&&
      color(document.querySelector(".open-map-pin[aria-pressed=true]"),"backgroundColor")==="rgb(8, 66, 160)","Blue ordinary and selected pins remain distinct");
    await wait(()=>color(document.querySelector(".slot-chip[aria-pressed=true]"),"backgroundColor")==="rgb(232, 240, 254)");
    check(color(document.querySelector("#panel"),"backgroundColor")==="rgb(255, 255, 255)","White readable map panel");
    const theme=document.querySelector("#theme");
    theme.click();theme.click();
    check(document.documentElement.dataset.theme==="dark"&&color(document.querySelector("#panel"),"backgroundColor")==="rgb(28, 38, 57)","Existing dark switch uses cool dark surfaces");
    theme.click();

    const summary=document.querySelector("#test-purchase-terms");
    const payment=document.querySelector("#payment-options");
    payment.hidden=false;document.querySelector("#simulation-options").hidden=true;
    const q={localTime:"16:00",minimumRial:780000,
      cancellation:{overTwentyFourHours:9100,sixToTwentyFourHours:8500,twoToSixHours:6000,underTwoHours:2500},
      noShowManualRefundBasisPoints:0};
    showReservationTerms(q);
    const selection=()=>[...summary.querySelectorAll(".refund-row dd")].map(e=>e.textContent).join(",");
    check(selection()==="۹۱٪,۸۵٪,۶۰٪,۲۵٪","Refund rows are based on server quote, not hardcoded");
    check(summary.querySelector(".reservation-facts").textContent.includes("۷۸٬۰۰۰ تومان")&&
      summary.querySelectorAll(".reservation-no-show p").length===1,"Positive minimum and disabled no-show request");
    q.minimumRial=0;q.cancellation={overTwentyFourHours:10000,sixToTwentyFourHours:9000,twoToSixHours:7000,underTwoHours:5000};
    q.noShowManualRefundBasisPoints=5000;
    showReservationTerms(q);
    check(selection()==="۱۰۰٪,۹۰٪,۷۰٪,۵۰٪"&&summary.querySelector(".reservation-facts").textContent.includes("بدون حداقل"),
      "All four user example rates and the no-minimum condition are retained");
    check(summary.querySelector("bdi").textContent==="۱۶:۰۰"&&summary.querySelector(".reservation-no-show p:last-child").textContent.includes("تأیید مدیر"),"Local booking time and manual no-show approval remain clear");
    check(summary.getBoundingClientRect().width>0&&summary.scrollWidth<=summary.clientWidth+1&&summary.querySelectorAll(".refund-row").length===4,
      "The compact policy is visible without horizontal overflow");
    summary.scrollIntoView({block:"start"});
    document.body.dataset.testResult=fallback?"PASS-venue-icons-fallback":"PASS-readable-checkout-terms";
  }catch(e){document.body.dataset.testResult="FAIL "+e.message;}
}).toString()+")("+JSON.stringify(fallback)+","+JSON.stringify(checkout)+");";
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
     const lunch=p.endsWith("-2");
     const menu=[
        {variantId:"coffee-1",name:"اسپرسو",size:"تک",priceRial:950000,inStock:true},
        {variantId:"breakfast-1",name:lunch?"املت بوشهری":"صبحانهٔ بوشهری",size:"یک‌نفره",priceRial:lunch?2600000:2850000,inStock:true},
        {variantId:"cake-out",name:"کیک شکلاتی",size:"یک برش",priceRial:1350000,inStock:false}
     ];
     return send(200,JSON.stringify({menu,slots:Number(u.searchParams.get("party"))>=3?list.slice(0,1):list,preview:checkout}),"application/json");
  }
  if(p==="/api/discovery/preview/session")return send(200,'{"signedIn":false}',"application/json");
  if(p==="/demo-menu.js")return send(200,fs.readFileSync(path.join(__dirname,"Demo-DiscoveryMenu.js")),"text/javascript");
  if(!manual&&p==="/test.js")return send(200,test,"text/javascript");
  const extra={"/ops.html":path.join(root,"ops.html"),"/ops.js":path.join(root,"ops.js"),
     "/growth-v2.html":path.join(root,"../PreviewAssets/growth-v2.html"),"/growth-v2.css":path.join(root,"../PreviewAssets/growth-v2.css"),
     "/growth-v2.js":path.join(root,"../PreviewAssets/growth-v2.js"),
     "/customer.html":path.join(__dirname,"Kafe2.Phase10Probe/CustomerV3Demo.html"),
     "/demo.css":path.join(__dirname,"Kafe2.Phase10Probe/CustomerV3Demo.css"),
     "/demo.js":path.join(__dirname,"Kafe2.Phase10Probe/CustomerV3Demo.js")};
  if(extra[p])return send(200,fs.readFileSync(extra[p]),assets[path.extname(p)]);
  let f=p==="/"?"index.html":p.slice(1);
  if(!permit.has(f))return send(404,"","text/plain");
  let body=fs.readFileSync(path.join(root,f));
  if(f==="index.html"){
     let markup=body.toString("utf8");
     markup=markup.replace("</body>",'<script src="/demo-menu.js" defer></script>'+(manual?"":'<script src="/test.js" defer></script>')+"</body>");
     body=markup;
  }
  send(200,body,assets[path.extname(f)]);
});
server.listen(manual?5218:0,host,async()=>{
  console.log("Local directions preview: http://"+host+":"+server.address().port+"/");
  if(manual)return;
  try{
    const exe=path.join(process.env.ProgramFiles,"Google/Chrome/Application/chrome.exe");
    const profile=fs.mkdtempSync(path.join(os.tmpdir(),"kafe-directions-"));

    const child=spawn(exe,["--headless=new","--use-gl=angle","--use-angle=swiftshader","--enable-unsafe-swiftshader","--no-first-run","--disable-background-networking","--user-data-dir="+profile,"--window-size=1360,900","--remote-debugging-port=0","about:blank"],{windowsHide:true});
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
       if(value!==(fallback?"PASS-venue-icons-fallback":"PASS-readable-checkout-terms")){
          console.error(notes.slice(0,12));
          const state=await call("Runtime.evaluate",{expression:"JSON.stringify({ready:document.querySelector('#openfreemap')?.className, map:typeof maplibregl, count:document.querySelectorAll('.result button').length, info:performance.getEntriesByType('resource').map(e=>[new URL(e.name).pathname,e.responseStatus]).slice(-25)})",returnByValue:true});
          console.error(state.result?.result?.value);
          process.exitCode=1;
       }
       if(value==="PASS-readable-checkout-terms" && process.env.KAFE2_CITY_SCREENSHOT==="1"){
          const out=await call("Page.captureScreenshot",{format:"png",fromSurface:true});
          fs.writeFileSync(path.resolve(__dirname,"../artifacts/checkout-terms-"+(process.argv.includes("--mobile")?"mobile":"desktop")+".png"),Buffer.from(out.result.data,"base64"));
       }

       if(value==="PASS-readable-checkout-terms"){
          const conditions=[
            ["/ops.html", "document.querySelector('.ops-page .filters button') && getComputedStyle(document.querySelector('.ops-page .filters button')).backgroundColor==='rgb(11, 87, 208)'"],
            ["/offline.html","document.querySelector('main') && getComputedStyle(document.body).backgroundColor==='rgb(248, 250, 253)'"],
            ["/growth-v2.html","document.querySelector('.top') && getComputedStyle(document.querySelector('.top')).backgroundColor==='rgb(8, 66, 160)'"],
            ["/customer.html","document.querySelector('.hero') && getComputedStyle(document.querySelector('.hero')).backgroundColor==='rgb(8, 66, 160)'"]
          ];
          for(const [suffix, expression] of conditions){
            await call("Page.navigate",{url:"http://"+host+":"+server.address().port+suffix});
            let passed=false;
            for(let retry=0;retry<30;retry++){
              const condition=(await call("Runtime.evaluate",{expression,returnByValue:true})).result?.result?.value;
              if(condition){passed=true;break;}
              await sleep(100);
            }
            if(!passed){console.error("Page palette failed:",suffix);process.exitCode=1;break;}
            console.log("PASS palette "+suffix);
          }
       }
       console.log(value??"FAIL: No browser result");
    }finally{ws?.close();child.kill();server.close();}

  }catch(e){console.error(e.message);process.exitCode=1;server.close();}
});