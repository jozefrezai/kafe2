"use strict";
const assert=require("node:assert/strict"),fs=require("node:fs"),path=require("node:path");
const {chromium}=require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const root=path.resolve("src/Kafe2.Web/wwwroot"),origin="https://kafe2-operations-fixture.invalid";
const empty={pending:0,approved:0,rejected:0,needsChanges:0,suspended:0,unknown:0};
// Handwritten response fixtures only; this deliberately does not replace the LocalDB-backed ViewCheck.
function data(days,mode){
  const values=mode==="empty"?[0,0,0]:mode==="other"?[2,0,0]:({7:[1,1,1],30:[2,1,1],90:[3,2,1]}[days]);
  const [total,approved,assigned]=values;
  return {days,registrations:{introducedCount:total,currentlyApprovedCount:approved,byCaseState:{...empty,pending:total-approved,approved}},currentAssignments:{assignedCount:assigned,byCaseState:{...empty,pending:assigned}}};
}
(async()=>{
 const browser=await chromium.launch(process.env.CHROMIUM_PATH?{executablePath:process.env.CHROMIUM_PATH,headless:true}:{channel:"chrome",headless:true});
 try{for(const width of [390,1366]){
  const page=await browser.newPage({viewport:{width,height:844},serviceWorkers:"block"});page.setDefaultTimeout(5000);
  let mode="hold", release, calls=0; const errors=[];page.on("pageerror",e=>errors.push(e.message));
  await page.route("**/*",async route=>{
    const req=route.request(),u=new URL(req.url());if(u.origin!==origin||req.method()!=="GET")return route.abort();
    if(u.pathname==="/")return route.fulfill({contentType:"text/html; charset=utf-8",body:`<!doctype html><html dir="rtl" lang="fa"><meta name="viewport" content="width=device-width"><link rel="stylesheet" href="/discovery.css"><link rel="stylesheet" href="/ops-panels.css"><body class="ops-page" data-role="marketer"><main class="ops"><div class="role-auth"><section id="fixture-account"></section></div></main><script type="module">import {mountMarketerOperations as mount} from '/ui13-marketer-operations.js';window.remount=()=>mount(document.querySelector('#fixture-account'));window.dispose=remount();</script>`});
    if(["/discovery.css","/ops-panels.css","/ui13-marketer-operations.js","/typography.css","/fonts/Vazirmatn.woff2"].includes(u.pathname))return route.fulfill({path:path.join(root,u.pathname.slice(1))});
    if(!/^\/ui13\/organization\/marketer\/operations\?days=(7|30|90)$/.test(u.pathname+u.search))return route.abort();
    const day=Number(u.searchParams.get("days")), current=mode;calls++;
    if(current==="hold")await new Promise(r=>release=r);
    if(typeof current==="number")return route.fulfill({status:current});
    if(current==="bad")return route.fulfill({json:{days:30}});
    return route.fulfill({json:data(day,current)}).catch(()=>{});
  });
  await page.goto(origin+"/");const panel=page.locator("#marketer-operations"),period=panel.locator("select"),rows=panel.locator("li"),retry=panel.getByRole("button",{name:"تلاش دوباره"});
  const expectCounts=async expected=>{
    await rows.first().waitFor();assert.deepEqual((await rows.allTextContents()).map(t=>t.split(": ").pop()),expected.map(n=>n.toLocaleString("fa-IR")));
  };
  await panel.getByText(/در حال دریافت/).waitFor();assert.equal(await period.inputValue(),"30");assert.equal(await rows.count(),0);
  while(!release)await page.waitForTimeout(10);mode="ok";release();await expectCounts([2,1,1]);
  assert.ok(await panel.evaluate(n=>n.dir==="rtl"&&document.documentElement.scrollWidth<=innerWidth));
  await panel.getByText(/درآمد و تسویه‌حساب.*در دسترس نیست/).waitFor();
  for(const [d,counts] of [["7",[1,1,1]],["90",[3,2,1]]]){await period.selectOption(d);await expectCounts(counts);}
  mode="empty";await period.selectOption("30");await expectCounts([0,0,0]);await panel.getByText(/معرفی نکرده/).waitFor();
  mode="other";await period.selectOption("7");await expectCounts([2,0,0]);
  mode=503;await period.selectOption("30");await retry.waitFor();assert.equal(await rows.count(),0);mode="ok";await retry.click();await expectCounts([2,1,1]);
  for(const status of [401,403,"bad"]){mode=status;await period.dispatchEvent("change");await (status==="bad"?retry:panel.getByText(/دسترسی ندارید/)).waitFor();assert.equal(await rows.count(),0);}
  const before=calls;await period.evaluate(s=>{s.add(new Option("14","14"));s.value="14";s.dispatchEvent(new Event("change"))});await panel.getByText(/بازهٔ معتبر/).waitFor();assert.equal(calls,before);
  mode="hold";release=undefined;await period.selectOption("7");for(let i=0;!release&&i<100;i++)await page.waitForTimeout(10);assert.ok(release);
  mode="ok";await period.selectOption("90");await expectCounts([3,2,1]);release();await page.waitForTimeout(120);await expectCounts([3,2,1]);
  await page.evaluate(()=>{window.dispose();document.body.dataset.role="manager";window.remount();});assert.equal(await panel.count(),0);assert.deepEqual(errors,[]);
  console.log("PASS",width,"marketer loading, 7/30/90, empty/other scope, 503 retry, 401/403/bad, invalid days, stale response, disposal and RTL (mock only)");await page.close();
 }}finally{await browser.close()}
})().catch(e=>{console.error(e.stack);process.exitCode=1;});
