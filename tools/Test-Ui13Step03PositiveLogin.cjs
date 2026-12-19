"use strict";
const assert=require("node:assert/strict"),fs=require("node:fs"),crypto=require("node:crypto");
const {chromium}=require(process.env.KAFE2_PLAYWRIGHT_CORE);
function code(secret,stepsBack=0){
 const bytes=Buffer.alloc(8);bytes.writeBigUInt64BE(BigInt(Math.floor(Date.now()/30000)-stepsBack));
 const hash=crypto.createHmac("sha1",Buffer.from(secret,"base64")).update(bytes).digest();
 return String((hash.readUInt32BE(hash.at(-1)&15)&0x7fffffff)%1000000).padStart(6,"0");
}
const origin="https://127.0.0.1:"+process.env.UI13_PORT;
let test="launch";
(async()=>{
 const accounts=JSON.parse(fs.readFileSync(0,"utf8"));
 const browser=await chromium.launch({channel:"chrome",headless:true,
   args:["--ignore-certificate-errors-spki-list="+process.env.UI13_PIN]});
 try{

  if(process.env.UI13_VISUAL_ONLY==="1"){
   for(const role of ["","admin","marketer","owner"]) for(const viewport of [{width:360,height:800},{width:1366,height:900}]){
    const c=await browser.newContext({viewport,serviceWorkers:"block"});
    await c.route("**/*",route=>new URL(route.request().url()).origin===origin?route.continue():route.abort());
    try{
     const p=await c.newPage();p.setDefaultTimeout(7500);
     test="visual "+(role||"customer")+" "+viewport.width;
     assert.equal((await p.goto(origin+(role?"/"+role:"")+"/login")).status(),200);
     const form=p.locator(role?"#portal-form":"#portal-customer-phone");
     await form.waitFor();
     const checks=await p.evaluate(()=>{
      const logo=document.querySelector(".role-story img"),story=document.querySelector(".role-story h2"),
            box=document.querySelector(".role-signin"),auth=document.querySelector(".role-auth");
      return {rtl:document.documentElement.dir,noOverflow:document.documentElement.scrollWidth<=innerWidth,
       labelCount:[...auth.querySelectorAll("form input:not([type=hidden])")].filter(x=>x.labels.length===0).length,
       slogan:!!story?.textContent.trim(),logo:logo?.complete&&logo.naturalWidth>0,
       columns:getComputedStyle(box).gridTemplateColumns.split(" ").length};
     });
     assert.deepEqual(checks,{rtl:"rtl",noOverflow:true,labelCount:0,slogan:true,logo:true,columns:viewport.width===360?1:2});
     if(role){
      const reveal=p.locator("#portal-reveal"),pw=p.locator("#portal-password");
      await reveal.focus();
      await p.keyboard.press("Space");
      assert.equal(await pw.getAttribute("type"),"text");assert.equal(await reveal.getAttribute("aria-pressed"),"true");
      await p.keyboard.press("Space");
      assert.equal(await pw.getAttribute("type"),"password");assert.equal(await reveal.getAttribute("aria-pressed"),"false");
      await p.locator("#portal-recovery summary").focus();
      await p.keyboard.press("Enter");
      assert.equal(await p.locator("#recovery-login").isVisible(),true);
     }else{
      const mobile=p.locator("#customer-mobile");
      assert.equal(await mobile.getAttribute("autocomplete"),"tel");
      assert.equal(await p.locator("#customer-mobile-help").isVisible(),true);
     }
     console.log("PASS visual: "+(role||"customer")+" "+viewport.width+" RTL, layout, labels, logo, keyboard");
    }finally{await c.close();}
   }
   return;
  }
  if(process.env.UI13_SWITCH_ONLY==="1"){
   const ctx=await browser.newContext({serviceWorkers:"block"});
   await ctx.route("**/*",route=>new URL(route.request().url()).origin===origin?route.continue():route.abort());
   const page=await ctx.newPage();page.setDefaultTimeout(7500);
   const get=(path)=>page.evaluate(async u=>(await fetch(u,{cache:"no-store"})).status,path);
   const logIn=async(previous=false)=>{
     await page.locator("#portal-login").fill(accounts.Login);
     await page.locator("#portal-password").fill(accounts.Password);
     await page.locator("#portal-code").fill(code(accounts.Secret,previous?1:0));
     await page.locator("#portal-submit").click();
     await page.locator("#portal-account:not([hidden])").waitFor();
   };
   test="role switch: management sign-in";
   await page.goto(origin+"/admin/login");
   const boundary=30000-Date.now()%30000;
   if(boundary<1500)await new Promise(r=>setTimeout(r,boundary+75));
   await logIn(true);
   const links=page.locator("#portal-role-links a");
   assert.equal(await get("/ui13/organization/marketer/sessions"),401);
   assert.equal(await get("/ui13/organization/owner/alternate-roles"),401);
   const toMarketer=links.filter({hasText:"بازاریاب"});
   await toMarketer.waitFor();
   assert.equal(await links.count(),1);
   await toMarketer.click();
   test="role switch: no inherited privilege";
   await page.waitForURL(origin+"/marketer/login");
   assert.equal(await get("/ui13/organization/marketer/sessions"),401);
   assert.equal(await page.locator("#portal-form").isVisible(),true);
   await logIn();
   await page.locator('#portal-role-links a[href="/admin/login"]').waitFor();
   assert.equal(await page.locator('#portal-role-links a[href="/owner/login"]').count(),0);
   assert.equal(await get("/ui13/organization/owner/sessions"),401);
   console.log("PASS role switch: only authorized destination, no inherited session, password + distinct MFA, owner denied");
   await ctx.close();return;
  }
  if(process.env.UI13_RECOVERY_ONLY!=="1") for(const [i,a] of accounts.entries()){
   test=a.Path+"/form";
   const ctx=await browser.newContext({viewport:i===1?{width:390,height:844}:{width:1366,height:900},serviceWorkers:"block"});
   await ctx.route("**/*",route=>new URL(route.request().url()).origin===origin?route.continue():route.abort());
   const page=await ctx.newPage();page.setDefaultTimeout(7500);
   const area=["manager","marketer","owner"][i];
   const different=["marketer","owner","manager"][i];
   const path="/ui13/organization/"+area;
   assert.equal((await page.goto(origin+"/"+a.Path+"/login")).status(),200);
   test=a.Path+"/guest isolation";
   assert.equal(await page.locator("#portal-account").isVisible(),false);
   assert.equal(await page.evaluate(async p=>(await fetch(p)).status,path+"/sessions"),401);
   if(area==="owner") assert.equal(await page.evaluate(async ()=>(await fetch("/ui13/organization/owner/branches")).status),401);
   test=a.Path+"/incorrect credential";
   await page.locator("#portal-login").fill(a.Login);
   await page.locator("#portal-password").fill(a.Password+"x");
   await page.locator("#portal-reveal").press("Space");
   assert.equal(await page.locator("#portal-password").getAttribute("type"),"text");
   await page.locator("#portal-code").fill(code(a.Secret));
   const denied=page.waitForResponse(r=>r.url()===origin+path+"/signin" && r.request().method()==="POST");
   await page.locator("#portal-submit").click();
   assert.equal((await denied).status(),401);
   await page.locator("#portal-submit:not([disabled])").waitFor();
   assert.equal(await page.locator("#portal-password").inputValue(),"");
   assert.equal(await page.locator("#portal-code").inputValue(),"");
   assert.equal((await ctx.cookies(origin)).some(x=>x.name.startsWith("__Host-kafe2-ui13-")),false);
   await page.locator("#portal-login").fill(a.Login);
   await page.locator("#portal-password").fill(a.Password);
   await page.locator('[name="rememberBrowser"]').setChecked(i!==1);
   // Avoid the last 1.5 seconds of the window before submitting the previous valid step.
   const remaining=30000-Date.now()%30000;
   if(remaining<1500)await new Promise(resolve=>setTimeout(resolve,remaining+50));
   const firstCode=code(a.Secret,1);
   await page.locator("#portal-code").fill(firstCode);
   const response=page.waitForResponse(r=>r.url()===origin+path+"/signin" && r.request().method()==="POST");
   await page.locator("#portal-submit").click();
   test=a.Path+"/sign-in HTTP"; assert.equal((await response).status(),204);
   await page.locator("#portal-account").waitFor();
   test=a.Path+"/signed-in UI"; assert.equal(await page.locator("#portal-form").isVisible(),false);
   test=a.Path+"/cookie attributes"; const cookie=(await ctx.cookies(origin)).find(x=>x.name==="__Host-kafe2-ui13-"+area);
   assert.ok(cookie?.secure && cookie.httpOnly && cookie.sameSite==="Strict");
   assert.equal(cookie.expires>0,i!==1);
   test=a.Path+"/refresh"; await page.reload();
   await page.locator("#portal-account").waitFor();
   test=a.Path+"/other-role denial"; const other=await page.evaluate(async p=>(await fetch(p)).status,"/ui13/organization/"+different+"/sessions");
   assert.equal(other,401);
   test=a.Path+"/branch isolation";
   const branches="/ui13/organization/owner/branches";
   const branchGet=(url)=>page.evaluate(async u=>{
     const response=await fetch(u,{cache:"no-store"});return [response.status,await response.text()];
   },url);
   if(area==="owner"){
     await page.getByRole("button",{name:"Port Cafe",exact:true}).click();
     await page.waitForFunction(()=>document.querySelector("#portal-branch-info").textContent==="Port Cafe · هنوز منتشر نشده");
     assert.equal(await page.locator("#portal-branch-links button").count(),1);
     const foreign=await branchGet(branches+"/"+process.env.UI13_BRANCH_FOREIGN);
     const unknown=await branchGet(branches+"/"+crypto.randomUUID());
     assert.deepEqual(foreign,unknown);
     assert.deepEqual(foreign,[404,""]);
     console.log("PASS owner branch scope: known own branch shown from menu, same-city unrelated and nonexistent branches return the same empty 404");
   }else{
     assert.deepEqual(await branchGet(branches),[401,""]);
   }
   test=a.Path+"/second browser isolation";
   const otherCtx=await browser.newContext({serviceWorkers:"block"});
   await otherCtx.route("**/*",route=>new URL(route.request().url()).origin===origin?route.continue():route.abort());
   const device=await otherCtx.newPage();device.setDefaultTimeout(7500);
   try {
    await device.goto(origin+"/"+a.Path+"/login");
    const status=(p,url)=>p.evaluate(async path=>(await fetch(path,{cache:"no-store"})).status,url);
    assert.equal(await status(device,path+"/sessions"),401);
    const signIn=async (value)=>{
     await device.locator("#portal-login").fill(a.Login);
     await device.locator("#portal-password").fill(a.Password);
     await device.locator("#portal-code").fill(value);
     const result=device.waitForResponse(r=>r.url()===origin+path+"/signin" && r.request().method()==="POST");
     await device.locator("#portal-submit").click();
     const status=(await result).status();
     await device.locator("#portal-submit:not([disabled])").waitFor({state:"attached"});
     return status;
    };
    test=a.Path+"/authenticator replay rejected";
    assert.equal(await signIn(firstCode),401);
    assert.equal(await status(device,path+"/sessions"),401);
    test=a.Path+"/second authorized session";
    const nextCode=code(a.Secret);
    assert.notEqual(nextCode,firstCode);
    assert.equal(await signIn(nextCode),204);
    await device.locator("#portal-account").waitFor();
    assert.equal(await device.locator("#portal-sessions li").count(),2);
    const latest=await device.locator("#portal-last-login").getAttribute("datetime");
    assert.ok(Number.isFinite(Date.parse(latest)));
    await page.reload();
    await page.waitForFunction(value=>document.querySelector("#portal-last-login").dateTime===value,latest);
    assert.equal(await status(page,path+"/sessions"),200);
    test=a.Path+"/revoke other device from UI";
    await device.locator("#portal-revoke").click();
    await device.waitForFunction(()=>document.querySelectorAll("#portal-sessions li").length===1);
    assert.equal(await status(device,path+"/sessions"),200);
    assert.equal(await device.locator("#portal-last-login").getAttribute("datetime"),latest);
    assert.equal(await status(page,path+"/sessions"),401);
    await page.reload();
    await page.locator("#portal-form").waitFor();
    test=a.Path+"/logout from surviving device";
    await device.locator("#portal-logout").click();
    await device.locator("#portal-form").waitFor();
    assert.equal(await status(device,path+"/sessions"),401);
    assert.equal((await otherCtx.cookies(origin)).some(x=>x.name==="__Host-kafe2-ui13-"+area),false);
   }finally{await otherCtx.close();}
   await page.locator("#portal-form").waitFor();
   test=a.Path+"/refresh"; await page.reload();
   await page.locator("#portal-form").waitFor();
   assert.equal((await page.evaluate(async p=>(await fetch(p)).status,path+"/sessions")),401);
   assert.equal((await ctx.cookies(origin)).some(x=>x.name==="__Host-kafe2-ui13-"+area),false);
   await ctx.close();
   console.log("PASS "+a.Path+": guest isolation, invalid login, MFA, cookie policy, refresh, other role denied, OTP replay denied, second device, revoke others, logout");
  }
  const reauth=[];
  if(process.env.UI13_RECOVERY_ONLY==="1") for(const [i,a] of accounts.entries()){
   const area=["manager","marketer","owner"][i];
   const different=["marketer","owner","manager"][i];
   const path="/ui13/organization/"+area;

   test=a.Path+"/recovery fixture";
   const signedCtx=await browser.newContext({serviceWorkers:"block"}), resetCtx=await browser.newContext({serviceWorkers:"block"});
   for(const c of [signedCtx,resetCtx])await c.route("**/*",route=>new URL(route.request().url()).origin===origin?route.continue():route.abort());
   const signed=await signedCtx.newPage(), reset=await resetCtx.newPage();
   for(const page of [signed,reset]) {page.setDefaultTimeout(7500); await page.goto(origin+"/"+a.Path+"/login");}
   const post=(page,suffix,value)=>page.evaluate(async ([p,body])=>(await fetch(p,{
      method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify(body)
   })).status,[suffix,value]);
   const remains=30000-Date.now()%30000;
   if(remains<1500)await new Promise(resolve=>setTimeout(resolve,remains+50));
   assert.equal(await post(signed,path+"/signin",{login:a.RecoveryLogin,password:a.RecoveryPassword,
     code:code(a.RecoverySecret,1),rememberBrowser:false}),204);
   const payload={login:a.RecoveryLogin,backupCode:a.BackupCode,code:code(a.RecoverySecret),newPassword:a.NewPassword};
   test=a.Path+"/recovery proof negatives";
   assert.equal(await post(reset,"/ui13/organization/"+different+"/recover",payload),401);
   assert.equal(await post(reset,path+"/recover",{...payload,backupCode:crypto.randomBytes(32).toString("hex")}),401);
   assert.equal(await reset.evaluate(async p=>(await fetch(p)).status,path+"/sessions"),401);
   assert.equal(await signed.evaluate(async p=>(await fetch(p)).status,path+"/sessions"),200);

   test=a.Path+"/recovery from visible form";
   await reset.locator("#portal-recovery summary").click();
   await reset.locator("#recovery-login").fill(payload.login);
   await reset.locator("#recovery-backup").fill(payload.backupCode);
   await reset.locator("#recovery-otp").fill(payload.code);
   await reset.locator("#recovery-password").fill(payload.newPassword);
   const response=reset.waitForResponse(r=>r.url()===origin+path+"/recover"&&r.request().method()==="POST");
   await reset.locator("#recovery-submit").click();
   assert.equal((await response).status(),204);
   await reset.waitForFunction(()=>!document.getElementById("portal-recovery").open);
   assert.equal(await reset.locator("#recovery-backup").inputValue(),"");
   assert.equal(await reset.locator("#recovery-password").inputValue(),"");
   assert.equal(await reset.evaluate(async p=>(await fetch(p)).status,path+"/sessions"),401);
   assert.equal(await signed.evaluate(async p=>(await fetch(p)).status,path+"/sessions"),401);
   test=a.Path+"/one-time recovery";
   assert.equal(await post(reset,path+"/recover",payload),401);
   await signedCtx.close();
   reauth.push({a,path,reset,resetCtx,post,consumed:payload.code});
   console.log("PASS recovery "+a.Path+": wrong role and backup rejected, visible form, consumed backup, revoked earlier session, no auto-login");
  }  if(reauth.length){
   // A recovery consumes the authenticator code. Observe the next real code window;
   // never alter machine time or permit replay to make the browser fixture pass.
   if(reauth.some(x=>code(x.a.RecoverySecret)===x.consumed))
     await new Promise(resolve=>setTimeout(resolve,30000-Date.now()%30000+100));
   for(const {a,path,reset,resetCtx,post} of reauth){
    test=a.Path+"/post-recovery old and fresh password";
    const next=code(a.RecoverySecret);
    assert.equal(await post(reset,path+"/signin",{login:a.RecoveryLogin,password:a.RecoveryPassword,
      code:next,rememberBrowser:false}),401);
    await reset.locator("#portal-login").fill(a.RecoveryLogin);
    await reset.locator("#portal-password").fill(a.NewPassword);
    await reset.locator("#portal-code").fill(code(a.RecoverySecret));
    const response=reset.waitForResponse(r=>r.url()===origin+path+"/signin"&&r.request().method()==="POST");
    await reset.locator("#portal-submit").click();
    assert.equal((await response).status(),204);
    await reset.locator("#portal-account").waitFor();
    await reset.locator("#portal-logout").click();
    await reset.locator("#portal-form").waitFor();
    await resetCtx.close();
    console.log("PASS re-login "+a.Path+": old password rejected, new password with fresh OTP accepted, logout");
   }
  }
 }finally{await browser.close();}
})().catch(()=>{console.error("FAIL on "+test+" (credentials redacted)");process.exitCode=1;});
