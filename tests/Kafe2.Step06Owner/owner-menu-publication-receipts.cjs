"use strict";
// Synthetic Step 06 browser fixture; no real authentication, SQL, or publication.
const assert=require("node:assert/strict"),path=require("node:path");
const { chromium }=require("playwright-core");
const root=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot");
const origin="https://localhost", branch="11111111-1111-4111-8111-111111111111";
const item="22222222-2222-4222-8222-222222222222", other="33333333-3333-4333-8333-333333333333";
const endpoint="/ui13/organization/owner/branches/"+branch+"/menu-publication";
const title="<img src=x onerror=alert(1)> قهوه";
(async()=>{
 const browser=await chromium.launch(process.env.CHROMIUM_PATH
  ? {executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]}
  : {channel:"chrome",headless:true});
 try {
 for(const width of [390,1366]){
  const page=await browser.newPage({viewport:{width,height:800},serviceWorkers:"block"});
  page.setDefaultTimeout(5000);
  const errors=[],calls=[],posts=[];
  let getCount=0,active=false,release,notify;
  const gate=new Promise(resolve=>{release=resolve;});
  const dispatched=new Promise(resolve=>{notify=resolve;});
  page.on("pageerror",err=>errors.push(err.message));
  await page.route("**/*",async route=>{
   const request=route.request(),u=new URL(request.url()),p=u.pathname;
   if(u.origin!==origin){errors.push("unexpected origin");return route.abort();}
   if(request.method()==="GET"){
    if(p==="/fixture")return route.fulfill({contentType:"text/html; charset=utf-8",
     body:'<!doctype html><html dir="rtl" lang="fa"><meta charset="utf-8"><body><p id="info"></p></body></html>'});
    if(p==="/ui13-owner-operations.js")return route.fulfill({path:path.join(root,p.slice(1)),contentType:"text/javascript"});
    if(p===endpoint){
     calls.push(["GET",p]);getCount++;
     if(getCount===1)return route.fulfill({status:503});
     return route.fulfill({json:{isPublic:true,truncated:false,items:[
       {id:item,name:title,isActive:active},{id:other,name:"چای",isActive:false}]}});
    }
   } else if(request.method()==="POST"&&p===endpoint+"/"+item){
    calls.push(["POST",p]);posts.push(request.postDataJSON());
    if(posts.length===1){notify();await gate;active=true;
     // A committed write with a contradictory acknowledgement must not silently
     // toggle client state, nor be retried automatically.
     return route.fulfill({json:{active:false}});
    }
    if(posts.length===2){active=false;return route.fulfill({json:{active:false}});}
    if(posts.length===3)return route.fulfill({status:403});
   }
   errors.push("unexpected "+request.method()+" "+p);return route.fulfill({status:403});
  });
  try {
   await page.goto(origin+"/fixture");
   await page.evaluate(async id=>{
    const mod=await import("/ui13-owner-operations.js");
    mod.mount(document.querySelector("#info"),id,(url,body)=>fetch("/ui13/organization/owner"+url,{
     method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify(body)}));
   },branch);
   await page.getByText("مدیریت انتشار منو",{exact:true}).click();
   await page.getByRole("status").filter({hasText:"دریافت منو ممکن نیست."}).waitFor();
   const refresh=page.getByRole("button",{name:"بازخوانی منو",exact:true});
   const publish=page.getByRole("button",{name:"انتشار "+title,exact:true});
   const stop=page.getByRole("button",{name:"توقف انتشار "+title,exact:true});
   await refresh.click();await publish.waitFor();
   assert.equal(getCount,2);assert.equal(await page.locator("img").count(),0);
   // Direct native clicks permit us to test the JS guard even where aria-disabled
   // instructs Playwright not to dispatch a second user-level click.
   await publish.evaluate(el=>{el.click();el.click();});
   await page.waitForFunction(()=>document.querySelector('[aria-disabled="true"]'));
   // route callback may not be dispatched until after the synchronous click stack.
   let timer;
   try{await Promise.race([dispatched,new Promise((_,reject)=>{timer=setTimeout(()=>reject(Error("publication dispatch timed out")),5000);})]);}
   finally{clearTimeout(timer);}
   assert.equal(posts.length,1);assert.equal(await publish.getAttribute("aria-disabled"),"true");
   assert(await refresh.isDisabled());
   await page.getByRole("button",{name:"انتشار چای",exact:true}).evaluate(el=>el.click());
   release();
   await page.getByRole("status").filter({hasText:"نتیجه مشخص نیست. منو را بازخوانی کنید."}).waitFor();
   assert.equal(posts.length,1);assert(await publish.isVisible());assert.equal(await stop.count(),0);
   assert.equal(getCount,2);
   assert(await refresh.isEnabled());
   await refresh.click();await stop.waitFor();
   assert.equal(getCount,3);assert.equal(await publish.count(),0);
   await stop.click();
   await page.getByRole("status").filter({hasText:"انتشار آیتم متوقف شد."}).waitFor();
   await publish.waitFor();assert.equal(posts.length,2);
   await publish.click();
   await page.getByRole("status").filter({hasText:"درخواست مجاز نیست. صفحه را بازخوانی کنید."}).waitFor();
   assert(await publish.isVisible());assert.equal(await stop.count(),0);
   assert.equal(getCount,3);assert.deepEqual(posts,[{publish:true},{publish:false},{publish:true}]);
   assert.deepEqual(calls,[
    ["GET",endpoint],["GET",endpoint],["POST",endpoint+"/"+item],
    ["GET",endpoint],["POST",endpoint+"/"+item],["POST",endpoint+"/"+item]]);
   assert.deepEqual(errors,[]);
   console.log("PASS Step06 owner publication",width,"503 retry, literal unsafe-looking name, pending duplicate suppression, contradictory receipt, authoritative reload, successful stop, 403");
  }finally{release();await page.close();}
 }
 }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
