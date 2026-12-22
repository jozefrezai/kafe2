"use strict";
const assert=require("node:assert/strict"),fs=require("node:fs"),path=require("node:path");
const {chromium}=require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const root=path.resolve("src/Kafe2.Web/wwwroot"),origin="https://kafe2-gateway-fixture.invalid";
const area='شعبه آزمایشی <img src="/__gateway_probe" onerror="window.__gatewayProbe=1">';
const syntheticSecret="SYNTHETIC_HIDDEN_FIELD_NOT_A_REAL_SECRET";
(async()=>{
 const browser=await chromium.launch(process.env.CHROMIUM_PATH?{executablePath:process.env.CHROMIUM_PATH,headless:true}:{channel:"chrome",headless:true});
 try{for(const width of [390,1366])for(const role of ["manager","marketer"]){
  const page=await browser.newPage({viewport:{width,height:844},serviceWorkers:"block"});page.setDefaultTimeout(5000);
  const api="/ui13/organization/"+role,entry=role==="manager"?"/admin/login":"/marketer/login";
  let mode="ok",reads=0,probes=0,access=0;const errors=[];page.on("pageerror",e=>errors.push(e.message));
  await page.route("**/*",route=>{
   const req=route.request(),u=new URL(req.url()),p=u.pathname;
   if(p==="/__gateway_probe"){probes++;return route.abort();}
   if(u.origin!==origin||req.method()!=="GET")return route.abort();
   if(p===entry)return route.fulfill({contentType:"text/html; charset=utf-8",body:fs.readFileSync(path.join(root,"ui13-organization.html"),"utf8").replaceAll("{{role}}",role==="manager"?"مدیر":"بازاریاب").replaceAll("{{roleKey}}",role)});
   if(/^\/(?:ui13-[a-z-]+\.js|[a-z0-9-]+\.css|cafe-icon\.svg|fonts\/[\w.-]+\.woff2)$/.test(p)){const f=path.join(root,p.slice(1));return fs.existsSync(f)?route.fulfill({path:f}):route.fulfill({status:404});}
   if(p===api+"/sessions")return route.fulfill({json:{sessions:[{isCurrent:true,issuedUtc:"2026-12-19T13:00:00Z",expiresUtc:"2026-12-20T13:00:00Z"}],lastSuccessfulLoginUtc:"2026-12-19T13:00:00Z"}});
   if(p===api+"/alternate-roles")return route.fulfill({json:[]});
   if(p===api+"/gateway-configuration"){
    if(u.searchParams.has("access")){access++;return route.fulfill({status:mode==="denied"?403:204});}
    reads++;
    if(mode==="denied")return route.fulfill({status:403});
    if(mode==="malformed")return route.fulfill({json:{entries:[{scope:"branch",area,enabled:"true",revision:2,sandbox:true}],truncated:false}});
    if(mode==="empty")return route.fulfill({json:{entries:[],truncated:false}});
    return route.fulfill({json:{entries:[{scope:"branch",area,enabled:true,revision:2,sandbox:true,secretReference:syntheticSecret,providerKey:syntheticSecret},{scope:"global",area:null,enabled:false,revision:3,sandbox:false}],truncated:true}});
   }
   return route.fulfill({status:403});
  });
  await page.goto(origin+entry);const account=page.locator("#portal-account"),nav=page.locator("#manager-gateway-nav"),toggle=page.locator("#manager-gateway-toggle"),rows=page.locator("#manager-gateway-list li"),status=page.locator("#manager-gateway-status");await account.waitFor();
  if(role==="marketer"){assert.equal(await nav.isVisible(),false);assert.equal(access,0);assert.equal(reads,0);console.log("PASS",width,"marketer cannot see gateway metadata");await page.close();continue;}
  await nav.waitFor();await toggle.click();await rows.first().waitFor();assert.equal(await rows.count(),2);assert.ok((await rows.first().innerText()).includes(area));assert.equal(await rows.locator("img").count(),0);
  assert.match(await rows.last().innerText(),/غیرفعال در تنظیمات/);assert.match(await status.innerText(),/نه سلامت یا اتصال درگاه/);assert.ok(!(await nav.innerText()).includes(syntheticSecret));assert.equal(probes,0);
  // Closing must discard data; malformed 200 and empty scope must not retain old metadata.
  await toggle.click();await page.waitForFunction(()=>document.querySelector("#manager-gateway-toggle").getAttribute("aria-expanded")==="false");assert.equal(await rows.count(),0);
  mode="malformed";await toggle.click();await status.filter({hasText:"دریافت پیکربندی ممکن نشد"}).waitFor();assert.equal(await rows.count(),0);
  await toggle.click();await nav.waitFor();mode="empty";await toggle.click();await status.filter({hasText:"ثبت نشده است"}).waitFor();assert.equal(await rows.count(),0);
  await toggle.click();await nav.waitFor();mode="ok";await toggle.click();await rows.first().waitFor();assert.equal(await rows.count(),2);
  mode="denied";await toggle.click();await nav.waitFor({state:"hidden"});assert.equal(await rows.count(),0);assert.equal(await account.isVisible(),true);
  assert.equal(await page.evaluate(()=>window.__gatewayProbe),undefined);assert.equal(probes,0);assert.deepEqual(errors,[]);
  console.log("PASS",width,"manager metadata read-only, secret field ignored, malformed/empty/403 clears, no provider connection");await page.close();
 }}finally{await browser.close()}
})().catch(e=>{console.error(e.stack);process.exitCode=1;});
