"use strict";
const assert=require("node:assert/strict"),path=require("node:path"),{chromium}=require("playwright-core");
const script=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot/ui13-owner-identity.js"),origin="https://localhost",api="/api/discovery/cafe-enrollment";
const challenge="11111111-1111-4111-8111-111111111111",enrollment="22222222-2222-4222-8222-222222222222";
const pairing="ABCDEFGHIJKLMNOPQRSTUVWXYZ234567",proofA="fixture-proof-A",proofB="fixture-proof-B";
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]});
 try{
 for(const width of [390,1366]){
   const page=await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"}),posts=[],errors=[];
   let verifyStatus=400,beginMalformed=true,completeStatus=400,challengeStatus=200,staleAction=null,deferred=null;
   page.on("pageerror",e=>errors.push(e.message));
   await page.route("**/*",async route=>{
     const req=route.request(),u=new URL(req.url()),p=u.pathname;
     if(u.origin!==origin){errors.push("external");return route.abort();}
     if(p==="/fixture")return route.fulfill({contentType:"text/html; charset=utf-8",body:'<meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><body data-role="owner" dir="rtl"><div id="host"></div><script type="module">import {mountPendingOwnerIdentity} from "/ui13-owner-identity.js";window.fixtureHidden=false;Object.defineProperty(document,"hidden",{configurable:true,get:()=>window.fixtureHidden});window.mount=(proof="fixture-proof-A")=>{window.displayed=proof;window.done=false;window.denied=false;window.visibilityLost=false;window.fixtureHidden=false;return mountPendingOwnerIdentity(document.getElementById("host"),{phone:"۰۹۱۲۰۰۰۰۰۰۰",profileEvidence:proof,isCurrent:()=>window.displayed===proof,onComplete:()=>window.done=true,onUnauthorized:message=>{window.denied=true;window.denialMessage=message;},onVisibilityLost:()=>window.visibilityLost=true});};window.dispose=window.mount();</script></body>'});
     if(p==="/ui13-owner-identity.js")return route.fulfill({path:script,contentType:"text/javascript"});
     if(req.method()!=="POST"||!p.startsWith(api)){errors.push(req.method()+" "+p);return route.abort();}
     const data=req.postDataJSON();posts.push([p,data]);
     assert.ok([proofA,proofB].includes(data.profileEvidence),"expected exact displayed test proof");
     assert.equal("branchId" in data,false);assert.equal("ownerId" in data,false);
     if(staleAction===p)return route.fulfill({status:409,json:{error:"profile_context_changed"}});
     const held=deferred;
     if(held?.action===p){held.started();await held.release;}
     try{
       if(p===api+"/phone/challenge")return await (challengeStatus===200?route.fulfill({json:{challengeId:challenge}}):route.fulfill({status:challengeStatus}));
       if(p===api+"/phone/verify")return await route.fulfill({status:verifyStatus});
       if(p===api+"/mfa/begin")return await route.fulfill({json:{enrollmentId:enrollment,pairingKey:beginMalformed?"invalid":pairing}});
       if(p===api+"/mfa/complete")return await route.fulfill({status:completeStatus});
       errors.push(p);return await route.abort();
     }catch(e){
       // The test explicitly aborts a held request on visibility/context invalidation.
       // No other routing failure is accepted.
       if(held?.action!==p||!held.expectedAbort)throw e;
     }finally{if(held?.action===p)held.finished();}
   });
   const click=label=>page.getByRole("button",{name:label,exact:true}).click();
   const field=name=>page.locator("#owner-identity-"+name);
   const open=async(proof=proofA)=>{
     await page.evaluate(proof=>{window.dispose();window.dispose=window.mount(proof);},proof);
     await page.getByRole("button",{name:"ارسال کد تأیید شماره",exact:true}).waitFor();
   };
   async function startChallenge(){
     await click("ارسال کد تأیید شماره");await field("phone-code").waitFor();
   }
   async function verifyGood(){
     verifyStatus=204;await field("phone-code").fill("123456");await click("تأیید کد پیامک");
     await page.getByText("شماره تأیید شد. احراز هویت را فعال کنید.",{exact:true}).waitFor();
   }
   async function pairGood(){
     beginMalformed=false;await click("فعال‌سازی برنامهٔ احراز هویت");await field("pairing-key").waitFor();
     assert.equal(await field("pairing-key").textContent(),pairing);
   }
   async function fillPair(){
     await field("login").fill("owner-demo");await field("password").fill("Synthetic-Password");await field("totp").fill("123456");
     await page.getByLabel("مالکیت این پرونده و تکمیل حساب را تأیید می‌کنم.").check();
   }
   async function detachedClears(key,password,totp){
     assert.equal(await key.evaluate(el=>el.textContent),"");
     assert.equal(await password.evaluate(el=>el.value),"");
     assert.equal(await totp.evaluate(el=>el.value),"");
     assert.equal(await page.locator("#host section").count(),0);
   }
   function hold(action){
     let start,release,finished;
     const started=new Promise(resolve=>start=resolve),released=new Promise(resolve=>release=resolve),settled=new Promise(resolve=>finished=resolve);
     deferred={action,started:start,release:released,finished,expectedAbort:false};
     function bounded(p,label){let timer;return Promise.race([p,new Promise((_,reject)=>{timer=setTimeout(()=>reject(Error(label)),10000);})]).finally(()=>clearTimeout(timer));}
     return {waitStarted:()=>bounded(started,"held request not observed"),release:()=>release(),waitSettled:()=>bounded(settled,"held request not settled"),expectAbort:()=>{deferred.expectedAbort=true;}};
   }
   await page.goto(origin+"/fixture");await page.getByRole("button",{name:"ارسال کد تأیید شماره"}).waitFor();
   assert.equal(posts.length,0);
   await startChallenge();
   assert.deepEqual(posts[0],[api+"/phone/challenge",{phone:"+989120000000",profileEvidence:proofA}]);
   await field("phone-code").fill("۱۱۲۲۳۳");await click("تأیید کد پیامک");
   await page.getByText("کد تأیید نشد. کد را بررسی کنید.",{exact:true}).waitFor();assert.equal(await field("phone-code").inputValue(),"");
   assert.deepEqual(posts[1],[api+"/phone/verify",{phone:"+989120000000",challengeId:challenge,code:"112233",profileEvidence:proofA}]);
   await verifyGood();
   assert.deepEqual(posts[2],[api+"/phone/verify",{phone:"+989120000000",challengeId:challenge,code:"123456",profileEvidence:proofA}]);
   await click("فعال‌سازی برنامهٔ احراز هویت");
   await page.getByText("کلید تأیید نشد. اگر کلید صادر شده، برای درخواست تازه باید منتظر انقضا بمانید.",{exact:true}).waitFor();
   assert.deepEqual(posts[3],[api+"/mfa/begin",{challengeId:challenge,profileEvidence:proofA}]);
   assert.equal(await field("pairing-key").textContent(),"");assert.equal(await field("pairing-key").isVisible(),false);
   await pairGood();assert.deepEqual(posts[4],[api+"/mfa/begin",{challengeId:challenge,profileEvidence:proofA}]);
   await fillPair();
   await click("تأیید مالکیت و تکمیل حساب");
   await page.getByText("تکمیل حساب تأیید نشد؛ همان اطلاعات اولیه و کد تازه را وارد کنید.",{exact:true}).waitFor();
   assert.equal(await field("password").inputValue(),"");assert.equal(await field("totp").inputValue(),"");
   assert.deepEqual(posts[5],[api+"/mfa/complete",{enrollmentId:enrollment,login:"owner-demo",password:"Synthetic-Password",code:"123456",acceptOwner:true,profileEvidence:proofA}]);
   completeStatus=204;await field("password").fill("Synthetic-Password");await field("totp").fill("654321");
   await click("تأیید مالکیت و تکمیل حساب");
   await page.waitForFunction(()=>window.done===true);
   assert.deepEqual(Object.keys(posts.at(-1)[1]).sort(),["acceptOwner","code","enrollmentId","login","password","profileEvidence"].sort());
   assert.equal(posts.at(-1)[1].enrollmentId,enrollment);assert.equal(posts.at(-1)[1].profileEvidence,proofA);
   assert.equal(await field("pairing-key").textContent(),"");assert.equal(await field("password").inputValue(),"");
   assert.equal(await page.evaluate(()=>localStorage.length+sessionStorage.length),0);
   // Preserve prior unauthorized, role isolation checks: 401 now clears/removes the panel.
   await open();
   const unauthorizedKey=await field("pairing-key").elementHandle(),unauthorizedPassword=await field("password").elementHandle(),unauthorizedTotp=await field("totp").elementHandle();
   challengeStatus=401;await click("ارسال کد تأیید شماره");await page.waitForFunction(()=>window.denied===true);
   await page.locator("#host section").waitFor({state:"detached"});await detachedClears(unauthorizedKey,unauthorizedPassword,unauthorizedTotp);
   challengeStatus=200;
   // Each of the four exact action requests gets the same stale-context conflict.
   for(const action of ["/phone/challenge","/phone/verify","/mfa/begin","/mfa/complete"]){
     await open();staleAction=null;
     if(action!=="/phone/challenge")await startChallenge();
     if(action==="/mfa/begin"||action==="/mfa/complete")await verifyGood();
     if(action==="/mfa/complete"){await pairGood();await fillPair();}
     const key=await field("pairing-key").elementHandle(),password=await field("password").elementHandle(),totp=await field("totp").elementHandle(),oldChallenge=await page.locator("#host > section > button").first().elementHandle();
     staleAction=api+action;
     if(action==="/phone/challenge")await click("ارسال کد تأیید شماره");
     else if(action==="/phone/verify"){await field("phone-code").fill("123456");await click("تأیید کد پیامک");}
     else if(action==="/mfa/begin")await click("فعال‌سازی برنامهٔ احراز هویت");
     else await click("تأیید مالکیت و تکمیل حساب");
     await page.waitForFunction(()=>window.denied===true);
     await page.locator("#host section").waitFor({state:"detached"});
     await detachedClears(key,password,totp);
     assert.equal(await page.evaluate(()=>window.denialMessage),"نشست این پرونده تغییر کرده است. دوباره وارد پرونده شوید.");
     assert.equal(await page.evaluate(()=>window.done),false);
     assert.equal(posts.at(-1)[0],staleAction);assert.equal(posts.at(-1)[1].profileEvidence,proofA);
     const count=posts.length;await oldChallenge.evaluate(el=>el.click());assert.equal(posts.length,count);
     staleAction=null;
   }
   // New displayed proof B is used only by an explicit fresh mount.
   await open(proofB);await startChallenge();assert.deepEqual(posts.at(-1),[api+"/phone/challenge",{phone:"+989120000000",profileEvidence:proofB}]);
   await verifyGood();
   // Current display changes while the old valid pairing response is held.
   const oldKey=await field("pairing-key").elementHandle(),oldPassword=await field("password").elementHandle(),oldTotp=await field("totp").elementHandle();
   const delayedPair=hold(api+"/mfa/begin");await click("فعال‌سازی برنامهٔ احراز هویت");await delayedPair.waitStarted();
   await page.evaluate(()=>{window.displayed="different-current-context";});
   delayedPair.expectAbort();delayedPair.release();await delayedPair.waitSettled();
   await page.locator("#host > section").waitFor({state:"detached"});await detachedClears(oldKey,oldPassword,oldTotp);
   assert.equal(await page.evaluate(()=>window.done||window.denied),false);deferred=null;
   // Controlled visibility event in real Chromium: key and typed secrets are wiped on hide.
   await open();await startChallenge();await verifyGood();await pairGood();await fillPair();
   const visibilityKey=await field("pairing-key").elementHandle(),visibilityPassword=await field("password").elementHandle(),visibilityTotp=await field("totp").elementHandle();
   const beforeHide=posts.length;
   await page.evaluate(()=>{window.fixtureHidden=true;document.dispatchEvent(new Event("visibilitychange"));});
   await page.waitForFunction(()=>window.visibilityLost===true);await detachedClears(visibilityKey,visibilityPassword,visibilityTotp);assert.equal(posts.length,beforeHide);
   // Held successful completion after hide can never restore key or complete the stale UI.
   await open();await startChallenge();await verifyGood();await pairGood();await fillPair();
   const lateKey=await field("pairing-key").elementHandle(),latePassword=await field("password").elementHandle(),lateTotp=await field("totp").elementHandle();
   const delayedComplete=hold(api+"/mfa/complete");await click("تأیید مالکیت و تکمیل حساب");await delayedComplete.waitStarted();
   delayedComplete.expectAbort();await page.evaluate(()=>{window.fixtureHidden=true;document.dispatchEvent(new Event("visibilitychange"));});
   await page.waitForFunction(()=>window.visibilityLost===true);await detachedClears(lateKey,latePassword,lateTotp);
   delayedComplete.release();await delayedComplete.waitSettled();
   assert.equal(await page.evaluate(()=>window.done||window.denied),false);deferred=null;
   assert.equal(await page.evaluate(()=>localStorage.length+sessionStorage.length),0);
   await page.evaluate(()=>{window.dispose();document.body.dataset.role="manager";window.mount();});
   assert.equal(await page.locator("#host section").count(),0);
   assert.deepEqual(errors,[]);
   console.log("PASS owner identity",width,"explicit phone challenge, bad code, rejected malformed key, safe pairing, password/TOTP clear, 401 and manager isolation; all four stale 409, fresh proof, late pairing, visibility and late completion");
   await page.close();
 }
 }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
