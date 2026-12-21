"use strict";
// Proves the standalone preview only. No application server, SQL or payment service is reachable.
const assert=require("node:assert/strict"), fs=require("node:fs"), path=require("node:path"),http=require("node:http"),{spawn}=require("node:child_process");
const pause=ms=>new Promise(r=>setTimeout(r,ms));
const dir=path.resolve(__dirname,"../src/Kafe2.Web");
const draft=process.argv.includes("--draft-fixture"),live=process.argv.includes("--live-proof");
let waitSession;
const fixture={
 latestRevision:2,publishedRevision:1,
 floors:[{floorId:"f1",label:"One",widthMm:6400,heightMm:4200},{floorId:"f2",label:"Two",widthMm:4800,heightMm:3100}],
 inventory:["t1","t2","t3"].map(seatId=>({seatId,label:seatId,widthMm:960,depthMm:760,capacity:2})),
 placements:[{floorId:"f1",seatId:"t1",xmm:1600,ymm:1400,rotationDegrees:0},{floorId:"f2",seatId:"t2",xmm:2600,ymm:1400,rotationDegrees:0}]
};
const attempts=[];
let rejectCode=0;
const json=(res,status,value)=>res.writeHead(status,{"Content-Type":"application/json","Cache-Control":"no-store"}).end(JSON.stringify(value));
const assets={
 "/":["PreviewAssets/restaurant-plan-editor.html","text/html"],
 "/restaurant-plan-editor.css":["PreviewAssets/restaurant-plan-editor.css","text/css"],
 "/restaurant-plan-editor.js":["PreviewAssets/restaurant-plan-editor.js","application/javascript"],
 "/restaurant-plan-geometry.js":["wwwroot/restaurant-plan-geometry.js","application/javascript"],
 "/fonts/Vazirmatn.woff2":["wwwroot/fonts/Vazirmatn.woff2","font/woff2"]
};
const output=path.resolve(__dirname,"../artifacts");
const scratch=fs.mkdtempSync(path.join(output,"phase11-floor-ui-"));
const profile=path.join(scratch,"profile");
const server=http.createServer((req,res)=>{
 if(req.headers.host!=="127.0.0.1:"+server.address().port||req.socket.remoteAddress!=="127.0.0.1")
   return res.writeHead(403).end();
 if(draft&&req.url==="/plan-editor/draft"){
  if(req.method==="GET")return json(res,200,fixture);
  if(req.method!=="POST"||req.headers.origin!=="http://"+req.headers.host||req.headers["content-type"]!=="application/json")return json(res,403,{});
  let raw="";req.on("data",b=>{raw+=b;if(raw.length>16000)req.destroy();});
  return req.on("end",()=>{
   const body=JSON.parse(raw);attempts.push(body);
   if(rejectCode){const status=rejectCode;rejectCode=0;return json(res,status,{});}
   if(body.expectedLatestRevision!==fixture.latestRevision)return json(res,409,{});
   fixture.floors=fixture.floors.map(f=>({...f,...body.floors.find(q=>q.floorId===f.floorId)}));
   fixture.placements=body.placements;
   return json(res,200,{revision:++fixture.latestRevision});
  });
 }
 const a=Object.hasOwn(assets,req.url)&&assets[req.url];
 if(req.method!=="GET"||!a)return res.writeHead(404).end();
 res.writeHead(200,{"Content-Type":a[1]+"; charset=utf-8","Cache-Control":"no-store","X-Content-Type-Options":"nosniff","Content-Security-Policy":"default-src 'self'; connect-src "+(draft?"'self'":"'none'")+"; base-uri 'none'; frame-ancestors 'none'"});
 const file=fs.readFileSync(path.join(dir,a[0]));
 res.end(draft&&req.url==="/"?file.toString("utf8").replace("<html ","<html data-plan-mode=\"private\" "):file);
});
(async()=>{
 let origin, pin, token;
 if(live){
  origin=process.env.KAFE2_PLAN_BROWSER_URL;pin=process.env.KAFE2_PLAN_BROWSER_PIN;
  if(!/^https:\/\/127\.0\.0\.1:[1-9][0-9]{0,4}$/.test(origin)||!/^[A-Za-z0-9+/]{43}=$/.test(pin))throw Error("Invalid isolated browser host.");
  let secret="";for await(const chunk of process.stdin){secret+=chunk;if(secret.length>256)throw Error("Invalid synthetic session.");}
  try {waitSession=JSON.parse(secret);} catch {throw Error("Invalid synthetic session.");}
  token=waitSession.owner;if(!/^[A-F0-9]{64}$/.test(token)||!/^[A-F0-9]{64}$/.test(waitSession.customer))throw Error("Invalid synthetic session.");
 }else{
  await new Promise((ok,bad)=>{server.once("error",bad);server.listen(0,"127.0.0.1",ok);});
  origin="http://127.0.0.1:"+server.address().port;
 }
 const browser=spawn(path.join(process.env.ProgramFiles,"Google/Chrome/Application/chrome.exe"),[
   "--headless=new","--no-first-run","--disable-background-networking","--disable-default-apps","--no-proxy-server",
   ...(live?["--ignore-certificate-errors-spki-list="+pin,"--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1"]:[]),
   "--user-data-dir="+profile,"--remote-debugging-port=0","about:blank"
 ],{windowsHide:true});
 browser.stdout.resume();browser.stderr.resume();
 let ws;
 try {
  const marker=path.join(profile,"DevToolsActivePort");
  for(let i=0;i<100&&!fs.existsSync(marker);i++)await pause(75);
  const cdpPort=fs.readFileSync(marker,"utf8").split(/\r?\n/)[0];
  const pages=await (await fetch("http://127.0.0.1:"+cdpPort+"/json/list")).json();
  ws=new WebSocket(pages.find(x=>x.type==="page").webSocketDebuggerUrl);
  await new Promise((ok,bad)=>{ws.addEventListener("open",ok,{once:true});ws.addEventListener("error",bad,{once:true});});
  let id=0;const inflight=new Map(), errors=[], appNetwork=[];
  ws.addEventListener("message",e=>{
    const v=JSON.parse(e.data);
    if(v.id && inflight.has(v.id)){const f=inflight.get(v.id);inflight.delete(v.id);f(v);}
    if(v.method==="Runtime.exceptionThrown")errors.push(v.params.exceptionDetails.text);
    if(v.method==="Network.requestWillBeSent")appNetwork.push(v.params.request);
  });
  const call=(method,params={})=>new Promise((resolve,reject)=>{
    const seq=++id,t=setTimeout(()=>{inflight.delete(seq);reject(Error(method+" timed out"));},7000);
    inflight.set(seq,r=>{clearTimeout(t);r.error?reject(Error(r.error.message)):resolve(r.result);});
    ws.send(JSON.stringify({id:seq,method,params}));
  });
  const ev=async expression=>{
    const result=await call("Runtime.evaluate",{expression,returnByValue:true,awaitPromise:true});
    if(result.exceptionDetails)throw Error(result.exceptionDetails.exception?.description??result.exceptionDetails.text);
    return result.result.value;
  };
  const yes=async (expr,label)=>{assert.equal(await ev(expr),true,label);console.log("PASS: "+label);};
  const go=async()=>{await call("Page.navigate",{url:origin+"/"});for(let i=0;i<75;i++){
    if(await ev("document.querySelectorAll('#tables [data-table]').length===2"))return;
    await pause(100);
  }throw Error("Editor startup failed");};
  const metrics=(width,height,mobile)=>call("Emulation.setDeviceMetricsOverride",{width,height,deviceScaleFactor:1,mobile});
  const pressSpace=async()=>{await call("Input.dispatchKeyEvent",{type:"rawKeyDown",key:" ",code:"Space",windowsVirtualKeyCode:32,nativeVirtualKeyCode:32});await call("Input.dispatchKeyEvent",{type:"keyUp",key:" ",code:"Space",windowsVirtualKeyCode:32,nativeVirtualKeyCode:32});};
  const xy=async selector=>ev("(()=>{const n=document.querySelector("+JSON.stringify(selector)+");n.scrollIntoView({block:'center'});const r=n.getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2};})()");
  for(const scope of ["Network","Runtime","Page"])await call(scope+".enable");
  if(live){
   const until=async (expr,label)=>{for(let i=0;i<80;i++){if(await ev(expr)){console.log("PASS: Browser "+label);return;}await pause(100);}throw Error(label);};
   const widthSweep=async (selector,label)=>{
    const selected=JSON.stringify(selector), widths=[360,390,768,1024,1366,1440,1920];
    for(const width of widths){
     await metrics(width,900,width<=768);
     let valid=false;
     for(let round=0;round<30&&!valid;round++){
      valid=await ev(`(()=>{const root=document.documentElement, el=document.querySelector(${selected});
        return innerWidth===${width}&&root.dir==="rtl"&&root.scrollWidth<=${width}&&el&&el.getBoundingClientRect().width>0;})()`);
      if(!valid)await pause(70);
     }
     if(!valid){
      const size=await ev("({view:innerWidth,scroll:document.documentElement.scrollWidth,dir:document.documentElement.dir,spill:[...document.querySelectorAll('main *')].filter(e=>e.getBoundingClientRect().right>innerWidth+2||e.getBoundingClientRect().left< -2).slice(0,7).map(e=>e.id||e.tagName)})");
      assert.fail(`${label}: at ${width}px, ${JSON.stringify(size)}`);
     }
    }
    console.log("PASS: Browser "+label+" RTL and no horizontal page overflow at "+widths.join(",")+"px");
    await metrics(320,800,true);
   };
   if(process.argv.includes("--finance-report")||process.argv.includes("--finance-platform")){
    const global=process.argv.includes("--finance-platform");
    assert.equal((await call("Network.setCookie",{name:"__Host-kafe2-plan",value:token,url:origin+"/",path:"/",secure:true,httpOnly:true,sameSite:"Strict"})).success,true);
    await metrics(320,800,true);
    await call("Page.navigate",{url:origin+"/restaurant-finance"});
    await until("!document.querySelector('#finance-report')?.hidden && document.querySelector('#finance-filter [type=submit]')?.disabled===false","scoped finance report loads on a narrow phone");
    await ev(`(()=>{const f=document.querySelector('#finance-filter');f.elements.year.value='1403';f.elements.month.value='3';f.elements.scope.value='${global?'platform':'branch'}';f.requestSubmit();})()`);
    if(global){
     await until("!document.querySelector('#finance-platform').hidden && document.querySelector('#finance-reconciliation').textContent.includes('۱٬۲۱۰ تومان و ۹ ریال')","global financial report shows reconciliation and liabilities separately");
    }else{
     await until("document.querySelector('#finance-scope').hidden && document.querySelector('#finance-platform').hidden && document.querySelector('#finance-categories').textContent.includes('۲۸۴٬۵۰۰ تومان و ۵ ریال') && document.querySelector('#finance-cash').textContent.includes('۹٬۵۰۰ تومان و ۳ ریال') && document.documentElement.scrollWidth<=innerWidth","branch report separates exact accrual and cash without global data");
    }
    assert.equal(errors.length,0);
    assert(appNetwork.every(r=>r.method==="GET"&&(!/^https?:/i.test(r.url)||r.url.startsWith(origin+"/"))));
    await ev("document.querySelector('#finance-detail-button').click()");
    await until("document.querySelector('#finance-detail-list').textContent.includes('۲۷۵٬۰۰۰ تومان و ۲ ریال') && document.querySelector('#finance-detail-status').textContent.includes('آماده‌اند') && document.documentElement.scrollWidth<=innerWidth","finance documents open on demand and preserve the exact recorded amount");
    assert.equal(errors.length,0);
    assert(appNetwork.every(r=>r.method==="GET"&&(!/^https?:/i.test(r.url)||r.url.startsWith(origin+"/"))));
    await ev("(()=>{const s=document.querySelector('#finance-center');s.value=[...s.options].find(x=>x.text==='آشپزخانه').value;document.querySelector('#finance-detail-button').click();})()");
    await until("document.querySelectorAll('#finance-detail-list li').length===2 && document.querySelector('#finance-detail-status').textContent.includes('آماده‌اند') && [...document.querySelectorAll('#finance-detail-list li')].every(x=>x.textContent.includes('آشپزخانه'))","center selection limits drilldown to matching rows on a narrow phone");
    await widthSweep('#finance-profit',global?'global finance report':'branch finance report');
    const capture=await call("Page.captureScreenshot",{format:"png",captureBeyondViewport:false});
    fs.writeFileSync(path.join(scratch,global?"global-finance-mobile.png":"branch-finance-mobile.png"),Buffer.from(capture.data,"base64"));
    const xlsx=await ev("document.querySelector('#finance-xlsx').href");
    const print=await ev("document.querySelector('#finance-print').href");
    assert.equal(new URL(xlsx).searchParams.get("format"),"xlsx");
    assert.equal(new URL(print).searchParams.get("scope"),global?"platform":"branch");
    assert.equal(new URL(print).searchParams.get("month"),"3");
    await call("Page.navigate",{url:print});
    await until("document.querySelector('#print-report')?.textContent.includes('PDF') && document.querySelector('main').textContent.includes('2,845,005')","Persian print output uses the selected authorized month");
    await ev("document.fonts.ready.then(()=>true)");
    const pdf=Buffer.from((await call("Page.printToPDF",{printBackground:true,preferCSSPageSize:true})).data,"base64");
    assert.equal(pdf.subarray(0,5).toString(),"%PDF-");
    assert(pdf.length>3000&&pdf.subarray(-64).includes(Buffer.from("%%EOF")));
    assert(appNetwork.every(r=>r.method==="GET"&&(!/^https?:/i.test(r.url)||r.url.startsWith(origin+"/"))));
    console.log("PASS: Browser rendered the selected Persian financial print view to a complete local PDF");
    console.log("PASS: Browser monthly report uses read-only local requests");
    return;
   }
   if(process.argv.includes("--expense-review")){
    assert.equal((await call("Network.setCookie",{name:"__Host-kafe2-plan",value:token,url:origin+"/",path:"/",secure:true,httpOnly:true,sameSite:"Strict"})).success,true);
    await metrics(320,800,true);
    await call("Page.navigate",{url:origin+"/restaurant-expenses"});
    await until("document.querySelector('#expense-manual')?.hidden && [...document.querySelectorAll('#expense-list li')].some(n=>n.textContent.includes('۲۷۵٬۰۰۰ تومان و ۲ ریال')&&n.querySelector('button')) && document.documentElement.scrollWidth<=innerWidth","a separate reviewer sees the expense without access to the recording form");
    const open="Array.from(document.querySelectorAll('#expense-list li')).find(x=>x.textContent.includes('۲۷۵٬۰۰۰ تومان و ۲ ریال')).querySelector('button').click()";
    await ev(open);
    await until("document.querySelector('#expense-review').open && document.querySelector('#expense-review-detail').textContent.includes('۲۷۵٬۰۰۰ تومان و ۲ ریال')","review requires confirmation showing the immutable amount");
    await ev("document.querySelector('#expense-review [value=cancel]').click()");
    assert(appNetwork.every(r=>r.method!=="POST"));
    await ev(open);
    await ev("document.querySelector('#expense-review [value=approve]').click()");
    await until("document.querySelector('#expense-status').textContent.includes('هزینه تأیید شد') && [...document.querySelectorAll('#expense-list li')].some(n=>n.textContent.includes('۲۷۵٬۰۰۰ تومان و ۲ ریال')&&n.textContent.includes('تأییدشده')&&!n.querySelector('button'))","explicit second-person approval refreshes the status and removes the operation");
    assert.equal(errors.length,0);
    assert.deepEqual(appNetwork.filter(r=>r.method==="POST").map(r=>r.url),[origin+"/restaurant-expenses/data/review"]);
    assert(appNetwork.every(r=>!/^https?:/i.test(r.url)||r.url.startsWith(origin+"/")));
    console.log("PASS: Browser expense approval never sends a payment or changes the original amount");
    return;
   }
   if(process.argv.includes("--expenses")){
    assert.equal((await call("Network.setCookie",{name:"__Host-kafe2-plan",value:token,url:origin+"/",path:"/",secure:true,httpOnly:true,sameSite:"Strict"})).success,true);
    await metrics(320,800,true);
    await call("Page.navigate",{url:origin+"/restaurant-expenses"});
    await until("!document.querySelector('#expense-manual')?.hidden && document.querySelector('#expense-list')?.textContent.includes('۹٬۵۰۰ تومان و ۳ ریال') && document.querySelector('#expense-list')?.textContent.includes('در انتظار تأیید') && document.documentElement.scrollWidth<=innerWidth","financial role sees manual and automatic sources separately on a narrow phone");
    await ev("(()=>{const f=document.querySelector('#expense-form');f.elements.category.value=[...f.elements.category.options].find(x=>x.text==='هزینهٔ خدمات').value;f.elements.costCenter.value=[...f.elements.costCenter.options].find(x=>x.text==='آشپزخانه').value;f.elements.when.value='2024-06-05T13:15';f.elements.toman.value='275000';f.elements.remainder.value='2';f.requestSubmit();})()");
    await until("document.querySelector('#expense-status').textContent.includes('هزینه برای بررسی ثبت شد') && document.querySelector('#expense-list').textContent.includes('۲۷۵٬۰۰۰ تومان و ۲ ریال')","manual expense form records exact toman and rial remainder pending approval");
    await call("Page.reload");
    await until("document.querySelector('#expense-list')?.textContent.includes('۲۷۵٬۰۰۰ تومان و ۲ ریال') && document.querySelector('#expense-list')?.textContent.includes('۹٬۵۰۰ تومان و ۳ ریال')","reload preserves both ledger-based and recorded pending expenses");
    assert.equal(errors.length,0);
    assert.deepEqual(appNetwork.filter(r=>r.method==="POST").map(r=>r.url),[origin+"/restaurant-expenses/data"]);
    assert(appNetwork.every(r=>!/^https?:/i.test(r.url)||r.url.startsWith(origin+"/")));
    console.log("PASS: Browser expense screen only sends the explicit pending record to the local workspace");
    return;
   }
   if(process.argv.includes("--manager-usage")){
    assert.equal((await call("Network.setCookie",{name:"__Host-kafe2-plan",value:token,url:origin+"/",path:"/",secure:true,httpOnly:true,sameSite:"Strict"})).success,true);
    await metrics(320,800,true);
    await call("Page.navigate",{url:origin+"/manager-models"});
    await until("document.querySelector('#model-usage-list')?.children.length===1 && document.querySelector('#model-usage-list').textContent.includes('NVIDIA') && document.querySelector('#model-usage-list').textContent.includes('۱۵ تومان') && document.querySelector('#model-usage-status').textContent.includes('به وقت جهانی') && document.documentElement.scrollWidth<=innerWidth","manager usage numbers and simulation labels fit the narrow phone");
    await widthSweep('#model-usage-list','manager model panel');
    await ev("document.querySelector('#model-usage-refresh').click()");
    await until("!document.querySelector('#model-usage-refresh').disabled&&document.querySelector('#model-usage-list').textContent.includes('۲۰')","refresh reads report totals without contacting a model");
    assert(appNetwork.every(r=>!/^https?:/i.test(r.url)||(r.url.startsWith(origin+"/")&&r.method==="GET")));
    console.log("PASS: Browser manager usage page only reads the isolated report");
    await ev("(()=>{const s=document.querySelector('#model-config-provider');s.value='gemini';s.dispatchEvent(new Event('change'));})()");
    await until("!document.querySelector('#model-config-form').hidden && document.querySelector('#model-config-status').textContent.includes('هنوز پیش‌نویسی') && document.documentElement.scrollWidth<=innerWidth","manager selects the provider and edits a planning-only form on a narrow phone");
    await ev("(()=>{const f=document.querySelector('#model-config-form');f.elements.model.value='fixture-browser';f.elements.basePrompt.value='فقط از منوی معتبر پیشنهاد بده.';f.elements.dailyUnits.value='100';f.elements.dailyRial.value='1000';f.elements.monthlyRial.value='2000';f.elements.perCallRial.value='200';f.requestSubmit();})()");
    await until("document.querySelector('#model-config-status').textContent.includes('نسخهٔ ۱') && document.querySelector('#model-config-status').textContent.includes('غیرفعال') && document.querySelector('#model-config-form').elements.dailyRial.value==='1000'","manager explicitly saves the selected provider, base prompt and budget as a disabled draft");
    await call("Page.reload");
    await until("!document.querySelector('#model-config-reload')?.disabled&&document.querySelector('#model-config-provider')?.value==='openai'","manager reloads the settings screen");
    await ev("(()=>{const s=document.querySelector('#model-config-provider');s.value='gemini';s.dispatchEvent(new Event('change'));})()");
    await until("document.querySelector('#model-config-form')?.elements.basePrompt.value==='فقط از منوی معتبر پیشنهاد بده.'","another read displays the persisted base prompt from SQL");
    assert.equal(errors.length,0);
    assert.deepEqual(appNetwork.filter(r=>r.method==="POST").map(r=>r.url),[origin+"/manager-models/drafts/gemini"]);
    assert(appNetwork.every(r=>!/^https?:/i.test(r.url)||r.url.startsWith(origin+"/")));
    console.log("PASS: Browser draft confirmation only writes to the selected local provider configuration");
    return;
   }
   if(process.argv.includes("--owner-suggestion")){
    await metrics(320,800,true);
    assert.equal((await call("Network.setCookie",{name:"__Host-kafe2-plan",value:token,url:origin+"/",path:"/",secure:true,httpOnly:true,sameSite:"Strict"})).success,true);
    await call("Page.navigate",{url:origin+"/"});
    await until("document.querySelector('#owner-suggestion')?.hidden===false && document.querySelector('#owner-suggestion-stats')?.textContent.includes('۵ بازهٔ مشابه') && document.querySelector('#owner-suggestion-reason')?.textContent.includes('صندلی‌های خالی') && document.documentElement.scrollWidth<=innerWidth","same restaurant owner sees the Persian fact-based rationale on a narrow phone");
    assert(appNetwork.every(r=>!/^https?:/i.test(r.url)||(r.url.startsWith(origin+"/")&&r.method==="GET")));
    console.log("PASS: Browser owner rationale is read-only and sends nothing to an external model");
    await ev("document.querySelector('#owner-suggestion-edit').click()");
    await until("!document.querySelector('#owner-suggestion-form').hidden&&document.documentElement.scrollWidth<=innerWidth","owner opens the editable values on a 320-pixel phone");
    await ev("document.querySelector('#owner-suggestion-cancel').click()");
    await until("document.querySelector('#owner-suggestion-form').hidden&&document.querySelector('#owner-suggestion-status').textContent.includes('ذخیره نشد')","discarding unsaved edits leaves the offer untouched");
    assert(appNetwork.every(r=>r.method!=="POST"));
    await ev("document.querySelector('#owner-suggestion-edit').click()");
    await ev("(async()=>{const r=await fetch('/plan-editor/quiet-suggestion');const data=await r.json();const [h,m]=data.localStart.split(':').map(Number);const n=h*60+m+45;const form=document.querySelector('#owner-suggestion-form');form.elements.ends.value=String(Math.floor(n/60)).padStart(2,'0')+':'+String(n%60).padStart(2,'0');form.elements.discount.value='23';form.elements.quota.value='7';form.requestSubmit();return true;})()");
    await until("document.querySelector('#owner-suggestion-draft').textContent.includes('۲۳٪') && document.querySelector('#owner-suggestion-draft').textContent.includes('ظرفیت ۷') && !document.querySelector('#owner-suggestion-reject').hidden","edited terms are saved as pending, not automatically published");
    await call("Page.reload");
    await until("!document.querySelector('#owner-suggestion-reject')?.hidden&&document.querySelector('#owner-suggestion-draft')?.textContent.includes('۲۳٪')","owner reload reads the same persisted terms from SQL");
    await ev("document.querySelector('#owner-suggestion-reject').click()");
    await until("document.querySelector('#owner-suggestion-confirm').open&&document.documentElement.scrollWidth<=innerWidth","reject requires a separate confirmation on the phone");
    await ev("document.querySelector('#owner-suggestion-confirm [value=keep]').click()");
    await until("!document.querySelector('#owner-suggestion-confirm').open&&!document.querySelector('#owner-suggestion-reject').hidden","keeping the draft does not reject it");
    await ev("document.querySelector('#owner-suggestion-reject').click();document.querySelector('#owner-suggestion-confirm-reject').click()");
    await until("document.querySelector('#owner-suggestion-draft').textContent.includes('رد شده')&&document.querySelector('#owner-suggestion-reject').hidden","owner can explicitly reject a pending draft without publishing");
    assert.equal(errors.length,0);
    const expectedPosts=['/plan-editor/quiet-suggestion/draft','/plan-editor/quiet-suggestion/reject'].map(p=>origin+p);
    assert.deepEqual(appNetwork.filter(r=>r.method==="POST").map(r=>r.url),expectedPosts);
    assert(appNetwork.every(r=>!/^https?:/i.test(r.url)||(r.url.startsWith(origin+"/")&&(r.method==="GET"||expectedPosts.includes(r.url)))));
    console.log("PASS: Browser sends only explicitly confirmed local writes");
    return;
   }
   if(process.argv.includes("--guide-only")){
    await metrics(320,800,true);
    await call("Page.navigate",{url:origin+"/customer-plan"});
    await until("!document.querySelector('#offer-guide')?.hidden&&document.documentElement.scrollWidth<=innerWidth","anonymous customer can see the offer finder on a narrow phone");
    const visit=JSON.stringify(waitSession.from);
    await ev("document.querySelector('#offer-guide-phrase').value='برای دو نفر تا ۷۰۰ هزار تومان'; document.querySelector('#offer-guide-credit').value='800000'; document.querySelector('#offer-guide-visit').value="+visit+";document.querySelector('#offer-guide-form').requestSubmit()");
    await until("Array.from(document.querySelectorAll('#offer-guide-results li')).some(n=>n.textContent.includes('۶۴۰٬۰۰۰ تومان')&&n.textContent.includes('ظرفیت و مبلغ نهایی'))&&document.querySelector('#offer-guide-status').textContent.includes('آخرین بررسی')&&document.documentElement.scrollWidth<=innerWidth","offer card shows live-checked synthetic price, availability qualification and freshness without overflow");
    await ev("document.querySelector('#offer-guide-results button').click()");
    await until("document.querySelector('#offer-guide-review').open&&document.querySelector('#offer-guide-review-details').textContent.includes('قیمت فعلی: ۶۴۰٬۰۰۰ تومان')&&document.querySelector('#offer-guide-review-status').textContent.includes('هنوز خریدی ثبت نشده')","selected recommendation opens a read-only review that asks the server for a fresh price");
    await ev("document.querySelector('#offer-guide-review button').click()");
    await until("!document.querySelector('#offer-guide-review').open","closing the quote review does not start a purchase");
    await ev("document.querySelector('#offer-guide-results').scrollIntoView({block:'center'})");
    const proof=await call("Page.captureScreenshot",{format:"png",captureBeyondViewport:false});
    fs.writeFileSync(path.join(scratch,"private-guide-mobile.png"),Buffer.from(proof.data,"base64"));
    await ev("document.querySelector('#offer-guide-phrase').value='برای دو نفر تا ۱ تومان';document.querySelector('#offer-guide-form').requestSubmit()");
    await until("document.querySelector('#offer-guide-status').textContent.includes('پیشنهادی پیدا نشد')&&document.querySelector('#offer-guide-results').children.length===0","no matching price removes old recommendations rather than promising availability");
    assert.equal(await ev("document.querySelector('#offer-guide-support-open').hidden"),true);
    assert.equal((await call("Network.setCookie",{name:"__Host-kafe2-customer-wait",value:waitSession.customer,url:origin+"/",path:"/",secure:true,httpOnly:true,sameSite:"Strict"})).success,true);
    await call("Page.reload");
    await until("document.querySelector('#offer-guide-support-open')?.hidden===false","signed-in customer can explicitly open support");
    await ev("document.querySelector('#offer-guide-support-open').click()");
    await until("document.querySelector('#offer-guide-support').open&&document.querySelector('#offer-guide-support-message').value===''&&document.documentElement.scrollWidth<=innerWidth","support dialog is blank and fits a 320 pixel screen");
    await ev("document.querySelector('#offer-guide-support-close').click()");
    assert.equal(appNetwork.filter(r=>r.method==="POST"&&r.url.endsWith("/offer-guide/support")).length,0);
    console.log("PASS: Browser opening or closing support never transfers a query or creates a ticket");
    await ev("document.querySelector('#offer-guide-support-open').click();document.querySelector('#offer-guide-support-message').value='برای زمان مراجعه راهنمایی می‌خواهم.';document.querySelector('#offer-guide-support-form').requestSubmit()");
    await until("!document.querySelector('#offer-guide-support').open&&document.querySelector('#offer-guide-support-result').textContent.includes('ثبت شد')","explicitly submitting the customer-written message records one support ticket");
    const supportPosts=appNetwork.filter(r=>r.method==="POST"&&r.url.endsWith("/offer-guide/support"));
    assert.equal(supportPosts.length,1);
    const sent=JSON.parse(supportPosts[0].postData);
    assert.deepEqual(Object.keys(sent).sort(),["message","requestKey"]);
    assert.equal(sent.message,"برای زمان مراجعه راهنمایی می‌خواهم.");
    await ev("document.querySelector('#offer-guide-phrase').value='برای دو نفر تا ۷۰۰ هزار تومان'; document.querySelector('#offer-guide-credit').value='800000'; document.querySelector('#offer-guide-visit').value="+visit+";document.querySelector('#offer-guide-form').requestSubmit()");
    await until("!!document.querySelector('#offer-guide-results button')","authenticated customer sees the verified offer again");
    await ev("document.querySelector('#offer-guide-results button').click()");
    await until("document.querySelector('#offer-guide-review').open&&!document.querySelector('#offer-guide-confirm').hidden&&document.querySelector('#offer-guide-review-details').textContent.includes('۶۴۰٬۰۰۰ تومان')","fresh review shows amount separately from the explicit confirmation control");
    assert.equal(appNetwork.filter(r=>r.method==="POST"&&r.url.endsWith("/offer-guide/confirm")).length,0);
    await ev("document.querySelector('#offer-guide-confirm').click()");
    await until("document.querySelector('#offer-guide-review-status').textContent.includes('میز موقتاً نگه داشته شد')&&document.querySelector('#offer-guide-review-status').textContent.includes('مبلغی پرداخت نشده')","explicit amount confirmation starts one unpaid hold only");
    const confirmation=appNetwork.filter(r=>r.method==="POST"&&r.url.endsWith("/offer-guide/confirm"));
    assert.equal(confirmation.length,1);
    assert.deepEqual(Object.keys(JSON.parse(confirmation[0].postData)),["receipt"]);
    assert.equal(await ev("(async()=>{const r=await fetch('/customer-plan/offer-guide/confirm',{method:'POST',headers:{'Content-Type':'application/json'},body:"+JSON.stringify(confirmation[0].postData)+"});return r.status===200&&(await r.json()).status==='held';})()"),true);
    console.log("PASS: Browser exact confirmation retry returns the prior hold and never sends an amount from the client");
    assert.equal(errors.length,0);
    // CDP also reports inline data: resources; they do not produce a network hop.
    const unexpected=appNetwork.filter(r=>!r.url.startsWith("data:")&&(new URL(r.url).origin!==origin||(r.method!=="GET"&&!["/customer-plan/offer-guide","/customer-plan/offer-guide/recheck","/customer-plan/offer-guide/support","/customer-plan/offer-guide/confirm"].includes(new URL(r.url).pathname))));
    assert.deepEqual(unexpected.map(r=>[r.method,new URL(r.url).protocol,new URL(r.url).origin]),[]);
    console.log("PASS: Browser recommendations and confirmation never reach payment or an external service");
    return;
   }
   if(process.argv.includes("--invitation-only")){
    await metrics(320,800,true);
    assert.equal((await call("Network.setCookie",{name:"__Host-kafe2-customer-wait",value:waitSession.customer,url:origin+"/",path:"/",secure:true,httpOnly:true,sameSite:"Strict"})).success,true);
    await call("Page.navigate",{url:origin+"/customer-plan"});
    await until("!document.querySelector('#wait-invitation')?.hidden&&!document.querySelector('#wait-invitation-timer')?.hidden&&document.querySelector('#wait-invitation-status')?.textContent.includes('رزرو قطعی نیست')","private countdown and payment guidance are visible for the invited customer");
    const initial=await ev("document.querySelector('#wait-invitation-timer').textContent");
    await until("document.querySelector('#wait-invitation-timer').textContent!=="+JSON.stringify(initial),"payment countdown ticks without a new server request");
    await ev("(()=>{const now=performance.now.bind(performance);Object.defineProperty(performance,'now',{value:()=>now()+180000})})()");
    await until("document.querySelector('#wait-invitation-timer').hidden&&document.querySelector('#wait-invitation-status').textContent.includes('مهلت شروع پرداخت گذشته')&&document.documentElement.scrollWidth<=innerWidth","suspended countdown reaches an ended state without leaving the narrow screen");
    assert.equal(errors.length,0);
    // CDP also reports inline data: resources; they do not produce a network hop.
    const unexpected=appNetwork.filter(r=>!r.url.startsWith("data:")&&(new URL(r.url).origin!==origin||r.method!=="GET"));
    assert.deepEqual(unexpected.map(r=>[r.method,new URL(r.url).protocol,new URL(r.url).origin]),[]);
    console.log("PASS: Browser invitation only reads local data and does not issue payment or cancellation requests");
    return;
   }
   await metrics(390,844,true);
   const visit=async()=>await call("Page.navigate",{url:origin+"/"});
   const unauthorized=await visit();
   assert(unauthorized.errorText===undefined||unauthorized.errorText==="net::ERR_HTTP_RESPONSE_CODE_FAILURE");
   assert.equal(await ev("document.querySelector('#draft-actions')===null"),true);
   assert.equal((await call("Network.setCookie",{name:"__Host-kafe2-plan",value:token,url:origin+"/",path:"/",secure:true,httpOnly:true,sameSite:"Strict"})).success,true);
   token=null;await visit();
   await until("document.querySelector('#floor-choice option')!==null&&document.querySelectorAll('#tables [data-table]').length===2","signed-in owner can load the protected editor on 390px");
   await widthSweep('#floor-choice','restaurant owner protected plan editor');
   await metrics(390,850,true);
   assert.equal(await ev("!document.cookie.includes('__Host-kafe2-plan')"),true);
   const id=await ev("[...document.querySelectorAll('#tables [data-table]')].find(x=>x.querySelector('text').getAttribute('x')==='1600').dataset.table");
   const selector=JSON.stringify('[data-table="'+id+'"] text');
   await ev("document.querySelector('[data-seat=\""+id+"\"]').click();document.querySelector('[data-shift=\"1,0\"]').click()");
   await until("document.querySelector("+selector+").getAttribute('x')==='1800'&&!document.querySelector('#save-draft').disabled","table edits enable saving");
   await ev("document.querySelector('#save-draft').click()");
   await until("document.querySelector('#save-draft').disabled&&!document.querySelector('#reload-draft').disabled&&document.querySelector('#status').textContent.includes('ذخیره شد')","save succeeds through the real private HTTPS draft endpoint");
   await visit();
   await until("document.querySelector("+selector+")?.getAttribute('x')==='1800'","full reload restores the saved placement from SQL");
   assert.equal(errors.length,0);
   assert(appNetwork.every(r=>!/^https?:/i.test(r.url)||r.url.startsWith(origin+"/")));
   const view=async revision=>ev("(()=>{const list=document.querySelector('#history-choice');list.value='"+revision+"';document.querySelector('#open-preview').click()})()");
   await view(4);
   await until("!document.querySelector('#preview-label').hidden&&document.querySelector('#preview-label').textContent.includes('۴')&&document.querySelector('#save-draft').disabled","saved draft is previewed read-only before publication");
   await ev("document.querySelector('#apply-version').click();document.querySelector('#publication-dialog button[value=cancel]').click()");
   await yes("!document.querySelector('#publication-dialog').open&&document.querySelector('#published-plan').textContent.includes('۱')","canceling confirmation does not change the live revision");
   console.log("PASS: Browser cancel leaves old layout live");
   await ev("document.querySelector('#apply-version').click();document.querySelector('#publication-dialog button[value=apply]').click()");
   await until("document.querySelector('#preview-label').hidden&&document.querySelector('#published-plan').textContent.includes('۴')","confirmed publication changes live version to saved draft");
   await view(1);
   await until("!document.querySelector('#apply-version').hidden&&document.querySelector('#apply-version').textContent.includes('بازگرداندن')&&document.querySelector("+selector+")?.getAttribute('x')==='1600'","archived preview renders its original coordinates and offers restoration");
   await ev("document.querySelector('#apply-version').click();document.querySelector('#publication-dialog button[value=apply]').click()");
   await until("document.querySelector('#preview-label').hidden&&document.querySelector('#published-plan').textContent.includes('۱')&&document.querySelector("+selector+")?.getAttribute('x')==='1600'","confirmed restoration makes the prior version live without deleting the newer one");
   assert.equal(errors.length,0);
   assert(appNetwork.every(r=>!/^https?:/i.test(r.url)||r.url.startsWith(origin+"/")));
   const proof=await call("Page.captureScreenshot",{format:"png",captureBeyondViewport:false});
   fs.writeFileSync(path.join(scratch,"private-live-mobile.png"),Buffer.from(proof.data,"base64"));
   await call("Network.deleteCookies",{name:"__Host-kafe2-plan",url:origin+"/"});
   await call("Page.navigate",{url:origin+"/customer-plan"});
   await until("!document.querySelector('#cp-plan')?.hidden&&document.querySelectorAll('#cp-list button').length===1","customer loads only eligible tables without signing in");
   await yes("!document.querySelector('#draft-actions')&&!document.querySelector('#apply-version')&&document.documentElement.scrollWidth<=innerWidth","customer has no editor controls or horizontal page scroll");
   console.log("PASS: Browser customer has no draft controls and fits 390px");
   await ev("document.querySelector('#cp-reset').focus()");
   await call("Input.dispatchKeyEvent",{type:"rawKeyDown",key:"Tab",code:"Tab",windowsVirtualKeyCode:9});
   await call("Input.dispatchKeyEvent",{type:"keyUp",key:"Tab",code:"Tab",windowsVirtualKeyCode:9});
   await yes("document.activeElement===document.querySelector('#cp-list button')","table list is reachable by Tab");
   await pressSpace();
   await until("document.querySelector('#cp-list button').getAttribute('aria-pressed')==='true'&&document.querySelector('#cp-tables .current')!==null","customer can select and highlight a table from the keyboard list");
   await ev("document.querySelector('#cp-plus').focus()");await pressSpace();
   await until("document.querySelector('#cp-svg').viewBox.baseVal.width===5120&&document.querySelector('#cp-scale').value.includes('۱۲۵')","customer keyboard zoom changes the geometric view and announces scale");
   await ev("document.querySelector('#cp-reset').click()");
   assert.equal(await ev("document.querySelector('#cp-svg').viewBox.baseVal.width"),6400);
   await ev("(()=>{const f=document.querySelector('#cp-floor');f.value='1';f.dispatchEvent(new Event('change'));})()");
   await until("document.querySelector('#cp-svg').viewBox.baseVal.width===4800&&document.querySelectorAll('#cp-list button').length===0","customer switches floors and sees a text fallback when no bookable table is shown");
   await ev("(()=>{const f=document.querySelector('#cp-floor');f.value='0';f.dispatchEvent(new Event('change'));})()");
   await metrics(320,680,true);
   await until("innerWidth===320&&document.documentElement.scrollWidth<=innerWidth","customer 320px layout has no horizontal page overflow");
   await widthSweep('figure','customer restaurant plan');
   const customerPhone=await call("Page.captureScreenshot",{format:"png",captureBeyondViewport:false});
   fs.writeFileSync(path.join(scratch,"customer-plan-mobile.png"),Buffer.from(customerPhone.data,"base64"));
   await metrics(1280,920,false);
   await until("innerWidth===1280&&document.documentElement.scrollWidth<=innerWidth&&document.querySelector('figure').getBoundingClientRect().x>document.querySelector('.seats').getBoundingClientRect().x","customer desktop uses side-by-side RTL plan and seat list");
   const customerDesktop=await call("Page.captureScreenshot",{format:"png",captureBeyondViewport:false});
   fs.writeFileSync(path.join(scratch,"customer-plan-desktop.png"),Buffer.from(customerDesktop.data,"base64"));
   assert.equal(errors.length,0);
   assert(appNetwork.every(r=>!/^https?:/i.test(r.url)||r.url.startsWith(origin+"/")));
   assert(appNetwork.filter(r=>r.url.includes("/customer-plan")).every(r=>r.method==="GET"));
   console.log("PASS: Browser customer plan uses only GET and private loopback network");
   await until("!document.querySelector('#wait-panel').hidden&&document.querySelector('#wait-form').hidden","anonymous customer sees queue guidance but cannot register");
   assert.equal((await call("Network.setCookie",{name:"__Host-kafe2-customer-wait",value:waitSession.customer,url:origin+"/",path:"/",secure:true,httpOnly:true,sameSite:"Strict"})).success,true);
   const from=JSON.stringify(waitSession.from),to=JSON.stringify(waitSession.to);
   waitSession=null;
   await metrics(320,680,true);
   await call("Page.reload");
   await until("!document.querySelector('#wait-form')?.hidden&&document.documentElement.scrollWidth<=innerWidth","signed-in customer can use wait registration at 320px");
   assert.equal(await ev("!document.cookie.includes('__Host-kafe2-customer-wait')"),true);
   await ev("document.querySelector('#wait-from').value="+to+";document.querySelector('#wait-to').value="+from+";document.querySelector('#wait-form').requestSubmit()");
   await until("document.querySelector('#wait-status').textContent.includes('بازه')","form rejects a reversed interval before sending");
   assert.equal(appNetwork.filter(r=>r.method==="POST"&&r.url.endsWith("/customer-plan/wait")).length,0);
   await ev("document.querySelector('#wait-from').value="+from+";document.querySelector('#wait-to').value="+to+";document.querySelector('#wait-form').requestSubmit()");
   await until("document.querySelector('#wait-form').hidden&&document.querySelector('#wait-status').textContent.includes('هنوز رزروی')","customer joins from browser and sees that nothing was reserved or paid");
   assert.equal(appNetwork.filter(r=>r.method==="POST"&&r.url.endsWith("/customer-plan/wait")).length,1);
   await until("!document.querySelector('#wait-current').hidden&&document.querySelector('#wait-position').textContent==='۱'&&document.querySelector('#wait-window').textContent.length>0&&document.documentElement.scrollWidth<=innerWidth","customer sees queue place and requested time on a narrow phone");
   await call("Page.reload");
   await until("!document.querySelector('#wait-current').hidden&&document.querySelector('#wait-form').hidden","customer reload restores the active queue entry");
   await ev("document.querySelector('#wait-withdraw').click()");
   await until("document.querySelector('#wait-confirm').open","withdraw requires a separate confirmation");
   await ev("document.querySelector('#wait-confirm button[value=keep]').click()");
   await until("!document.querySelector('#wait-confirm').open&&document.querySelector('#wait-position').textContent==='۱'","keeping the queue entry leaves position intact");
   assert.equal(appNetwork.filter(r=>r.url.endsWith("/customer-plan/wait/withdraw")).length,0);
   await ev("document.querySelector('#wait-withdraw').click()");
   await until("document.querySelector('#wait-confirm').open","customer can reopen the withdrawal dialog");
   await ev("document.querySelector('#wait-confirm button[value=withdraw]').click()");
   await until("document.querySelector('#wait-current').hidden&&!document.querySelector('#wait-form').hidden&&document.querySelector('#wait-status').textContent.includes('از صف خارج شدید')","confirmed browser withdrawal returns to the registration form");
   assert.equal(appNetwork.filter(r=>r.method==="POST"&&r.url.endsWith("/customer-plan/wait/withdraw")).length,1);
   await ev("document.querySelector('#wait-from').value="+from+";document.querySelector('#wait-to').value="+to+";document.querySelector('#wait-form').requestSubmit()");
   await until("!document.querySelector('#wait-current').hidden&&document.querySelector('#wait-position').textContent==='۱'","customer can rejoin with a fresh request after leaving");
   assert.equal(errors.length,0);
   assert(appNetwork.every(r=>!/^https?:/i.test(r.url)||r.url.startsWith(origin+"/")));
   return;
  }
  if(draft){
   const until=async (expr,label)=>{for(let i=0;i<70;i++){if(await ev(expr)){console.log("PASS: "+label);return;}await pause(100);}throw Error(label);};
   if(process.argv.includes("--guide-only")){
    await metrics(320,800,true);
    await call("Page.navigate",{url:origin+"/customer-plan"});
    await until("!document.querySelector('#offer-guide')?.hidden&&document.documentElement.scrollWidth<=innerWidth","anonymous customer can see the offer finder on a narrow phone");
    const visit=JSON.stringify(waitSession.from);
    await ev("document.querySelector('#offer-guide-phrase').value='برای دو نفر تا ۷۰۰ هزار تومان'; document.querySelector('#offer-guide-credit').value='800000'; document.querySelector('#offer-guide-visit').value="+visit+";document.querySelector('#offer-guide-form').requestSubmit()");
    await until("Array.from(document.querySelectorAll('#offer-guide-results li')).some(n=>n.textContent.includes('۶۴۰٬۰۰۰ تومان')&&n.textContent.includes('ظرفیت و مبلغ نهایی'))&&document.querySelector('#offer-guide-status').textContent.includes('آخرین بررسی')&&document.documentElement.scrollWidth<=innerWidth","offer card shows live-checked synthetic price, availability qualification and freshness without overflow");
    await ev("document.querySelector('#offer-guide-results button').click()");
    await until("document.querySelector('#offer-guide-review').open&&document.querySelector('#offer-guide-review-details').textContent.includes('قیمت فعلی: ۶۴۰٬۰۰۰ تومان')&&document.querySelector('#offer-guide-review-status').textContent.includes('هنوز خریدی ثبت نشده')","selected recommendation opens a read-only review that asks the server for a fresh price");
    await ev("document.querySelector('#offer-guide-review button').click()");
    await until("!document.querySelector('#offer-guide-review').open","closing the quote review does not start a purchase");
    await ev("document.querySelector('#offer-guide-results').scrollIntoView({block:'center'})");
    const proof=await call("Page.captureScreenshot",{format:"png",captureBeyondViewport:false});
    fs.writeFileSync(path.join(scratch,"private-guide-mobile.png"),Buffer.from(proof.data,"base64"));
    await ev("document.querySelector('#offer-guide-phrase').value='برای دو نفر تا ۱ تومان';document.querySelector('#offer-guide-form').requestSubmit()");
    await until("document.querySelector('#offer-guide-status').textContent.includes('پیشنهادی پیدا نشد')&&document.querySelector('#offer-guide-results').children.length===0","no matching price removes old recommendations rather than promising availability");
    assert.equal(errors.length,0);
    // CDP also reports inline data: resources; they do not produce a network hop.
    const unexpected=appNetwork.filter(r=>!r.url.startsWith("data:")&&(new URL(r.url).origin!==origin||(r.method!=="GET"&&!["/customer-plan/offer-guide","/customer-plan/offer-guide/recheck","/customer-plan/offer-guide/support","/customer-plan/offer-guide/confirm"].includes(new URL(r.url).pathname))));
    assert.deepEqual(unexpected.map(r=>[r.method,new URL(r.url).protocol,new URL(r.url).origin]),[]);
    console.log("PASS: Browser recommendations and confirmation never reach payment or an external service");
    return;
   }
   if(process.argv.includes("--invitation-only")){
    await metrics(320,800,true);
    assert.equal((await call("Network.setCookie",{name:"__Host-kafe2-customer-wait",value:waitSession.customer,url:origin+"/",path:"/",secure:true,httpOnly:true,sameSite:"Strict"})).success,true);
    await call("Page.navigate",{url:origin+"/customer-plan"});
    await until("!document.querySelector('#wait-invitation')?.hidden&&!document.querySelector('#wait-invitation-timer')?.hidden&&document.querySelector('#wait-invitation-status')?.textContent.includes('رزرو قطعی نیست')","private countdown and payment guidance are visible for the invited customer");
    const initial=await ev("document.querySelector('#wait-invitation-timer').textContent");
    await until("document.querySelector('#wait-invitation-timer').textContent!=="+JSON.stringify(initial),"payment countdown ticks without a new server request");
    await ev("(()=>{const now=performance.now.bind(performance);Object.defineProperty(performance,'now',{value:()=>now()+180000})})()");
    await until("document.querySelector('#wait-invitation-timer').hidden&&document.querySelector('#wait-invitation-status').textContent.includes('مهلت شروع پرداخت گذشته')&&document.documentElement.scrollWidth<=innerWidth","suspended countdown reaches an ended state without leaving the narrow screen");
    assert.equal(errors.length,0);
    // CDP also reports inline data: resources; they do not produce a network hop.
    const unexpected=appNetwork.filter(r=>!r.url.startsWith("data:")&&(new URL(r.url).origin!==origin||r.method!=="GET"));
    assert.deepEqual(unexpected.map(r=>[r.method,new URL(r.url).protocol,new URL(r.url).origin]),[]);
    console.log("PASS: Browser invitation only reads local data and does not issue payment or cancellation requests");
    return;
   }
   await metrics(390,844,true);await call("Page.navigate",{url:origin+"/"});
   await until("document.querySelector('[data-table=t1]')!==null","server snapshot restores first floor using serialized coordinates");
   await yes("!document.querySelector('#inventory option[value=t2]')&&document.querySelector('#save-draft').disabled","seat on another floor cannot be added twice, unchanged drafts cannot be saved");
   await ev("document.querySelector('[data-seat=t1]').click();document.querySelector('[data-shift=\"1,0\"]').click();document.querySelector('#save-draft').click()");
   await until("document.querySelector('#save-draft').disabled&&!document.querySelector('#reload-draft').disabled","successful save disables repeat save");
   assert.equal(attempts[0].expectedLatestRevision,2);
   assert.deepEqual(attempts[0].placements.map(p=>[p.floorId,p.seatId,p.xMm]),[["f1","t1",1800],["f2","t2",2600]]);
   assert.equal(attempts[0].placements.some(p=>Object.hasOwn(p,"capacity")),false);
   assert.equal(fixture.publishedRevision,1);console.log("PASS: all floors and movement saved as draft without supplying capacity or changing live revision");
   await call("Page.navigate",{url:origin+"/"});await until("document.querySelector('[data-table=t1] text')?.getAttribute('x')==='1800'","full browser reload reads saved placement");
   await ev("const pick=document.querySelector('#floor-choice');pick.value='f2';pick.dispatchEvent(new Event('change'))");
   await yes("document.querySelector('[data-table=t2]')!==null&&document.querySelector('#map rect.floor').getAttribute('width')==='4800'","floor switch uses its own table list and actual dimensions");
   await ev("document.querySelector('[data-seat=t2]').click();document.querySelector('#rotate').click()");
   rejectCode=422;await ev("document.querySelector('#save-draft').click()");
   await until("!document.querySelector('#save-draft').disabled&&document.querySelector('#seat-details').textContent.includes('۱۵')","invalid server decision preserves edits for correction");
   fixture.latestRevision++;
   await ev("document.querySelector('#save-draft').click()");
   await until("document.querySelector('#save-draft').disabled&&!document.querySelector('#reload-draft').disabled","version conflict prevents another overwrite");
   await yes("document.querySelector('#seat-details').textContent.includes('۱۵')","version conflict does not discard unsaved turn");
   await ev("window.confirm=()=>true;document.querySelector('#reload-draft').click()");
   await until("document.querySelector('[data-table=t2]')!==null&&document.querySelector('#position').disabled","explicit reload keeps the current floor and returns to server placement");
   assert.equal(errors.length,0);assert(appNetwork.every(r=>r.url.startsWith(origin+"/")));
   const draftPng=await call("Page.captureScreenshot",{format:"png",captureBeyondViewport:false});
   fs.writeFileSync(path.join(scratch,"private-draft-mobile.png"),Buffer.from(draftPng.data,"base64"));
   console.log("PASS: no JavaScript errors or non-loopback requests in connected-mode fixture");
   return;
  }
  await metrics(390,844,true);await call("Emulation.setTouchEmulationEnabled",{enabled:true,maxTouchPoints:1});await go();
  await yes("document.documentElement.dir==='rtl' && document.documentElement.scrollWidth<=innerWidth && document.querySelector('#position').disabled","390px Persian RTL editor fits without horizontal scrolling and starts with controls off");
  await ev("document.querySelector('[data-seat=t1]').focus()");await pressSpace();
  await yes("document.activeElement.dataset.seat==='t1' && document.activeElement.getAttribute('aria-pressed')==='true' && !document.querySelector('#position').disabled","keyboard selection keeps focus and enables movement");
  await ev("document.querySelector('[data-shift=\"1,0\"]').focus()");await pressSpace();
  await yes("document.querySelector('[data-table=t1] text').getAttribute('x')==='1800'","keyboard movement shifts the selected table by 200 mm");
  await ev("document.querySelector('#rotate').click()");
  await yes("document.querySelector('#seat-details').textContent.includes('۱۵')","rotation uses the editor geometry and is reflected in the controls");
  await ev("document.querySelector('#add').click()");
  await yes("document.querySelectorAll('#tables [data-table]').length===3 && ![...document.querySelector('#inventory').options].some(o=>o.value==='t3') && document.activeElement.dataset.seat==='t3'","adding an existing inventory table prevents duplicates and places focus on the new table");
  await ev("document.querySelector('#remove').click()");
  await yes("document.querySelectorAll('#tables [data-table]').length===2 && document.querySelector('#inventory option[value=t3]')!==null && document.activeElement.id==='inventory'","removing a placement returns the table to inventory and restores focus");
  await ev(`document.querySelector('[data-seat=t1]').click();
      for(let i=0;i<4;i++)document.querySelector('[data-shift="0,1"]').click();
      for(let i=0;i<16;i++)document.querySelector('[data-shift="1,0"]').click();`);
  await yes("document.querySelector('#status').textContent.includes('برخورد') && +document.querySelector('[data-table=t1] text').getAttribute('x')<3600","editor blocks an overlapping placement without changing the last valid position");
  await ev("for(let i=0;i<12;i++)document.querySelector('[data-seat=t1]').click(),document.querySelector('[data-shift=\"-1,0\"]').click()");
  await yes("document.querySelector('#status').textContent.includes('محدوده') && +document.querySelector('[data-table=t1] text').getAttribute('x')>0","boundary rejection preserves last usable placement");
  await ev("document.querySelector('#zoom-in').click()");
  await yes("document.querySelector('#map').viewBox.baseVal.width<6400","zoom really changes the SVG view box");
  await ev("document.querySelector('#zoom-reset').click()");
  await yes("document.querySelector('#map').viewBox.baseVal.width===6400","reset restores original zoom");
  const t=await xy('[data-table=t2] polygon');
  await call("Input.dispatchTouchEvent",{type:"touchStart",touchPoints:[{x:t.x,y:t.y,id:1}]});
  await call("Input.dispatchTouchEvent",{type:"touchMove",touchPoints:[{x:t.x+28,y:t.y+8,id:1}]});
  await call("Input.dispatchTouchEvent",{type:"touchEnd",touchPoints:[]});
  await yes("Number(document.querySelector('[data-table=t2] text').getAttribute('x'))>3600","real touch gesture repositions a selected table");
  await metrics(320,760,true);
  await yes("document.documentElement.scrollWidth<=innerWidth","320px mobile still fits the controls without horizontal scrolling");
  const phonePng=await call("Page.captureScreenshot",{format:"png",captureBeyondViewport:false});
  fs.writeFileSync(path.join(scratch,"mobile.png"),Buffer.from(phonePng.data,"base64"));
  await call("Emulation.setTouchEmulationEnabled",{enabled:false});await metrics(1280,900,false);await go();
  await yes("document.documentElement.scrollWidth<=innerWidth && document.querySelector('.plan').getBoundingClientRect().x>document.querySelector('.controls').getBoundingClientRect().x","1280px desktop uses two RTL columns");
  const m=await xy('[data-table=t1] polygon');
  await call("Input.dispatchMouseEvent",{type:"mousePressed",x:m.x,y:m.y,button:"left",buttons:1,clickCount:1});
  await call("Input.dispatchMouseEvent",{type:"mouseMoved",x:m.x+45,y:m.y,button:"left",buttons:1});
  await call("Input.dispatchMouseEvent",{type:"mouseReleased",x:m.x+45,y:m.y,button:"left",buttons:0,clickCount:1});
  await yes("Number(document.querySelector('[data-table=t1] text').getAttribute('x'))>1600","desktop mouse dragging repositions the table");
  const png=await call("Page.captureScreenshot",{format:"png",captureBeyondViewport:false});
  fs.writeFileSync(path.join(scratch,"desktop.png"),Buffer.from(png.data,"base64"));
  assert.equal(errors.length,0);
  assert(appNetwork.every(r=>r.method==="GET"&&r.url.startsWith(origin+"/")&&!r.url.includes("/api/")));
  console.log("PASS: no JavaScript errors, external calls, account data or writes");
 }finally{ws?.close();browser.kill();server.close();}
})().catch(err=>{server.close();console.error(err);process.exitCode=1;});
