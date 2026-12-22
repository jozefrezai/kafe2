"use strict";
const assert=require("node:assert/strict"),fs=require("node:fs"),path=require("node:path");
const {chromium}=require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const root=path.resolve("src/Kafe2.Web/wwwroot"),origin="http://127.0.0.1:5200";
const title=fs.readFileSync(path.join(root,"ui13-organization.html"),"utf8");
(async()=>{
const browser=await chromium.launch(process.env.CHROMIUM_PATH ? {executablePath:process.env.CHROMIUM_PATH,headless:true} : {channel:"chrome",headless:true});
try{for(const [role,allowed,width] of [["manager",true,390],["manager",true,1366],["manager",false,390],["marketer",false,390]]){
 const ctx=await browser.newContext({viewport:{width,height:900},serviceWorkers:"block"}),pre="/ui13/organization/"+role;
 try{
  let signed=false,access=0,reports=0,probes=0;
  const payload='<img src="/__synthetic_report_xss" onerror="window.__reportProbe=1">';
  const entry=role==="manager"?"/admin/login":"/marketer/login";
  await ctx.route("**/*",route=>{
   const url=new URL(route.request().url()),p=url.pathname;
   if(url.origin!==origin)return route.abort();
   if(p==="/__synthetic_report_xss"){probes++;return route.abort();}
   if(p===entry)return route.fulfill({contentType:"text/html; charset=utf-8",body:title.replaceAll("{{role}}",role==="manager"?"مدیر":"بازاریاب").replaceAll("{{roleKey}}",role)});
   if(p===pre+"/signin"){signed=true;return route.fulfill({status:204});}
   if(p===pre+"/signout"){signed=false;return route.fulfill({status:204});}
   if(p===pre+"/sessions")return signed?route.fulfill({json:{sessions:[{isCurrent:true,issuedUtc:"2026-12-19T13:00:00Z",expiresUtc:"2026-12-20T13:00:00Z"}],lastSuccessfulLoginUtc:"2026-12-19T13:00:00Z"}}):route.fulfill({status:401});
   if(p===pre+"/alternate-roles")return route.fulfill({json:[]});
   if(p===pre+"/reports/access"){access++;return route.fulfill({status:signed&&allowed?204:403});}
   if(p===pre+"/reports"){
    reports++;
    if(url.searchParams.get("through")==="2026-12-20")return route.fulfill({status:400});
    assert.equal(url.searchParams.get("from"),"2026-12-19");
    assert.equal(url.searchParams.get("through"),"2026-12-19");
    return route.fulfill({json:{branches:[{id:"00000000-0000-4000-8000-000000000001",name:"Report branch A "+payload,bookingRecords:3,arrived:1,cancelled:1,noShow:1}],truncated:false}});
   }
   if(!/^\/(ui13-[a-z-]+\.js|[a-z0-9-]+\.css|cafe-icon\.svg|fonts\/[\w.-]+)$/.test(p))return route.abort();
   const asset=path.join(root,p.slice(1));return fs.existsSync(asset)?route.fulfill({path:asset}):route.fulfill({status:404});
  });
  const page=await ctx.newPage();page.setDefaultTimeout(7500); await page.goto(origin+entry);
  const nav=page.locator("#manager-report-open"),account=page.locator("#portal-account"),rows=page.locator("#manager-report-rows li");
  assert.equal(await nav.isVisible(),false);
  await page.locator("#portal-login").fill("synthetic-browser-only");
  await page.locator("#portal-password").fill("synthetic-browser-only");
  await page.locator("#portal-code").fill("123456");
  const check=role==="manager"?page.waitForResponse(r=>r.url()===origin+pre+"/reports/access"):null;
  await page.locator("#portal-submit").click();await account.waitFor();if(check)await check;
  if(allowed){
   await nav.waitFor();await nav.click();
   await page.locator("#manager-report-from").fill("۱۴۰۵/۰۹/۲۸");
   await page.locator("#manager-report-through").fill("۱۴۰۵/۰۹/۲۸");
   await page.locator("#manager-report-apply").click();
   await rows.filter({hasText:"Report branch A"}).waitFor();
   assert.match(await rows.innerText(),/رکورد رزرو.*۳/);
   assert.ok((await rows.innerText()).includes(payload));assert.equal(await rows.locator("img").count(),0);
   assert.ok((await page.locator("#manager-report-branch option").last().innerText()).includes(payload));
   assert.match(await page.locator("#manager-report-status").innerText(),/محاسبه نمی‌شود/);
   assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
   await page.locator("#manager-report-through").fill("۱۴۰۵/۰۹/۲۷");
   await page.locator("#manager-report-apply").click();
   await page.locator("#manager-report-status").filter({hasText:"تاریخ پایان نباید پیش از شروع باشد"}).waitFor();
   assert.equal(await rows.count(),0);assert.equal(reports,1);
   await page.locator("#manager-report-through").fill("۱۴۰۵/۰۹/۲۹");
   await page.locator("#manager-report-apply").click();
   await page.locator("#manager-report-status").filter({hasText:"بازهٔ تاریخ یا شعبه را بررسی کنید"}).waitFor();
   assert.equal(await rows.count(),0);assert.equal(reports,2);
  }else{assert.equal(await nav.isVisible(),false);assert.equal(reports,0);}
  assert.equal(access,role==="manager"?1:0);assert.equal(probes,0);assert.equal(await page.evaluate(()=>window.__reportProbe),undefined);
  await page.locator("#portal-logout").click();await account.waitFor({state:"hidden"});
  assert.equal(await rows.count(),0);assert.equal(await nav.isVisible(),false);
  console.log("PASS browser fixture",role,allowed,width);
 }finally{await ctx.close();}
}}finally{await browser.close();}
})().catch(err=>{console.error(err.message);process.exitCode=1;});
