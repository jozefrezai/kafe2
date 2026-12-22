"use strict";
const assert=require("node:assert/strict"),path=require("node:path"),{chromium}=require("playwright-core");
const script=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot/ui13-commission-policy-editor.js"),origin="https://localhost";
const branch="11111111-1111-4111-8111-111111111111",schedule="22222222-2222-4222-8222-222222222222";
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]});
 try{
 for(const [width,role] of [[390,"manager"],[1366,"marketer"]]){
   const page=await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"}),posts=[],errors=[];
   const api="/ui13/organization/"+role+"/commission-policy";
   let mode=503,currentBands=null,currentRevision=0;
   page.on("pageerror",e=>errors.push(e.message));
   await page.route("**/*",route=>{
     const r=route.request(),u=new URL(r.url()),p=u.pathname;
     if(u.origin!==origin){errors.push("external");return route.abort();}
     if(p==="/fixture")return route.fulfill({contentType:"text/html; charset=utf-8",body:'<meta charset="utf-8"><body data-role="'+role+'" dir="rtl"><section id="account"></section><script type="module">import {mountCommissionPolicyEditor} from "/ui13-commission-policy-editor.js";window.dispose=mountCommissionPolicyEditor(document.getElementById("account"),document.body.dataset.role)</script></body>'});
     if(p==="/ui13-commission-policy-editor.js")return route.fulfill({path:script,contentType:"text/javascript"});
     if(p===api+"/branches")return route.fulfill({json:{branches:[{id:branch,name:"کافه آزمون"}],truncated:false}});
     if(p===api+"/"+branch&&r.method()==="GET")return route.fulfill({json:currentBands?{state:"configured",editable:true,revision:currentRevision,bands:currentBands}:{state:"unconfigured",editable:true,revision:0,bands:[]}});
     if(p===api+"/"+branch&&r.method()==="POST"){
       const d=r.postDataJSON();posts.push(d);
       if(mode===503||mode===403)return route.fulfill({status:mode});
       if(mode===409)return route.fulfill({status:409});
       if(mode===201)return route.fulfill({json:{scheduleId:schedule,revision:d.expectedRevision,replay:false}});
       currentBands=d.bands;currentRevision=d.expectedRevision+1;
       return route.fulfill({json:{scheduleId:schedule,revision:currentRevision,replay:false}});
     }
     errors.push(r.method()+" "+p);return route.abort();
   });
   const click=label=>page.getByRole("button",{name:label,exact:true}).click();
   const field=x=>page.locator("#commission-policy-"+x);
   const send=()=>click("ذخیرهٔ پلکان جدید");
   const confirm=()=>page.getByLabel("تغییر نرخ برای خریدهای جدید همین شعبه را تأیید می‌کنم.").check();
   await page.goto(origin+"/fixture");await page.getByText("ویرایش پلکان پورسانت",{exact:true}).click();
   await field("branch").selectOption(branch);await field("rate-0").waitFor();
   assert.equal(await field("rate-0").inputValue(),""); // no arbitrary default rate
   await click("افزودن پله");
   await field("upper-0").fill("۵۰۰٬۰۰۰");await field("rate-0").fill("۱۰");
   await field("rate-1").fill("۸٫۵");await confirm();await send();
   await page.getByText(/نتیجه تأیید نشد/).waitFor();
   assert.deepEqual(posts[0].bands,[{fromRial:"0",throughRial:"5000000",basisPoints:1000},{fromRial:"5000001",throughRial:null,basisPoints:850}]);
   assert.equal(posts[0].expectedRevision,0);
   mode=201;await send();await page.getByText(/نتیجه تأیید نشد/).waitFor();
   assert.deepEqual(posts[1],posts[0]); // stale response cannot confirm write
   mode=200;await send();await page.getByText(/نسخهٔ جدید ثبت شد/).waitFor();
   assert.deepEqual(posts[2],posts[0]);assert.equal(await field("upper-0").inputValue(),"500000");
   assert.equal(await field("rate-1").inputValue(),"8.5");
   await field("rate-1").fill("101");await confirm();await send();await page.getByText(/سقف‌های پیوسته و درصدهای معتبر/).waitFor();
   assert.equal(posts.length,3);
   await field("rate-1").fill("7");await confirm();mode=409;await send();
   await page.getByText(/پلکان تغییر کرده است/).waitFor();assert.equal(await field("rate-1").inputValue(),"8.5");
   await field("rate-1").fill("7");await confirm();mode=403;await send();
   await page.getByText(/مجوز یا نشست تنظیم پورسانت معتبر نیست/).waitFor();
   assert.equal(await field("rate-1").count(),0);
   assert.deepEqual(errors,[]);
   console.log("PASS commission editor",width,role,"exact toman/rial, no default rate, invalid band, same ID retry, stale 200, 409 refresh, 403 clear");
   await page.close();
 }
 }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
