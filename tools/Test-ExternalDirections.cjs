"use strict";
const http=require("node:http"),fs=require("node:fs"),path=require("node:path"),os=require("node:os"),{spawn}=require("node:child_process");
const root=path.resolve(__dirname,"../src/Kafe2.Web/wwwroot"),host="127.0.0.1",manual=process.argv.includes("--serve");
const assets={".html":"text/html",".css":"text/css",".js":"text/javascript",".json":"application/json",".woff2":"font/woff2",".svg":"image/svg+xml",".png":"image/png",".webmanifest":"application/manifest+json"};
const permit=new Set(["index.html","typography.css","discovery.css","theme.js","discovery.js","street-map.js","app-install.js","form-feedback.js","sw.js","offline.html","fonts/Vazirmatn.woff2","maps/bushehr-streets.json","cafe-icon.svg","cafe-192.png","cafe-512.png","manifest.webmanifest"]);
const offer=(i,latitude,longitude)=>({branchId:"demo-"+i,offerId:"deal-"+i,branchName:"\u06a9\u0627\u0641\u0647\u0654 \u0646\u0645\u0648\u0646\u0647 "+i,address:"\u0628\u0648\u0634\u0647\u0631",discountBasisPoints:1500,distanceKilometers:i,latitude,longitude,venueType:1});
const offers=[offer(1,28.9709,50.8364),offer(2,28.9626,50.835)];
const test="("+ (async function(){
  const wait=async(test)=>{for(let i=0;i<60;i++){let result=test();if(result)return result;await new Promise(r=>setTimeout(r,80));}throw Error("Timed out waiting for expected UI");};
  const check=(ok,name)=>{if(!ok)throw Error(name);};
  try{
    await wait(()=>document.querySelector("#map.osm-ready")&&document.querySelectorAll(".result button").length===2);
    const map=document.querySelector("#map"), before=map.getAttribute("viewBox");
    document.querySelector("#zoom-in").click();
    check(map.getAttribute("viewBox")!==before,"Full local map still zooms");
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
    document.querySelectorAll(".result button")[0].click();destination("28.9709,50.8364");
    document.querySelector("#branch-back").click();check(route.hidden,"No stale direction after closing");
    document.querySelectorAll(".pin")[1].dispatchEvent(new KeyboardEvent("keydown",{key:"Enter",bubbles:true}));destination("28.9626,50.835");
    check(performance.getEntriesByType("resource").every(e=>new URL(e.name).origin===location.origin),"No external request before click");
    document.body.dataset.testResult="PASS-external-directions";
  }catch(e){document.body.dataset.testResult="FAIL "+e.message;}
}).toString()+")();";
const server=http.createServer((req,res)=>{
  let origin="http://"+host+":"+server.address().port;
  const send=(code,v,t)=>{res.writeHead(code,{"Content-Type":t+"; charset=utf-8","Cache-Control":"no-store"});res.end(v);};
  if(req.method!=="GET"||req.headers.host!==new URL(origin).host)return send(403,"{}","application/json");
  const u=new URL(req.url,origin),p=u.pathname;
  if(p==="/api/discovery")return send(200,JSON.stringify({preview:false,offers}),"application/json");
  if(/^\/api\/discovery\/branch\/demo-[12]$/.test(p))return send(200,'{"menu":[],"slots":[],"preview":false}',"application/json");
  if(!manual&&p==="/test.js")return send(200,test,"text/javascript");
  let f=p==="/"?"index.html":p.slice(1);
  if(!permit.has(f))return send(404,"","text/plain");
  let body=fs.readFileSync(path.join(root,f));
  if(!manual&&f==="index.html")body=body.toString("utf8").replace("</body>",'<script src="/test.js" defer></script></body>');
  send(200,body,assets[path.extname(f)]);
});
server.listen(manual?5212:0,host,async()=>{
  console.log("Local directions preview: http://"+host+":"+server.address().port+"/");
  if(manual)return;
  try{
    const exe=path.join(process.env.ProgramFiles,"Google/Chrome/Application/chrome.exe");
    const profile=fs.mkdtempSync(path.join(os.tmpdir(),"kafe-directions-"));
    const child=spawn(exe,["--headless=new","--disable-gpu","--no-first-run","--disable-background-networking","--user-data-dir="+profile,"--window-size=1360,900","--virtual-time-budget=12000","--dump-dom","http://"+host+":"+server.address().port+"/"],{windowsHide:true});
    let dom="";child.stdout.on("data",x=>dom+=x.toString());
    let err="";child.stderr.on("data",x=>err=(err+x.toString()).slice(-2500));
    child.on("error",e=>{console.error(e.message);process.exitCode=1;server.close();});
    child.on("close",(exit)=>{const result=dom.match(/data-test-result="([^"]+)"/)?.[1];console.log(result??"FAIL: No browser result");if(result!=="PASS-external-directions"){console.error({exit,err,dom:dom.slice(0,320)});process.exitCode=1;}server.close();});
  }catch(e){console.error(e.message);process.exitCode=1;server.close();}
});