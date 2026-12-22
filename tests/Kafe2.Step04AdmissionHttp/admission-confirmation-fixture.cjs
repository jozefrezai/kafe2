"use strict";
const assert=require("node:assert/strict"),path=require("node:path"),{chromium}=require("playwright-core");
const base=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot"),origin="https://localhost",api="/ui13/organization/manager/admission";
const branch="11111111-1111-4111-8111-111111111111",offer="22222222-2222-4222-8222-222222222222";
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]});
 try{
 for(const width of [390,1366]){
   const page=await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"}),posts=[],errors=[];
   page.setDefaultTimeout(5000);
   let offerMode="bad",branchMode="bad",offerApplied=false,branchApplied=false;
   page.on("pageerror",e=>errors.push(e.message));
   const branchRow=()=>({id:branch,name:"شعبه آزمون",businessReview:branchApplied?1:0,ownerAcceptance:1,mapReview:1,isSuspended:false});
   const offerRow={id:offer,branchName:"شعبه آزمون",discountBasisPoints:1500,quotaPerWindow:8,firstLocalDate:"2026-12-22",
      lastLocalDate:"2026-12-24",startsAtLocal:"10:00:00",endsAtLocal:"12:00:00",branchSuspended:false,branchBusinessReview:1,version:"AAAAAAAAAAA="};
   await page.route("**/*",route=>{
      const r=route.request(),u=new URL(r.url()),p=u.pathname;
      if(u.origin!==origin)return route.abort();
      if(p==="/fixture")return route.fulfill({contentType:"text/html; charset=utf-8",body:'<meta charset="utf-8"><body data-role="manager"><section id="portal-account"></section><script type="module">import {mount} from "/ui13-manager-admission.js";mount(document.getElementById("portal-account"),()=>{});</script></body>'});
      if(p==="/ui13-manager-admission.js")return route.fulfill({path:path.join(base,p.slice(1)),contentType:"text/javascript"});
      if(p===api+"/access"||p===api+"/offers/access")return route.fulfill({status:204});
      if(p===api+"/offers"&&r.method()==="GET")return route.fulfill({json:{offers:offerApplied?[]:[offerRow],truncated:false,minimumDiscountBasisPoints:1000}});
      if(p===api+"/offers/approved"&&r.method()==="GET")return route.fulfill({json:{offers:offerApplied?[offerRow]:[],truncated:false,minimumDiscountBasisPoints:1000}});
      if(p===api&&r.method()==="GET")return route.fulfill({json:{branches:[branchRow()],truncated:false}});
      if(p===api+"/"+branch&&r.method()==="GET")return route.fulfill({json:branchRow()});
      if(p===api+"/offers/"+offer+"/approve"&&r.method()==="POST"){
         posts.push([p,r.postDataJSON()]);
         if(offerMode==="bad")return route.fulfill({json:{status:"rejected"}});
         offerApplied=true;return route.fulfill({json:{status:"approved"}});
      }
      if(p===api+"/"+branch+"/decision"&&r.method()==="POST"){
         posts.push([p,r.postDataJSON()]);
         if(branchMode==="bad")return route.fulfill({json:{status:"unknown"}});
         branchApplied=true;return route.fulfill({json:{status:"changed"}});
      }
      return route.fulfill({status:404});
   });
   const id=x=>page.locator("#"+x);
   await page.goto(origin+"/fixture");
   await id("manager-offer-queue-open").click();
   const form=page.locator(".manager-offer-approve-form");
   await form.locator("input").check();await form.locator("button").click();
   const offerStatus=id("manager-offer-queue-panel").getByRole("status");
   await offerStatus.getByText(/نتیجه قطعی نیست|پیشنهاد تأیید شد/).waitFor();
   assert.match(await offerStatus.textContent(),/نتیجه قطعی نیست/,"wrong offer response must not announce approval");
   assert(await form.locator("button").isDisabled());
   await id("manager-offer-queue-refresh").click();
   offerMode="ok";await form.locator("input").check();await form.locator("button").click();
   await offerStatus.getByText(/پیشنهاد تأیید شد/).waitFor();
   assert.equal(await form.count(),0);assert.equal(posts.length,2);
   await id("manager-admission-open").click();
   await page.getByRole("button",{name:/شعبه آزمون · در انتظار بررسی/}).click();
   await id("manager-admission-action").selectOption("approve");await id("manager-admission-reason").selectOption("requirements-verified");
   await id("manager-admission-confirm").check();await id("manager-admission-submit").click();
   await id("manager-admission-panel").getByText(/پاسخ قطعی دریافت نشد|تصمیم ثبت شد/).waitFor();
   assert.match(await id("manager-admission-panel").innerText(),/پاسخ قطعی دریافت نشد/,"unknown branch response must not announce approval");
   assert(await id("manager-admission-submit").isDisabled());
   await id("manager-admission-refresh").click();
   await id("manager-admission-action").waitFor();
   branchMode="ok";await id("manager-admission-action").selectOption("approve");
   await id("manager-admission-reason").selectOption("requirements-verified");await id("manager-admission-confirm").check();await id("manager-admission-submit").click();
   await id("manager-admission-panel").getByText("تصمیم ثبت شد.",{exact:true}).waitFor();
   assert.equal(posts.length,4);assert.deepEqual(errors,[]);
   console.log("PASS admission",width,"wrong offer 200, unknown branch decision 200, explicit refresh and valid approval");
   await page.close();
 }
 }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
