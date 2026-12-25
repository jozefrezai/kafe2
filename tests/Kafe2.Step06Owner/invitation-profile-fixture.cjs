"use strict";
const assert=require("node:assert/strict"),path=require("node:path"),{chromium}=require("playwright-core");
const script=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot/ui13-owner-invitation.js"),origin="https://localhost";
const api="/api/discovery/cafe-enrollment",branch="11111111-1111-4111-8111-111111111111",other="22222222-2222-4222-8222-222222222222";
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]});
 try{
 for(const width of [390,1366]){
  const page=await browser.newPage({viewport:{width,height:800},serviceWorkers:"block"}),posts=[],errors=[];
  let active=false,profile={branchId:branch,cafeName:"کافه آزمایشی",ownerName:null,contactPhone:null,description:null,profileEvidence:"fixture-proof-A"};
  let wrongBranch=false,saveError=false;
  page.on("pageerror",e=>errors.push(e.message));
  await page.route("**/*",route=>{
   const req=route.request(),u=new URL(req.url()),p=u.pathname,m=req.method();
   if(u.origin!==origin){errors.push("external");return route.abort();}
   if(p==="/fixture")return route.fulfill({contentType:"text/html; charset=utf-8",body:'<meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><body data-role="owner" dir="rtl"><form id="portal-form"></form><section id="portal-account" hidden></section><script type="module" src="/ui13-owner-invitation.js"></script></body>'});
   if(p==="/ui13-owner-invitation.js")return route.fulfill({path:script,contentType:"text/javascript"});
   if(p===api+"/profile"&&m==="GET")return route.fulfill(active?{json:profile}:{status:401});
   if(m!=="POST"||!p.startsWith(api)){errors.push(m+" "+p);return route.abort();}
   const data=req.postDataJSON();posts.push([p,data]);
   if(p===api+"/signin"){
    if(data.password!=="Synthetic-Owner-Password")return route.fulfill({status:401});
    active=true;return route.fulfill({json:{branchId:wrongBranch?other:branch}});
   }
   if(p===api+"/profile"){
    if(!active)return route.fulfill({status:401});
    if(saveError)return route.fulfill({status:400});
    assert.deepEqual(Object.keys(data).sort(),["contactPhone","description","ownerName","profileEvidence"]);
    if(data.profileEvidence!==profile.profileEvidence)return route.fulfill({status:409});
    const {profileEvidence,...fields}=data;
    profile={...profile,...fields};return route.fulfill({json:{saved:true}});
   }
   if(p===api+"/logout"){active=false;return route.fulfill({status:204});}
   errors.push(p);return route.abort();
  });
  const click=()=>page.getByText("ورود با حساب اولیهٔ معرفی‌شده",{exact:true}).click();
  const login=page.locator("#owner-invite-login"),password=page.locator("#owner-invite-password");
  const sign=page.getByRole("button",{name:"ورود به پروندهٔ اولیه"});
  const enter=async(p)=>{await login.fill("owner-demo");await password.fill(p);await sign.click();};
  await page.goto(origin+"/fixture");
  await click();
  await login.waitFor();assert.equal(posts.length,0);
  await enter("Wrong-Synthetic-Password");
  await page.getByText("نام کاربری یا رمز اولیه معتبر نیست.",{exact:true}).waitFor();
  assert.equal(await password.inputValue(),"");
  wrongBranch=true;await enter("Synthetic-Owner-Password");
  await page.getByText("ورود اولیه تأیید نشد. دوباره تلاش کنید.",{exact:true}).waitFor();
  assert.equal(await page.getByRole("heading",{name:profile.cafeName}).count(),0);
  wrongBranch=false;await enter("Synthetic-Owner-Password");
  await page.getByRole("heading",{name:profile.cafeName}).waitFor();
  assert.equal(await password.inputValue(),"");
  assert(await page.locator("#portal-account").isHidden());
  await page.locator("#owner-invite-name").fill("مالک آزمایشی");
  await page.locator("#owner-invite-phone").fill("09120000000");
  await page.locator("#owner-invite-description").fill("توضیح آزمایشی");
  saveError=true;await page.getByRole("button",{name:"ذخیرهٔ پرونده"}).click();
  await page.getByText("ذخیره تأیید نشد. اطلاعات را بررسی کنید.",{exact:true}).waitFor();
  assert.equal(await page.locator("#owner-invite-name").inputValue(),"مالک آزمایشی");
  saveError=false;await page.getByRole("button",{name:"ذخیرهٔ پرونده"}).click();
  await page.getByText("اطلاعات پرونده ذخیره شد؛ برای انتشار هنوز تأیید لازم است.",{exact:true}).waitFor();
  await page.reload();await click();
  await page.getByRole("heading",{name:profile.cafeName}).waitFor();
  assert.equal(await page.locator("#owner-invite-name").inputValue(),"مالک آزمایشی");
  await page.getByRole("button",{name:"خروج از حساب اولیه"}).click();
  await page.getByText("از حساب اولیه خارج شدید.",{exact:true}).waitFor();
  assert.equal(await page.locator("#owner-invite-name").inputValue(),"");
  await enter("Synthetic-Owner-Password");
  await page.getByRole("heading",{name:profile.cafeName}).waitFor();
  // Actual stale UI contract: proof from A vs changed server session B. The
  // form must not silently read/show B or keep stale A fields after 409.
  profile={branchId:other,cafeName:"کافه دیگر",ownerName:"مالک دیگر",contactPhone:"09120000000",description:"داده دیگر",profileEvidence:"fixture-proof-B"};
  await page.locator("#owner-invite-description").fill("تغییر کهنه");
  await page.getByRole("button",{name:"ذخیرهٔ پرونده"}).click();
  await page.getByText("نشست این پرونده تغییر کرده است. اطلاعات ذخیره نشد؛ دوباره وارد پرونده شوید.",{exact:true}).waitFor();
  assert.equal(profile.description,"داده دیگر");
  assert.equal(await page.locator("#owner-invite-description").inputValue(),"");
  assert.equal(await page.getByRole("heading",{name:profile.cafeName}).count(),0);
  assert.equal(posts.at(-1)[1].profileEvidence,"fixture-proof-A");
  await enter("Synthetic-Owner-Password");
  // Mock sign-in intentionally returns A id but B profile, so reject; restore
  // A on purpose before role change check, preserving prior region.
  await page.getByText("ورود اولیه تأیید نشد. دوباره تلاش کنید.",{exact:true}).waitFor();
  profile={branchId:branch,cafeName:"کافه آزمایشی",ownerName:"مالک آزمایشی",contactPhone:"09120000000",description:"توضیح آزمایشی",profileEvidence:"fixture-proof-C"};
  await enter("Synthetic-Owner-Password");
  await page.getByRole("heading",{name:profile.cafeName}).waitFor();
  await page.evaluate(()=>document.getElementById("portal-account").hidden=false);
  await page.locator("#owner-invitation").waitFor({state:"hidden"});
  assert.equal(await page.locator("#owner-invite-name").inputValue(),"");
  assert.equal(await page.locator("#owner-invite-password").inputValue(),"");
  assert.deepEqual(errors,[]);
  console.log("PASS owner pending invitation",width,"wrong password, mismatched branch, no role session, save error/retry, stale-proof rejection, reload, logout, role change");
  await page.close();
 }
 }finally{await browser.close()}
})().catch(err=>{console.error(err);process.exitCode=1});
