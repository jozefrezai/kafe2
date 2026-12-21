"use strict";
const {chromium}=require(process.env.KAFE2_PLAYWRIGHT_CORE);
const assert=require("node:assert/strict");
const port=Number(process.env.KAFE2_WEB_PREVIEW_PORT);
assert(Number.isInteger(port)&&port>=5189&&port<=5202);
const origin="http://127.0.0.1:"+port;
const report=origin+"/api/discovery/ops/marketer-insights?days=";
let step="startup";
(async()=>{
 const browser=await chromium.launch({channel:"chrome",headless:true,args:["--disable-background-networking","--no-proxy-server","--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1"]});
 try{
  async function fresh(){
   const c=await browser.newContext({serviceWorkers:"block",viewport:{width:1440,height:960}});
   c.setDefaultTimeout(10000);
   await c.route("**/*",r=>new URL(r.request().url()).origin===origin?r.continue():r.abort());
   const page=await c.newPage();
   for(let i=0;i<30;i++){
    try{if((await page.goto(origin+"/shared-demo")).ok())return page;}catch{}
    await new Promise(r=>setTimeout(r,250));
   }
   throw Error("startup");
  }
  async function login(page,role,user){
   step=role+" login";
   await page.locator('a[href="/ops.html?panel='+role+'"]').click();
   await page.locator("#role-username").fill(user);
   await page.locator("#role-password").fill(process.env["KAFE2_UI13_DEMO_"+role.toUpperCase()+"_PASSWORD"]);
   const [r]=await Promise.all([page.waitForResponse(r=>r.url().endsWith("/ops/signin")),page.locator("#role-submit").click()]);
   assert.equal(r.status(),200);
   assert.equal((await r.json()).role.toLowerCase(),role);
   await page.locator("#role-signin").waitFor({state:"hidden"});
   console.log("PASS login "+role+" HTTP 200");
  }
  async function denied(page,expected,label){
   step=label;
   const r=await page.request.get(report+"30",{maxRedirects:0});
   assert.equal(r.status(),expected);
   assert(!/earnedRial|branchId|cafes/.test(await r.text()));
   console.log("PASS "+label+" HTTP "+expected);
  }
  const m=await fresh();
  await denied(m,401,"anonymous");
  await login(m,"marketer","market-demo");
  console.log("READY");
  await new Promise(r=>process.stdin.once("data",r));process.stdin.pause();
  step="earnings menu";
  await m.locator('a[data-view="earnings"]:visible').first().click();
  const select=m.locator(".dash-select:visible").first();
  for(const [days,amount] of [[7,10000],[30,30000],[90,60000]]){
   step="filter "+days;
   const [response]=await Promise.all([m.waitForResponse(r=>r.url()===report+days),select.selectOption(String(days))]);
   assert.equal(response.status(),200);
   const data=await response.json();
   assert.equal(data.days,days);
   assert.equal(data.cafes.length,1);
   assert.equal(data.cafes[0].name,"کافه موج");
   assert.equal(data.cafes[0].introduced,false);
   assert(data.settlements.every(s=>s.branchId===data.cafes[0].id));
   assert.equal(data.financial.earnedRial,amount);
   const money=new Intl.NumberFormat("fa-IR").format(amount/10)+" تومان";
   step="visible amount "+days;
   await m.locator(".dash-kpi:visible").filter({hasText:"پورسانت ثبت‌شده"}).locator(".dash-value").filter({hasText:money}).waitFor();
   console.log("PASS scoped "+days+" days HTTP 200 "+amount+" rial / "+amount/10+" toman visible");
  }
  const manager=await fresh();
  await login(manager,"manager","admin-demo");
  await denied(manager,403,"manager");
  step="logout";
  await m.locator("#ops-logout").click();
  await m.locator("#role-signin").waitFor();
  await denied(m,401,"logged out");
 }finally{await browser.close();}
})().catch(e=>{console.log("FAIL "+step+" "+e.name+" "+(typeof e.actual==="number"?e.actual:""));process.exitCode=1;});
