"use strict";
const {chromium}=require("../../artifacts/ui13-gate01/playwright/node_modules/playwright-core");
const assert=require("node:assert/strict");
const origin=process.argv[2];
assert.match(origin,/^http:\/\/127\.0\.0\.1:\d+$/);
(async()=>{
 const browser=await chromium.launch({channel:"chrome",headless:true});
 try{
  for(const width of [390,1366]){
   const context=await browser.newContext({viewport:{width,height:844},serviceWorkers:"block"});
   await context.route("**/*",r=>r.request().url().startsWith(origin+"/")&&r.request().method()==="GET"?r.continue():r.abort());
   const page=await context.newPage();
   page.setDefaultTimeout(10000);
   assert.equal((await page.goto(origin+"/")).status(),200);
   await page.locator("#map:visible,canvas.maplibregl-canvas:visible").first().waitFor();
   if(await page.locator("#panel:not([open])").count()) await page.locator("#panel > summary").click();
   const card=page.locator("#results button").first();
   await card.waitFor();
   const response=page.waitForResponse(r=>r.url().startsWith(origin+"/api/discovery/branch/")&&r.status()===200);
   await card.click();
   const branch=await (await response).json();
   assert.ok(branch.menu.length>0);
   const item=page.locator("#branch-menu li").nth(1);
   await item.waitFor();
   assert.ok((await item.innerText()).includes(branch.menu[0].name));
   assert.ok(!(await context.cookies()).some(c=>c.name.startsWith("__Host-kafe2")));
   console.log("PASS Chrome HTTP",width,"anonymous map -> branch card -> menu, items",branch.menu.length);
   await context.close();
  }
 }finally{await browser.close()}
})().catch(e=>{console.error(e.message);process.exitCode=1});
