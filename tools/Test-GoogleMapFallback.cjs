"use strict";
const vm=require("node:vm"),fs=require("node:fs"),a=require("node:assert/strict");
const code=fs.readFileSync("src/Kafe2.Web/wwwroot/google-map.js","utf8");
const check=(x,s)=>{a.ok(x,s);console.log("PASS: "+s);};
const tick=ms=>new Promise(r=>setTimeout(r,ms));
async function build(mode){
 const container={hidden:true,style:{},replaceChildren(){}},caption={textContent:"initial"};
 let scriptCount=0, events=0;
 const window={dispatchEvent:()=>events++};
 const good={Map:class{getZoom(){return 13}setZoom(){}setCenter(){}fitBounds(){}},
  AdvancedMarkerElement:class{addListener(){}},
  Route:{computeRoutes:async()=>{
     if(mode==="routeUnavailable")throw new Error("offline");
     if(mode==="empty")return {routes:[]};
     return {routes:[{path:[{lat:28,lng:50}],createPolylines:()=>[{setMap(){}}]}]};
  }},
  LatLngBounds:class{extend(){}}
 };
 const maps={importLibrary:async name=>mode==="importTimeout"&&name==="marker"?await new Promise(()=>{}):good,
   event:{addListenerOnce:(_,event,cb)=>{a.equal(event,"tilesloaded");if(mode!=="noTiles")queueMicrotask(cb);}}
 };
 const local={style:{},aria:false,setAttribute(){this.aria=true},removeAttribute(){this.aria=false},classList:{contains:()=>true}};
 const attribution={hidden:false};
 const doc={getElementById:id=>({"google-map":container,"map-mode":caption,"map":local,"map-attribution":attribution})[id],
   createElement:()=>({isConnected:false,remove(){this.isConnected=false;}}),
   head:{append(s){
     scriptCount++;s.isConnected=true;
     a.equal(new URL(s.src).hostname,"maps.googleapis.com");
     queueMicrotask(()=>{
       if(mode==="scriptFailure")s.onerror();
       else if(mode==="authFailure")window.gm_authFailure();
       else if(mode!=="scriptTimeout"){window.google={maps};window.kafeGoogleMapReady();}
     });
   }}
 };
 const fetch=async()=>{
   if(mode==="fetchFailure")throw new Error("offline");
   return {ok:true,json:async()=>mode==="disabled"?{enabled:false}:{enabled:true,publicKey:"FAKE",mapId:"FAKE"}};
 };
 vm.runInNewContext(code,{document:doc,window,Event,URL,URLSearchParams,AbortController,fetch,
    setTimeout:(fn,delay)=>setTimeout(fn,Math.max(1,delay/100)),clearTimeout});
 const api=window.KafeGoogleMap;api.render([{latitude:28.9,longitude:50.8,branchId:"safe",branchName:"test"}],()=>{});
 await tick(["noTiles","scriptTimeout","importTimeout"].includes(mode)?110:5);
 return {api,container,caption,window,scriptCount,local,attribution,events:()=>events};
}
(async()=>{
 for(const mode of ["disabled","fetchFailure","scriptFailure","authFailure","scriptTimeout","importTimeout","noTiles"]){
    const t=await build(mode);
    check(t.container.hidden&&!t.api.available(),mode+" keeps the local map");
    if(["disabled","fetchFailure"].includes(mode))check(t.scriptCount===0,mode+" makes no request to a Google host");
 }
 const good=await build("healthy");
 check(!good.container.hidden&&good.api.available()&&good.events()===1,"healthy provider becomes visible only after tiles are ready");
 check(good.container.style.zIndex==="1"&&good.local.style.visibility==="hidden"&&good.local.aria&&good.attribution.hidden,
    "eligible Google tiles become the one map background, above the old layer and below app controls");
 check(await good.api.route([28.9,50.7],{latitude:28.91,longitude:50.8}),"healthy Google test stub supplies an advisory route");
 good.window.gm_authFailure();
 check(good.container.hidden&&!good.api.available(),"late authorization failure switches back");
 check(good.local.style.visibility===""&&!good.local.aria&&!good.attribution.hidden,
    "fallback brings back the original map layer, accessibility and attribution");
 for(const mode of ["routeUnavailable","empty"]){
    const t=await build(mode);
    check(t.api.available()&&!(await t.api.route([28.9,50.7],{latitude:28.91,longitude:50.8}))&&t.container.hidden,
      mode+" returns to local routing");
 }
 const privateOrigin=await build("healthy");privateOrigin.api.useLocal();
 check(!privateOrigin.api.available(),"precise-origin handling can switch to local without starting a Google route");
 // UI-13 §07: the public map falls back locally, directions open separately.
 await publicDirections();
})().catch(err=>{console.error(err.message);process.exitCode=1;});

async function publicDirections(){
 const path=require("node:path");
 const {chromium}=require(process.env.KAFE2_PLAYWRIGHT_CORE||"playwright-core");
 const root=path.resolve("src/Kafe2.Web/wwwroot");
 const origin="http://127.0.0.1:5197";
 const offers=[[28.9709,50.8364],[28.9626,50.835]].map(([latitude,longitude],i)=>({
  branchId:"demo-"+i,offerId:"deal-"+i,branchName:"نمونه "+i,address:"بوشهر",
  discountBasisPoints:1500,distanceKilometers:i+1,latitude,longitude,venueType:1
 }));
 const browser=await chromium.launch({channel:"chrome",headless:true,
  args:["--disable-background-networking","--no-proxy-server","--host-resolver-rules=MAP * ~NOTFOUND"]});
 try{
  const context=await browser.newContext({serviceWorkers:"block"});
  context.setDefaultTimeout(15000);
  const destinations=[];
  let blockedStyle=false;
  await context.route("**/*",route=>{
   const req=route.request(),u=new URL(req.url());
   if(u.hostname==="tiles.openfreemap.org"){
    blockedStyle=true;
    return route.abort();
   }
   if(u.origin==="https://www.google.com" && req.isNavigationRequest()){
    destinations.push({url:u.href,referrer:req.headers().referer});
    return route.fulfill({contentType:"text/html",body:"<title>Offline destination</title>"});
   }
   if(u.origin!==origin||req.method()!=="GET")return route.abort();
   if(u.pathname==="/api/discovery")return route.fulfill({json:{preview:false,offers}});
   const file=path.resolve(root,u.pathname==="/"?"index.html":u.pathname.slice(1));
   if(!file.startsWith(root+path.sep)||!fs.existsSync(file)||!fs.statSync(file).isFile())
    return route.fulfill({status:404,body:""});
   return route.fulfill({path:file});
  });
  const page=await context.newPage();
  await page.goto(origin+"/");
  await page.waitForFunction(()=>document.querySelector("#map.osm-ready") &&
   !document.querySelector("#openfreemap").childElementCount &&
   document.querySelectorAll(".result button").length===2);
  check(blockedStyle && await page.locator("#map").isVisible(),"OpenFreeMap outage leaves the local map visible");
  a.equal(await page.locator("script[src*=google]").count(),0);
  for(const [i,coords] of ["28.9709,50.8364","28.9626,50.835"].entries()){
   if(i===0)await page.locator(".result button").first().click();
   else await page.locator(".pin").nth(1).press("Enter");
   const link=page.locator("#route a.directions-link");
   a.equal(await link.getAttribute("target"),"_blank");
   const rel=(await link.getAttribute("rel")).split(/\s+/);
   a.ok(rel.includes("noopener")&&rel.includes("noreferrer"));
   a.equal(destinations.length,i);
   const [tab]=await Promise.all([context.waitForEvent("page"),link.click()]);
   await tab.waitForLoadState();
   const expected=new URL("https://www.google.com/maps/dir/");
   expected.searchParams.set("api","1");
   expected.searchParams.set("destination",coords);
   a.deepEqual(destinations[i],{url:expected.href,referrer:undefined});
   a.equal(tab.url(),expected.href);
   a.equal(await tab.evaluate(()=>window.opener===null),true);
   a.equal(page.url(),origin+"/");
   await tab.close();
   await page.locator("#branch-back").click();
   check(await page.locator("#route").isHidden(),"Separate tab for selected destination "+coords+" without user origin or stale directions");
  }
  a.equal(destinations.length,2);
 }finally{await browser.close();}
}
