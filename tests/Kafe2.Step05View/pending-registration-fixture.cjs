"use strict";
const assert=require("node:assert/strict"),path=require("node:path"),{chromium}=require("playwright-core");
const web=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot"),origin="https://localhost";
const api="/ui13/organization/marketer/registration";
const city="11111111-1111-4111-8111-111111111111",other="22222222-2222-4222-8222-222222222222",branch="33333333-3333-4333-8333-333333333333";
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]});
 try{
 for(const width of [390,1366]){
   const page=await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"}),posts=[],errors=[];
   let cityMode="ok",mapMode="ok",mode=503,cityGets=0;
   page.on("pageerror",e=>errors.push(e.message));
   await page.route("**/*",route=>{
     const r=route.request(),u=new URL(r.url()),p=u.pathname;
     if(u.origin!==origin){errors.push("external");return route.abort();}
     if(p==="/fixture")return route.fulfill({contentType:"text/html; charset=utf-8",body:'<meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><body data-role="marketer" dir="rtl"><section id="account"></section><script src="/ui13-neighborhood-map.js"></script><script type="module">import {mountMarketerRegistration} from "/ui13-marketer-registration.js";window.dispose=mountMarketerRegistration(document.getElementById("account"));</script></body>'});
     if(p==="/ui13-marketer-registration.js"||p==="/ui13-neighborhood-map.js")return route.fulfill({path:path.join(web,p.slice(1)),contentType:"text/javascript"});
     if(p==="/maps/bushehr-streets.json")return mapMode==="ok"?route.fulfill({path:path.join(web,p.slice(1)),contentType:"application/json"}):route.fulfill({status:503});
     if(p===api+"/cities"){
       cityGets++;
       if(cityMode==="denied")return route.fulfill({status:403});
       if(cityMode==="error")return route.fulfill({status:503});
       if(cityMode==="malformed")return route.fulfill({json:{cities:[{id:city,name:"بوشهر"},{id:city,name:"تکراری"}],truncated:false}});
       return route.fulfill({json:{cities:[{id:city,name:"بوشهر"},{id:other,name:"شهر دیگر"}],truncated:false}});
     }
     if(p===api&&r.method()==="POST"){
       posts.push(r.postDataJSON());
       return mode===200?route.fulfill({json:{branchId:branch,state:"pending",replay:true}}):route.fulfill({status:mode});
     }
     errors.push(r.method()+" "+p);return route.abort();
   });
   const click=label=>page.getByRole("button",{name:label,exact:true}).click();
   const field=id=>page.locator("#registration-"+id);
   const open=()=>page.getByText("ثبت اولیهٔ کافه",{exact:true}).click();
   await page.goto(origin+"/fixture");assert.equal(cityGets,0);
   cityMode="error";await open();
   await page.getByText("دریافت شهرها ممکن نشد.",{exact:true}).waitFor();
   cityMode="malformed";await click("دریافت دوبارهٔ شهرها");
   await page.getByText("دریافت شهرها ممکن نشد.",{exact:true}).waitFor();
   cityMode="ok";await click("دریافت دوبارهٔ شهرها");
   await field("city").waitFor();
   assert.equal(await field("city").locator("option").count(),3);
   await field("city").selectOption(other);await click("انتخاب موقعیت روی نقشه");
   await page.getByText("نقشهٔ محلی این شهر در دسترس نیست؛ مختصات را دستی وارد کنید.",{exact:true}).waitFor();
   await field("city").selectOption(city);
   await field("name").fill("کافه آزمون");await field("address").fill("نشانی نمونه");
   await field("latitude").fill("28.91");await field("longitude").fill("50.85");
   await click("انتخاب موقعیت روی نقشه");await page.locator("dialog svg").waitFor();
   await page.locator("dialog svg").focus();await page.keyboard.press("ArrowRight");
   await click("انصراف");assert.equal(await field("longitude").inputValue(),"50.85");
   await click("انتخاب موقعیت روی نقشه");await page.locator("dialog svg").waitFor();
   await page.locator("dialog svg").focus();await page.keyboard.press("ArrowRight");
   await click("تأیید موقعیت");assert.equal(await page.locator("dialog").isVisible(),false);
   const latitude=Number(await field("latitude").inputValue()),longitude=Number(await field("longitude").inputValue());
   assert.equal(latitude,28.971);assert.equal(longitude,50.8373);
   // A map failure offers manual coordinates; cancel must keep earlier choice.
   mapMode="error";await click("انتخاب موقعیت روی نقشه");
   await page.getByText("نقشه در دسترس نیست. مختصات را به درجه وارد کنید و سپس نقطه را تأیید کنید.",{exact:true}).waitFor();
   await click("انصراف");assert.equal(Number(await field("longitude").inputValue()),longitude);
   await click("مرحلهٔ بعد");
   await field("login").fill("owner-demo");await field("password").fill("Synthetic-Password-123");
   await click("بازبینی");assert.equal(posts.length,0);
   await page.getByLabel("اطلاعات و ایجاد پروندهٔ خصوصی را تأیید می‌کنم.").check();
   await click("ثبت و صدور حساب اولیه");
   await page.getByText("ثبت تأیید نشد. برای تلاش دوباره همان درخواست و رمز اولیه را وارد کنید.",{exact:true}).waitFor();
   assert.equal(posts.length,1);assert.equal(await field("password").inputValue(),"");
   assert.equal(await field("retry-password").inputValue(),"");
   assert.equal(await page.getByRole("button",{name:"ویرایش مشخصات"}).isDisabled(),true);
   assert.deepEqual(Object.keys(posts[0]).sort(),["address","cityId","latitude","longitude","name","ownerLogin","ownerPassword","requestId"].sort());
   assert.equal(posts[0].cityId,city);assert.equal(posts[0].latitude,latitude);assert.equal(posts[0].longitude,longitude);
   assert.equal(await page.evaluate(()=>localStorage.length+sessionStorage.length),0);
   mode=200;await field("retry-password").fill("Synthetic-Password-123");await click("ثبت و صدور حساب اولیه");
   await page.getByText("پروندهٔ اولیه ثبت شد؛ در انتظار تکمیل مالک و تأیید مدیر است.",{exact:true}).waitFor();
   assert.equal(posts.length,2);assert.deepEqual(posts[0],posts[1]);assert.equal(await field("retry-password").inputValue(),"");
   // Authorization can be lost after the city directory was loaded.
   await open();await open();await field("city").waitFor();
   await field("city").selectOption(city);
   await field("name").fill("کافه دیگر");await field("address").fill("نشانی دیگر");
   await field("latitude").fill("28.91");await field("longitude").fill("50.85");
   await click("مرحلهٔ بعد");await field("login").fill("owner-second");
   await field("password").fill("Synthetic-Password-456");await click("بازبینی");
   await page.getByLabel("اطلاعات و ایجاد پروندهٔ خصوصی را تأیید می‌کنم.").check();
   mode=403;await click("ثبت و صدور حساب اولیه");
   await page.getByText("نشست یا مجوز ثبت معتبر نیست.",{exact:true}).waitFor();
   assert.equal(await field("name").isVisible(),false);assert.equal(await field("password").inputValue(),"");
   assert.equal(posts.length,3);assert.notEqual(posts[2].requestId,posts[0].requestId);
   await open();cityMode="denied";await open();
   await page.getByText("اجازهٔ ثبت کافه یا نشست معتبر ندارید.",{exact:true}).waitFor();
   assert.equal(await field("name").isVisible(),false);assert.equal(posts.length,3);
   await page.evaluate(async()=>{window.dispose();document.body.dataset.role="manager";const m=await import("/ui13-marketer-registration.js");m.mountMarketerRegistration(document.getElementById("account"));});assert.equal(await page.locator("#marketer-registration").count(),0);
   assert.deepEqual(errors,[]);
   console.log("PASS pending marketer registration",width,"city failure/retry, malformed/denied scope, popup map/cancel/manual fallback, private credential, same request retry, denied write, manager isolation");
   await page.close();
 }
 }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
