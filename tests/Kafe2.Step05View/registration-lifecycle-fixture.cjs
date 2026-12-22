"use strict";
// Synthetic browser exercise of the real, gate-controlled Step05 registration module.
// No live application, SQL, external network, or production credentials.
const assert=require("node:assert/strict"),path=require("node:path"),{chromium}=require("playwright-core");
const web=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot"),origin="https://kafe2-registration-fixture.invalid";
const api="/ui13/organization/marketer/registration";
const city="11111111-1111-4111-8111-111111111111",other="22222222-2222-4222-8222-222222222222",branch="33333333-3333-4333-8333-333333333333";
const cityData=(name="بوشهر",truncated=false)=>({cities:[{id:city,name}],truncated});
const pending={branchId:branch,state:"pending",replay:false};
const pause=ms=>new Promise(r=>setTimeout(r,ms));
const id=i=>"11111111-1111-4111-8111-"+i.toString(16).padStart(12,"0");
async function until(test,label){for(let i=0;i<100;i++){if(test())return;await pause(20);}assert.fail(label);}
(async()=>{
 const browser=await chromium.launch(process.env.CHROMIUM_PATH?{executablePath:process.env.CHROMIUM_PATH,headless:true}:{channel:"chrome",headless:true});
 try{for(const width of [390,1366]){
   const page=await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"}),posts=[],errors=[],holds=[];
   page.setDefaultTimeout(5000);
   let cityMode="ok",postMode="ok",gets=0;
   page.on("pageerror",e=>errors.push(e.message));
   await page.route("**/*",async route=>{
     const r=route.request(),u=new URL(r.url()),p=u.pathname;
     if(u.origin!==origin){errors.push("external "+u.origin);return route.abort();}
     if(p==="/fixture"){
       const role=u.searchParams.get("role")==="manager"?"manager":"marketer",gate=u.searchParams.get("gate")==="on"?"true":"false";
       const hide=u.searchParams.get("hidden")==="yes"?" hidden":"";
       return route.fulfill({contentType:"text/html; charset=utf-8",body:'<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><body data-role="'+role+'" data-pending-owner-onboarding="'+gate+'" dir="rtl" lang="fa"><section id="portal-account"'+hide+'></section><script type="module">import "/ui13-marketer-registration.js";window.fixtureLoaded=true;</script>'});
     }
     if(p==="/ui13-marketer-registration.js"&&r.method()==="GET")return route.fulfill({path:path.join(web,p.slice(1)),contentType:"text/javascript"});
     if(p===api+"/cities"&&r.method()==="GET"){
       gets++;
       if(cityMode==="hold"){
         await new Promise(resolve=>holds.push({type:"cities",release:resolve}));
         // The document aborts stale fetches as part of the proof.
         return route.fulfill({json:cityData("شهر قدیمی")}).catch(()=>{});
       }
       if(cityMode==="empty")return route.fulfill({json:{cities:[],truncated:false}});
       if(cityMode==="cap"||cityMode==="overflow"){
         return route.fulfill({json:{cities:Array.from({length:cityMode==="cap"?100:101},(_,i)=>({id:id(i+1),name:"شهر "+(i+1)})),truncated:true}});
       }
       if(cityMode==="uppercaseDuplicate")return route.fulfill({json:{cities:[{id:other.slice(0,-1)+"a",name:"یک"},{id:other.slice(0,-1)+"A",name:"دو"}],truncated:false}});
       if(cityMode==="literal")return route.fulfill({json:cityData("<img src='/not-requested' onerror='alert(1)'>")});
       return route.fulfill({json:cityData()});
     }
     if(p===api&&r.method()==="POST"){
       posts.push(r.postDataJSON());
       if(postMode==="hold"){
         await new Promise(resolve=>holds.push({type:"post",release:resolve}));
         return route.fulfill({json:pending}).catch(()=>{});
       }
       return route.fulfill({json:pending});
     }
     errors.push(r.method()+" "+p);return route.abort();
   });
   const account=page.locator("#portal-account"),panel=page.locator("#marketer-registration"),field=id=>page.locator("#registration-"+id);
   const button=label=>page.getByRole("button",{name:label,exact:true});
   const summary=()=>page.getByText("ثبت اولیهٔ کافه",{exact:true});
   const show=()=>account.evaluate(n=>n.hidden=false),hide=()=>account.evaluate(n=>n.hidden=true);
   async function load(params){await page.goto(origin+"/fixture?"+params);await page.waitForFunction(()=>window.fixtureLoaded===true);}
   async function release(type){await until(()=>holds.some(h=>h.type===type),"fixture request never reached handler");holds.splice(holds.findIndex(h=>h.type===type),1)[0].release();}
   async function opened(){await summary().click();await field("city").waitFor();}
   async function shut(){await summary().click();await page.waitForFunction(()=>{const n=document.getElementById("marketer-registration");return n&&!n.open&&n.querySelector("[role=status]").textContent==="";});}
   async function complete(secret){
     await field("city").selectOption(city);
     await field("name").fill("کافه آزمون");await field("address").fill("نشانی نمونه");
     await field("latitude").fill("۲۸٫۹۱");await field("longitude").fill("۵۰٫۸۵");
     await button("مرحلهٔ بعد").click();
     await field("login").fill("owner-fixture");
     await field("password").fill(secret);
     await button("بازبینی").click();
     assert.equal(await panel.getByText(/نام کاربری owner-fixture/).count(),1);
     assert.equal((await panel.textContent()).includes(secret),false);
     await page.getByLabel("اطلاعات و ایجاد پروندهٔ خصوصی را تأیید می‌کنم.").check();
   }
   await load("gate=off&role=marketer");assert.equal(await panel.count(),0);assert.equal(gets,0);
   await load("gate=on&role=manager");assert.equal(await panel.count(),0);assert.equal(gets,0);
   await load("gate=on&role=marketer&hidden=yes");
   assert.equal(await panel.count(),0);
   await show();await panel.waitFor();assert.equal(gets,0); // Closed details must not fetch.
   cityMode="hold";await summary().click();
   await until(()=>holds.some(h=>h.type==="cities"),"old cities request not held");
   await hide();await panel.waitFor({state:"detached"});
   cityMode="empty";await show();await panel.waitFor();await summary().click();
   await panel.getByText("برای این حساب شهر مجازی ثبت نشده است.",{exact:true}).waitFor();
   await release("cities");await pause(50);
   assert.equal(await field("city").isVisible(),false);assert.equal(await field("city").locator("option").count(),0);
   // A valid 100-entry cap is accepted; 101 rows and case-folded duplicate IDs fail closed.
   cityMode="cap";await shut();await opened();
   assert.equal(await field("city").locator("option").count(),101);
   await panel.getByText("۱۰۰ شهر اول نمایش داده شده‌اند.",{exact:true}).waitFor();
   cityMode="overflow";await shut();await summary().click();
   await panel.getByText("دریافت شهرها ممکن نشد.",{exact:true}).waitFor();
   assert.equal(await field("city").isVisible(),false);
   cityMode="uppercaseDuplicate";await button("دریافت دوبارهٔ شهرها").click();
   await panel.getByText("دریافت شهرها ممکن نشد.",{exact:true}).waitFor();
   assert.equal(await field("city").locator("option").count(),0);
   cityMode="literal";await button("دریافت دوبارهٔ شهرها").click();await field("city").waitFor();
   assert.equal(await field("city").locator("option").nth(1).textContent(),"<img src='/not-requested' onerror='alert(1)'>");
   assert.equal(await panel.locator("img").count(),0);
   cityMode="ok";await shut();await opened();
   postMode="hold";const firstSecret="Synthetic-Only-Fixture-A";
   await complete(firstSecret);await button("ثبت و صدور حساب اولیه").click();
   await until(()=>holds.some(h=>h.type==="post"),"old registration request not held");
   assert.equal(posts.length,1);assert.equal(posts[0].latitude,28.91);assert.equal(posts[0].longitude,50.85);
   assert.equal(await field("password").inputValue(),"");assert.equal(await field("retry-password").inputValue(),"");
   await hide();await panel.waitFor({state:"detached"});
   await show();await panel.waitFor();await opened();
   await release("post");await pause(50);
   assert.equal(await panel.getByText("پروندهٔ اولیه ثبت شد؛ در انتظار تکمیل مالک و تأیید مدیر است.",{exact:true}).count(),0);
   assert.equal(await field("name").inputValue(),"");
   assert.equal(await field("password").inputValue(),"");assert.equal(await field("retry-password").inputValue(),"");
   assert.equal(await page.evaluate(()=>localStorage.length+sessionStorage.length),0);
   // A new provisional account request is independent of the prior revoked session.
   postMode="ok";await complete("Synthetic-Only-Fixture-B");await button("ثبت و صدور حساب اولیه").click();
   await panel.getByText("پروندهٔ اولیه ثبت شد؛ در انتظار تکمیل مالک و تأیید مدیر است.",{exact:true}).waitFor();
   assert.equal(posts.length,2);assert.notEqual(posts[0].requestId,posts[1].requestId);
   assert.equal(await field("password").inputValue(),"");
   assert.equal(await field("retry-password").inputValue(),"");
   assert.deepEqual(errors,[]);
   console.log("PASS",width,"Step05 actual auto-mount gate/role isolation, delayed city/post after sign-out, city cap/empty/duplicate/literal names, Persian coordinates, new request ID, secret disposal (synthetic only)");
   await page.close();
 }}finally{await browser.close();}
})().catch(err=>{console.error(err.stack);process.exitCode=1;});

