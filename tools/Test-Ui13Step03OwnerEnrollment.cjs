"use strict";
const assert=require("node:assert/strict"),{randomUUID}=require("node:crypto");
const { chromium }=require(process.env.KAFE2_PLAYWRIGHT_CORE||"playwright-core");
const origin=process.argv[2]??"http://127.0.0.1:5195";
if(!/^http:\/\/127\.0\.0\.1:(519[2-7]|5200)$/.test(origin))throw Error("Dedicated local synthetic fixture required.");
(async()=>{
 const browser=await chromium.launch({channel:"chrome",headless:true});
 const suffix=randomUUID().slice(0,8), name="کافه دریا "+suffix, login="coast"+suffix, password=randomUUID()+"!K2a";
 let step="start";
 try{
  const fresh=async()=>{const c=await browser.newContext({serviceWorkers:"block"});await c.route("**/*",route=>new URL(route.request().url()).origin===origin?route.continue():route.abort());return c.newPage();};
  const m=await fresh();
  await m.goto(origin+"/ops.html",{waitUntil:"domcontentloaded"});
  step="marketer role";
  await m.getByRole("button",{name:"ورود بازاریاب",exact:true}).click({timeout:8000});
  await m.getByRole("button",{name:/^ثبت کافه/}).click({timeout:8000});
  const form=m.locator("#branch-register");await form.waitFor({timeout:8000});
  await form.locator("#branch-name").fill(name);
  await form.locator("#branch-address").fill("بوشهر، مسیر ساحلی");
  await form.locator("#branch-location-manual summary").click();
  await form.locator("#branch-lat").fill("28.971");
  await form.locator("#branch-lon").fill("50.8372");
  await form.locator("#branch-owner-username").fill(login);
  await form.locator("#branch-owner-temporary").fill(password);
  m.on("response",r=>{const p=new URL(r.url()).pathname;if(p.endsWith("/register-branch")||p.endsWith("/cafe-enrollment/issue"))console.log("CHECKPOINT "+p.split("/").pop()+" HTTP "+r.status());});
  step="branch and owner creation";
  await form.locator("button[type=submit]").click();
  const outcome=m.locator("#ops-status");
  try{await outcome.filter({hasText:"پرونده و حساب مالک ثبت شدند"}).waitFor({timeout:6500});}catch(e){const status=(await outcome.innerText()).replaceAll(name,"[synthetic]");if(!status.includes(password)&&!status.includes(login))console.log("FORM_STATUS "+status.slice(0,200));throw e;}
  assert.equal(await form.locator("#branch-owner-temporary").inputValue(),"");
  assert.ok(!(await m.locator("body").innerText()).includes(password));
  const ownerLink=await outcome.getByRole("link").getAttribute("href");
  assert.equal(new URL(ownerLink,origin).origin,origin);
  const o=await fresh();
  await o.goto(new URL(ownerLink,origin).href,{waitUntil:"domcontentloaded"});
  const credentials=o.locator("#enroll-login"),profile=o.locator("#enroll-profile");
  const signIn=async secret=>{
   await credentials.locator("[name=login]").fill(login);
   await credentials.locator("[name=password]").fill(secret);
   await credentials.locator("button[type=submit]").click();
  };
  step="reject wrong password";
  await signIn(password+"wrong");
  await o.locator("#enroll-status").filter({hasText:"ورود انجام نشد"}).waitFor({timeout:8000});
  assert.equal(await profile.isVisible(),false);
  step="correct first sign in";
  await signIn(password);await profile.waitFor({timeout:8000});
  assert.equal(await o.locator("#enroll-cafe").innerText(),name);
  assert.equal(await credentials.isVisible(),false);
  step="save draft and reload";
  await profile.locator("[name=ownerName]").fill("مالک شعبه ساحلی");
  await profile.locator("[name=contactPhone]").fill("09120000000");
  await profile.locator("[name=description]").fill("کافه در مسیر ساحلی");
  await profile.locator("button[type=submit]").click();
  await o.locator("#enroll-status").filter({hasText:"پیش‌نویس خصوصی ذخیره شد"}).waitFor({timeout:8000});
  await o.reload();await profile.waitFor({timeout:8000});
  assert.equal(await profile.locator("[name=description]").inputValue(),"کافه در مسیر ساحلی");
  step="logout revokes profile";
  await o.locator("#enroll-logout").click();await credentials.waitFor({timeout:8000});
  assert.equal((await o.request.get(origin+"/api/discovery/cafe-enrollment/profile")).status(),401);
  console.log("PASS local marketer creation, new owner, wrong password, correct branch, no forced change, draft reload, logout");
 }catch(e){console.error("FAIL "+step+" ("+e.name+")");process.exitCode=1;}
 finally{await browser.close();}
})();
