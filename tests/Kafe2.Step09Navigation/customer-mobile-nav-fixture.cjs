"use strict";
// Candidate-only Step 09 synthetic browser fixture; no real authentication, SQL,
// provider calls, live hosting or real mobile device. All HTTP is Playwright-fulfilled.
const assert=require("node:assert/strict"),path=require("node:path"),fs=require("node:fs");
const {chromium}=require("playwright-core");
const root=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot"),origin="https://customer-navigation.fixture.invalid";
const area="/ui13/customer", now="2026-12-22T08:30:00Z";
const good={lastSuccessfulLoginUtc:now,sessions:[{isCurrent:true,issuedUtc:now}]};
const multi={lastSuccessfulLoginUtc:now,sessions:[...good.sessions,{isCurrent:false,issuedUtc:now}]};
const duplicate={lastSuccessfulLoginUtc:now,sessions:[...good.sessions,...good.sessions]};
const ok=body=>({status:200,json:body??good}),status=value=>({status:value});
const staticFiles=new Set(["/ui13-customer.js","/ui13-step09-mobile-nav.mjs","/ui13-brand.js","/discovery.css",
 "/ops-panels.css","/typography.css","/ui13-ocean.css","/cafe-icon.svg","/fonts/Vazirmatn.woff2"]);
const contentType=file=>file.endsWith(".js")||file.endsWith(".mjs")?"text/javascript; charset=utf-8":
 file.endsWith(".css")?"text/css; charset=utf-8":file.endsWith(".svg")?"image/svg+xml":file.endsWith(".woff2")?"font/woff2":"text/html; charset=utf-8";
const csp="default-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'; img-src 'self' data:;";
function deferred(){let resolve;const promise=new Promise(r=>{resolve=r;});return {promise,resolve};}
function held(reply){return {reply,dispatched:deferred(),release:deferred(),fulfilled:deferred()};}
async function fixture(browser,viewport,initial,policy={}) {
 const ctx=await browser.newContext({viewport,serviceWorkers:"block"}),page=await ctx.newPage();
 page.setDefaultTimeout(5000);
 const sessions=[initial],calls={sessions:0,challenges:0,logins:0,signouts:0,revokes:0,modules:0},errors=[];
 let moduleBarrier=policy.moduleBarrier??null;
 page.on("pageerror",err=>errors.push(err.message));
 // Route interception may not expose browser-generated Cache-Control, so observe
 // the actual fetch options before forwarding every request to the untouched fetch.
 await page.addInitScript(()=>{
   const original=window.fetch;window.__customerNavigationSessionRequests=[];
   window.fetch=function(input,options){
     if(input==="/ui13/customer/sessions"){
       window.__customerNavigationSessionRequests.push({
         method:options?.method,cache:options?.cache,credentials:options?.credentials,redirect:options?.redirect});
     }
     return original.apply(this,arguments);
   };
 });
 async function deliver(route,reply){
   if(reply?.reply){
     reply.dispatched.resolve();await reply.release.promise;
     try {await route.fulfill(reply.reply);}finally{reply.fulfilled.resolve();}
     return;
   }
   await route.fulfill(reply);
 }
 await ctx.route("**/*",async route=>{
  const req=route.request(),u=new URL(req.url()),p=u.pathname;
  try{
   assert.equal(u.origin,origin,"no external origin");
   if(req.method()==="GET"){
    if(p==="/login")return route.fulfill({path:path.join(root,"ui13-customer.html"),contentType:"text/html; charset=utf-8",headers:{"Content-Security-Policy":csp}});
    if(p===area+"/sessions"){
      calls.sessions++;
      const next=sessions.shift();assert.ok(next,"unexpected session request");
      return deliver(route,next);
    }
    if(p==="/ui13/appearance/customer")return route.fulfill({status:503});
    if(p==="/favicon.ico")return route.fulfill({status:404});
    if(p==="/")return route.fulfill({body:'<!doctype html><html lang="fa" dir="rtl"><title>Map route fixture</title><input id="query"></html>',contentType:"text/html"});
    if(staticFiles.has(p)) {
      const file=path.join(root,p.slice(1));assert.ok(fs.existsSync(file),p);
      if(p==="/ui13-step09-mobile-nav.mjs"){
        calls.modules++;
        if(moduleBarrier){moduleBarrier.reply={path:file,contentType:contentType(p)};return deliver(route,moduleBarrier);}
      }
      return route.fulfill({path:file,contentType:contentType(p)});
    }
   } else if(req.method()==="POST"){
    if(p===area+"/challenge"){calls.challenges++;assert.deepEqual(req.postDataJSON(),{mobile:"+12025550183"});return route.fulfill({json:{challengeId:"fixture-only"}});}
    if(p===area+"/signin"){calls.logins++;assert.equal(req.postDataJSON().challengeId,"fixture-only");return route.fulfill({status:204});}
    if(p===area+"/signout"){calls.signouts++;return deliver(route,policy.signout??status(204));}
    if(p===area+"/revoke-others"){calls.revokes++;return deliver(route,policy.revoke??status(204));}
   }
   assert.fail("unexpected route "+req.method()+" "+p);
  }catch(e){errors.push(e.message);try{await route.abort();}catch{}}
 });
 try{
   await page.goto(origin+"/login",{waitUntil:"domcontentloaded"});
   return {page,ctx,calls,errors,sessions,
      async finish(){
         assert.deepEqual(errors,[]);assert.deepEqual(sessions,[],"unconsumed session request");
         assert.deepEqual(await page.evaluate(()=>window.__customerNavigationSessionRequests),
             Array.from({length:calls.sessions},()=>({method:"GET",cache:"no-store",credentials:"same-origin",redirect:"error"})));
         await ctx.close();
      }};
 }catch(e){await ctx.close();throw e;}
}
const navSelector="#customer-mobile-nav";
async function noNavigation(page) {
 await page.locator(navSelector).waitFor({state:"hidden"});
 assert.equal(await page.locator(navSelector+" a").count(),0);
}
async function navigation(page){
 const nav=page.locator(navSelector);await nav.waitFor({state:"visible"});
 assert.equal(await nav.getAttribute("aria-label"),"ناوبری مشتری");
 assert.deepEqual(await nav.locator("a").allTextContents(),["نقشه","جست‌وجو","حساب"]);
 assert.deepEqual(await nav.locator("a").evaluateAll(els=>els.map(el=>el.getAttribute("href"))),["/","/#query","/login#portal-customer-account"]);
 assert.equal(await nav.locator("a[aria-current=page]").count(),1);
 assert.equal(await nav.locator("a[aria-current=page]").innerText(),"حساب");
 assert.equal(await page.evaluate(()=>document.documentElement.dir),"rtl");
 await page.evaluate(()=>document.fonts.ready);
 assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),true);
 assert.equal(await nav.locator("a").evaluateAll(els=>els.every(el=>el.getBoundingClientRect().height>=44&&el.getBoundingClientRect().width>0)),true);
 assert.equal(await page.evaluate(()=>Object.keys(localStorage).some(k=>/mobile-nav|nav-proof/i.test(k))),false);
}
async function lifetimeRoundTrip(page){
 // Synthetic lifecycle event delivery exercises the real browser listeners; this
 // does NOT claim an actual cross-document BFCache acceptance or background tab test.
 await page.evaluate(()=>{
  window.dispatchEvent(new PageTransitionEvent("pagehide",{persisted:true}));
  window.dispatchEvent(new PageTransitionEvent("pageshow",{persisted:true}));
 });
}
async function frameBarrier(page){await page.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))));}
async function login(f){
 const p=f.page;await p.locator("#customer-mobile").waitFor();
 await noNavigation(p);
 f.sessions.push(ok());
 await p.fill("#customer-mobile","+12025550183");
 await p.click("#portal-customer-phone button[type=submit]");
 await p.fill("#customer-code","۱۲۳۴۵۶");
 await p.click("#portal-customer-code button[type=submit]");
 await navigation(p);
 assert.deepEqual([f.calls.challenges,f.calls.logins,f.calls.sessions],[1,1,2],"one GET per actual session validation");
 assert.equal(await p.locator("#customer-account-title").evaluate(el=>document.activeElement===el),true);
 await p.keyboard.press("Tab");
 assert.equal(await p.locator(navSelector+" a").nth(0).evaluate(el=>document.activeElement===el),true);
 await p.keyboard.press("Tab");
 assert.equal(await p.locator(navSelector+" a").nth(1).evaluate(el=>document.activeElement===el),true);
 await p.keyboard.press("Tab");
 assert.equal(await p.locator(navSelector+" a").nth(2).evaluate(el=>document.activeElement===el),true);
 await p.keyboard.press("Enter");
 assert.equal(await p.locator("#customer-account-title").evaluate(el=>document.activeElement===el),true);
}
(async()=>{
 const options=process.env.CHROMIUM_PATH?{executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]}:{channel:"chrome",headless:true};
 const browser=await chromium.launch(options);
 try{
  for(const viewport of [{width:360,height:800},{width:430,height:932}]){
   // Normal actual HTML/JS: guest -> synthetic sign-in -> keyboard nav; failed
   // revalidation must erase navigation while allowing a session-only retry.
   let f=await fixture(browser,viewport,status(401));
   await login(f);
   f.sessions.push(status(503),ok());
   await lifetimeRoundTrip(f.page);
   await f.page.locator("#customer-session-retry").waitFor();
   await noNavigation(f.page);
   assert.equal(await f.page.locator("#customer-sessions li").count(),0);
   await f.page.click("#customer-session-retry");await navigation(f.page);
   assert.deepEqual([f.calls.challenges,f.calls.logins,f.calls.sessions],[1,1,4]);
   f.sessions.push(status(403));await lifetimeRoundTrip(f.page);
   await f.page.locator("#customer-mobile").waitFor();await noNavigation(f.page);
   assert.equal(f.calls.sessions,5);
   await f.finish();
   console.log("PASS guest/login/keyboard, 503 retry, 403 revocation "+viewport.width+"x"+viewport.height);

   // Logout occurs during a delayed prior session-validation response.
   f=await fixture(browser,viewport,ok());await navigation(f.page);
   const stale=held(ok());
   f.sessions.push(stale);
   // New fixture policy object is fixed, so the real signout route here is 204.
   await lifetimeRoundTrip(f.page);await stale.dispatched.promise;await noNavigation(f.page);
   await f.page.click("#customer-logout");await f.page.locator("#customer-mobile").waitFor();
   stale.release.resolve();await stale.fulfilled.promise;await frameBarrier(f.page);await noNavigation(f.page);
   assert.equal(await f.page.locator("#customer-sessions li").count(),0);
   assert.deepEqual([f.calls.sessions,f.calls.signouts],[2,1]);
   await f.finish();
   console.log("PASS delayed previous session cannot restore navigation after logout "+viewport.width+"x"+viewport.height);

   // Dynamic module response delays a pending mount until after signout.
   const delayedModule=held({});
   f=await fixture(browser,viewport,ok(),{moduleBarrier:delayedModule});
   await delayedModule.dispatched.promise;await f.page.locator("#portal-customer-account").waitFor();await noNavigation(f.page);
   await f.page.click("#customer-logout");await f.page.locator("#customer-mobile").waitFor();
   delayedModule.release.resolve();await delayedModule.fulfilled.promise;await frameBarrier(f.page);
   await noNavigation(f.page);assert.deepEqual([f.calls.modules,f.calls.sessions,f.calls.signouts],[1,1,1]);
   await f.finish();
   console.log("PASS delayed module import cannot mount after logout "+viewport.width+"x"+viewport.height);

   // Account expiry returned during another-device revocation hides scoped nav.
   const revoke=held(status(403));
   f=await fixture(browser,viewport,ok(multi),{revoke});
   await navigation(f.page);await f.page.click("#customer-revoke");await revoke.dispatched.promise;
   await noNavigation(f.page);revoke.release.resolve();
   await f.page.locator("#customer-mobile").waitFor();assert.equal(f.calls.revokes,1);await f.finish();
   console.log("PASS revoke intent and 403 keep navigation closed "+viewport.width+"x"+viewport.height);

   // An ambiguous session cannot activate the account or navigation.
   f=await fixture(browser,viewport,ok(duplicate));
   await f.page.locator("#customer-mobile").waitFor();await noNavigation(f.page);
   assert.equal(await f.page.locator("#portal-customer-account").isVisible(),false);
   assert.deepEqual([f.calls.sessions,f.calls.modules],[1,0]);await f.finish();
   console.log("PASS ambiguous current-session proof rejected "+viewport.width+"x"+viewport.height);

   // Failed signout remains fail-closed; only a genuinely fresh session check can restore.
   const failedSignout=held(status(503));f=await fixture(browser,viewport,ok(),{signout:failedSignout});
   await navigation(f.page);await f.page.click("#customer-logout");await failedSignout.dispatched.promise;await noNavigation(f.page);
   failedSignout.release.resolve();await f.page.waitForFunction(()=>document.querySelector("#customer-status").textContent.includes("خروج کامل نشد"));
   await noNavigation(f.page);assert.equal(await f.page.locator("#customer-sessions li").count(),0);
   f.sessions.push(ok());await lifetimeRoundTrip(f.page);await navigation(f.page);
   assert.deepEqual([f.calls.sessions,f.calls.signouts],[2,1]);await f.finish();
   console.log("PASS failed logout clears nav until fresh validated session "+viewport.width+"x"+viewport.height);
  }
  console.log("PASS 12 independent synthetic customer navigation scenarios; actual browser DOM, no SQL or hosting.");
 }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
