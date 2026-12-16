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
 const discover=fs.readFileSync("src/Kafe2.Web/wwwroot/discovery.js","utf8");
 check(discover.indexOf("if(origin===start)window.KafeGoogleMap.useLocal()")<discover.indexOf("await window.KafeGoogleMap.route(start,offer)") &&
       discover.indexOf("await window.KafeStreetMap.route(start,to)")>discover.indexOf("await window.KafeGoogleMap.route(start,offer)"),
       "customer UI keeps precise location local, and retries the same route through local data");
})().catch(err=>{console.error(err.message);process.exitCode=1;});
