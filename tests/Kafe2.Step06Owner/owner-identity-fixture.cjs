"use strict";
const assert=require("node:assert/strict"),path=require("node:path"),{chromium}=require("playwright-core");
const script=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot/ui13-owner-identity.js"),origin="https://localhost",api="/api/discovery/cafe-enrollment";
const challenge="11111111-1111-4111-8111-111111111111",enrollment="22222222-2222-4222-8222-222222222222";
const pairing="ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]});
 try{
 for(const width of [390,1366]){
   const page=await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"}),posts=[],errors=[];
   let verifyStatus=400,beginMalformed=true,completeStatus=400,challengeStatus=200;
   page.on("pageerror",e=>errors.push(e.message));
   await page.route("**/*",route=>{
     const req=route.request(),u=new URL(req.url()),p=u.pathname;
     if(u.origin!==origin){errors.push("external");return route.abort();}
     if(p==="/fixture")return route.fulfill({contentType:"text/html; charset=utf-8",body:'<meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><body data-role="owner" dir="rtl"><div id="host"></div><script type="module">import {mountPendingOwnerIdentity} from "/ui13-owner-identity.js";window.mount=()=>mountPendingOwnerIdentity(document.getElementById("host"),{phone:"۰۹۱۲۰۰۰۰۰۰۰",onComplete:()=>window.done=true,onUnauthorized:()=>window.denied=true});window.dispose=window.mount();</script></body>'});
     if(p==="/ui13-owner-identity.js")return route.fulfill({path:script,contentType:"text/javascript"});
     if(req.method()!=="POST"||!p.startsWith(api)){errors.push(req.method()+" "+p);return route.abort();}
     const data=req.postDataJSON();posts.push([p,data]);
     if(p===api+"/phone/challenge")return challengeStatus===200?route.fulfill({json:{challengeId:challenge}}):route.fulfill({status:challengeStatus});
     if(p===api+"/phone/verify")return route.fulfill({status:verifyStatus});
     if(p===api+"/mfa/begin")return route.fulfill({json:{enrollmentId:enrollment,pairingKey:beginMalformed?"invalid":pairing}});
     if(p===api+"/mfa/complete")return route.fulfill({status:completeStatus});
     errors.push(p);return route.abort();
   });
   const click=label=>page.getByRole("button",{name:label,exact:true}).click();
   const field=name=>page.locator("#owner-identity-"+name);
   await page.goto(origin+"/fixture");await page.getByRole("button",{name:"ارسال کد تأیید شماره"}).waitFor();
   assert.equal(posts.length,0);
   await click("ارسال کد تأیید شماره");await field("phone-code").waitFor();
   assert.deepEqual(posts[0],[api+"/phone/challenge",{phone:"+989120000000"}]);
   await field("phone-code").fill("۱۱۲۲۳۳");await click("تأیید کد پیامک");
   await page.getByText("کد تأیید نشد. کد را بررسی کنید.",{exact:true}).waitFor();assert.equal(await field("phone-code").inputValue(),"");
   assert.deepEqual(posts[1],[api+"/phone/verify",{phone:"+989120000000",challengeId:challenge,code:"112233"}]);
   verifyStatus=204;await field("phone-code").fill("123456");await click("تأیید کد پیامک");
   await page.getByText("شماره تأیید شد. احراز هویت را فعال کنید.",{exact:true}).waitFor();
   await click("فعال‌سازی برنامهٔ احراز هویت");
   await page.getByText("کلید تأیید نشد. اگر کلید صادر شده، برای درخواست تازه باید منتظر انقضا بمانید.",{exact:true}).waitFor();
   assert.equal(await field("pairing-key").textContent(),"");assert.equal(await field("pairing-key").isVisible(),false);
   beginMalformed=false;await click("فعال‌سازی برنامهٔ احراز هویت");
   await field("pairing-key").waitFor();assert.equal(await field("pairing-key").textContent(),pairing);
   await field("login").fill("owner-demo");await field("password").fill("Synthetic-Password");await field("totp").fill("123456");
   await page.getByLabel("مالکیت این پرونده و تکمیل حساب را تأیید می‌کنم.").check();
   await click("تأیید مالکیت و تکمیل حساب");
   await page.getByText("تکمیل حساب تأیید نشد؛ همان اطلاعات اولیه و کد تازه را وارد کنید.",{exact:true}).waitFor();
   assert.equal(await field("password").inputValue(),"");assert.equal(await field("totp").inputValue(),"");
   completeStatus=204;await field("password").fill("Synthetic-Password");await field("totp").fill("654321");
   await click("تأیید مالکیت و تکمیل حساب");
   await page.waitForFunction(()=>window.done===true);
   assert.deepEqual(Object.keys(posts.at(-1)[1]).sort(),["acceptOwner","code","enrollmentId","login","password"].sort());
   assert.equal(posts.at(-1)[1].enrollmentId,enrollment);
   assert.equal(await field("pairing-key").textContent(),"");assert.equal(await field("password").inputValue(),"");
   assert.equal(await page.evaluate(()=>localStorage.length+sessionStorage.length),0);
   await page.evaluate(()=>{window.dispose();window.dispose=window.mount();});
   challengeStatus=401;await click("ارسال کد تأیید شماره");await page.waitForFunction(()=>window.denied===true);
   assert.equal(await field("pairing-key").textContent(),"");
   await page.evaluate(()=>{window.dispose();document.body.dataset.role="manager";window.mount();});
   assert.equal(await page.locator("#host section").count(),0);
   assert.deepEqual(errors,[]);
   console.log("PASS owner identity",width,"explicit phone challenge, bad code, rejected malformed key, safe pairing, password/TOTP clear, 401 and manager isolation");
   await page.close();
 }
 }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
