"use strict";
const assert=require("node:assert/strict"),{test}=require("node:test");
const {chromium}=require(process.env.KAFE2_PLAYWRIGHT_CORE||"playwright-core");
const origin=process.argv[2]??"http://127.0.0.1:5195";
if(!/^http:\/\/127\.0\.0\.1:(519[2-7]|5200)$/.test(origin))throw Error("Dedicated local synthetic fixture required.");
test("customer Persian date and actual availability with retry",{timeout:85000},async()=>{
 const browser=await chromium.launch({channel:"chrome",headless:true});
 try {
  for(const width of [390,1366]){
   const context=await browser.newContext({viewport:{width,height:800},serviceWorkers:"block"});
   let failed=false, release, initialApi;
   try {
    await context.route("**/*",route=>{
     const url=new URL(route.request().url());
     if(url.origin!==origin)return ["data:","blob:"].includes(url.protocol)?route.continue():route.abort();
     if(!/^\/api\/discovery\/branch\/[^/]+$/.test(url.pathname))return route.continue();
     if(!initialApi){
      initialApi=url;
      return new Promise(resolve=>{release=()=>resolve(route.continue());});
     }
     if(url.searchParams.has("date")&&!failed){failed=true;return route.fulfill({status:503,body:"Unavailable"});}
     return route.continue();
    });
    const page=await context.newPage(),errors=[];
    page.on("pageerror",error=>errors.push(error.name));
    await page.goto(origin+"/",{waitUntil:"domcontentloaded"});
    if(await page.locator("#panel").getAttribute("open")===null)await page.locator("#panel > summary").click();
    await page.locator("#results li button").first().click();
    await page.locator("#branch-app").filter({hasText:"در حال گرفتن ظرفیت و منو…"}).waitFor();
    assert.equal(typeof release,"function");
    release();release=null;
    const select=page.locator("#visit-day"), time=page.locator(".slot-chip").first();
    await select.waitFor();await time.waitFor();
    assert.equal(await select.locator("option").count(),7);
    assert.match(await select.locator("option").first().textContent(),/[۰-۹]/);
    const first=await select.inputValue(), next=await select.locator("option").nth(1).getAttribute("value");
    assert.notEqual(first,next);
    await time.click();assert.equal(await time.getAttribute("aria-pressed"),"true");
    const chosenStart=new Date(await time.getAttribute("data-starts-utc"));
    const zoneDate=new Intl.DateTimeFormat("en-CA",{timeZone:"Asia/Tehran",year:"numeric",month:"2-digit",day:"2-digit"});
    assert.equal(zoneDate.format(chosenStart),first);
    await select.selectOption(next);
    const retry=page.locator("#branch-retry");await retry.waitFor();
    assert.equal(await time.count(),0);
    const gotResponse=page.waitForResponse(r=>r.url().includes("date="+next)&&r.status()===200);
    await retry.click();
    assert.equal((await (await gotResponse).json()).date,next);
    await page.locator(".empty-slots").waitFor();
    assert.equal(await retry.isVisible(),false);
    assert.equal(await select.inputValue(),next);
    await select.selectOption(first);await time.waitFor();
    assert.equal(await time.getAttribute("aria-pressed"),"false");
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
    const reject=new URL(initialApi);reject.searchParams.set("date","2099-01-01");
    assert.equal((await context.request.get(reject.href)).status(),400);
    assert.deepEqual(errors,[]);
    console.log("PASS date range, Tehran date, actual time, stale selection reset, loading, empty, retry: "+width+"px");
   }finally{if(release)release();await context.close();}
  }
 }finally{await browser.close();}
});
