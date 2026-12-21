"use strict";
const {chromium}=require("../../artifacts/ui13-gate01/playwright/node_modules/playwright-core");
const assert=require("node:assert/strict");
const origin=process.argv[2];
assert.match(origin,/^http:\/\/127\.0\.0\.1:\d+$/);
(async()=>{
 const browser=await chromium.launch({channel:"chrome",headless:true});
 try{
  for(const width of [390,1366]){
   const ctx=await browser.newContext({viewport:{width,height:844},serviceWorkers:"block"});
   await ctx.route("**/*",r=>r.request().url().startsWith(origin+"/")&&r.request().method()==="GET"?r.continue():r.abort());
   const p=await ctx.newPage();p.setDefaultTimeout(6000);
   await p.goto(origin+"/");
   const link=p.locator("#ops-link");
   await p.waitForFunction(()=>document.querySelector("#ops-link")?.hidden===false);
   assert.equal(await link.getAttribute("href"),"/ops.html");
   const response=await p.goto(origin+"/ops.html");
   assert.equal(response.status(),200);
   await p.locator("#role-title").waitFor();
   console.log("PASS Chrome HTTP",width,"home ops href and direct /ops.html 200 chooser");
   const profile=p.waitForResponse(r=>r.url()===origin+"/api/discovery/cafe-enrollment/profile");
   assert.equal((await p.goto(origin+"/cafe-owner-enrollment.html")).status(),200);
   const result=await profile;
   assert.equal(result.status(),503);
   await p.locator("#enroll-status").filter({hasText:"دسترس نیست"}).waitFor();
   assert.equal(await p.locator("#enroll-login").isVisible(),false);
   console.log("PASS Chrome HTTP",width,"direct /cafe-owner-enrollment.html 200 closed on HTTP");
   console.log("Observed Chrome HTTP",width,"enrollment profile GET",result.status());
   await ctx.close();
  }
 }finally{await browser.close()}
})().catch(e=>{console.error(e.message);process.exitCode=1});
