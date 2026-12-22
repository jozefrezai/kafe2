"use strict";
const {chromium}=require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const assert=require("node:assert/strict"),path=require("node:path");
const output=process.argv[2];
assert.match(output,/^artifacts\/ui13-step03-b-[a-f0-9]{8}$/);
const origin="http://127.0.0.1:5198";
(async()=>{
const browser=await chromium.launch(process.env.CHROMIUM_PATH ? {executablePath:process.env.CHROMIUM_PATH,headless:true} : {channel:"chrome",headless:true});
try{
for(const [scenario,states] of Object.entries({normal:[200],retry:[503,503,200],expired:[503,401],immediateExpiry:[401]})){
 const ctx=await browser.newContext({viewport:{width:390,height:844},serviceWorkers:"block"});
 const page=await ctx.newPage(); page.setDefaultTimeout(4000);
 let challenges=0,logins=0,reads=0;
 await ctx.route("**/*",async r=>{
  const u=new URL(r.request().url());
  if(u.origin!==origin)return r.abort();
  if(u.pathname==="/login")return r.fulfill({path:path.join(output,"customer.html")});
  if(["/ui13-customer.js","/discovery.css","/ops-panels.css"].includes(u.pathname))return r.fulfill({path:path.join("src/Kafe2.Web/wwwroot",u.pathname)});
  if(u.pathname==="/ui13/customer/challenge"){challenges++;return r.fulfill({json:{challengeId:"synthetic"}})}
  if(u.pathname==="/ui13/customer/signin"){logins++;return r.fulfill({status:204})}
  if(u.pathname==="/ui13/customer/sessions"){
   if(!logins)return r.fulfill({status:401});
   const status=states[reads++];
   const now=new Date().toISOString();
   return status===200?r.fulfill({json:{lastSuccessfulLoginUtc:now,sessions:[{isCurrent:true,issuedUtc:now}]}}):r.fulfill({status});
  }
  return r.abort();
 });
 await page.goto(origin+"/login");
 await page.fill("#customer-mobile","+12025550179");
 await page.click("#portal-customer-phone button[type=submit]");
 await page.fill("#customer-code","۱۲۳۴۵۶");
 await page.click("#portal-customer-code button[type=submit]");
 const retry=page.locator("#customer-session-retry");
 for(const status of states.filter(s=>s===503)){
  await retry.waitFor();
  assert.equal(await page.locator("#portal-customer-code").isVisible(),false);
  await retry.click();
 }
 const expired=states.at(-1)===401;
 await page.locator(expired?"#customer-mobile":"#customer-account-title").waitFor();
 if(expired)assert.match(await page.locator("#customer-status").innerText(),/نشست پایان/);
 assert.deepEqual([challenges,logins,reads],[1,1,states.length]);
 assert.equal(await retry.isVisible(),false);
 console.log("PASS Chrome UI mock",scenario,"challenge",challenges,"signin",logins,"session GETs after signin",reads,expired?"phone":"account");
 await ctx.close();
}
}finally{await browser.close()}
})().catch(e=>{console.error(e.message);process.exitCode=1});
