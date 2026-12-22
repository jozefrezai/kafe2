"use strict";
const assert=require("node:assert/strict"),path=require("node:path"),fs=require("node:fs"),{chromium}=require("playwright-core");
const base=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot"),origin="https://localhost",api="/ui13/organization/manager/marketer-assignments";
const branch="11111111-1111-4111-8111-111111111111",other="22222222-2222-4222-8222-222222222222";
const html=fs.readFileSync(path.join(base,"ui13-organization.html"),"utf8");
const nav=html.match(/<nav id="manager-assignments-nav"[\s\S]*?<\/nav>/)[0];
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]});
 try{
 for(const width of [390,1366]){
   const page=await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"}),posts=[],errors=[];
   page.setDefaultTimeout(4000);let mode="503",duplicate=false,updated=false;
   page.on("pageerror",e=>errors.push(e.message));
   await page.route("**/*",route=>{
      const r=route.request(),u=new URL(r.url()),p=u.pathname;
      if(u.origin!==origin){errors.push("external");return route.abort();}
      if(p==="/fixture")return route.fulfill({contentType:"text/html; charset=utf-8",body:'<meta charset="utf-8"><body data-role="manager"><section id="portal-account">'+nav+'</section><script src="/ui13-manager-marketer-assignments.js"></script><script>window.KafeManagerAssignments.refresh()</script></body>'});
      if(p==="/ui13-manager-marketer-assignments.js")return route.fulfill({path:path.join(base,p.slice(1)),contentType:"text/javascript"});
      if(p===api&&r.method()==="GET"){
         if(u.searchParams.has("access"))return route.fulfill({status:204});
         const first={id:branch,name:"شعبه اول",draft:updated?1:0,commission:0};
         return route.fulfill({json:{branches:[first,{id:duplicate?branch:other,name:"شعبه دوم",draft:0,commission:1}],truncated:false}});
      }
      if(p===api+"/delegation"&&r.method()==="POST"){
         posts.push(r.postDataJSON());
         if(mode==="503")return route.fulfill({status:503});
         if(mode==="malformed")return route.fulfill({json:{replay:"yes"}});
         if(mode==="ok"){updated=true;return route.fulfill({json:{replay:true}});}
         return route.fulfill({status:403});
      }
      errors.push(r.method()+" "+p);return route.abort();
   });
   const id=x=>page.locator("#"+x),d=x=>id("manager-delegation-"+x);
   const submit=d("form").locator("button[type=submit]");
   await page.goto(origin+"/fixture");await id("manager-assignments-toggle").click();
   await d("branch").selectOption(branch);await d("user").fill("synthetic-marketer");
   await d("permission").selectOption("Offers.Draft");await d("action").selectOption("grant");
   await d("confirm").check();await d("user").fill("synthetic-marketer-2");
   assert.equal(await d("confirm").isChecked(),false);await d("confirm").check();
   await submit.click();await d("status").getByText(/نتیجه دریافت نشد/).waitFor();
   assert.equal(posts.length,1);
   mode="malformed";await submit.click();
   await d("status").getByText(/نتیجه دریافت نشد|درخواست ثبت شد/).waitFor();
   assert.match(await d("status").textContent(),/نتیجه دریافت نشد/,"malformed 200 cannot establish that grant was saved");
   assert.deepEqual(posts[0],posts[1]);
   mode="ok";await submit.click();await d("status").getByText(/درخواست ثبت شد/).waitFor();
   assert.deepEqual(posts[0],posts[2]);assert.match(await id("manager-assignments-list").innerText(),/شعبه اول/);
   await d("branch").selectOption(branch);await d("user").fill("synthetic-other");
   await d("permission").selectOption("Commission.Configure");await d("action").selectOption("grant");await d("confirm").check();
   mode="403";await submit.click();await id("manager-assignments-nav").waitFor({state:"hidden"});
   assert.equal(await d("user").inputValue(),"");assert.equal(await id("manager-assignments-list").textContent(),"");assert.equal(posts.length,4);
   await page.evaluate(()=>window.KafeManagerAssignments.refresh());
   duplicate=true;await id("manager-assignments-toggle").click();
   await id("manager-assignments-status").getByText(/دریافت واگذاری‌ها ممکن نشد|مجوزهای فعلی/).waitFor();
   assert.match(await id("manager-assignments-status").textContent(),/دریافت واگذاری‌ها ممکن نشد/);
   assert(await d("form").isHidden());assert.equal(await id("manager-assignments-list").textContent(),"");
   assert.deepEqual(errors,[]);
   console.log("PASS delegation",width,"explicit confirmation, 503 and malformed 200 retry same ID, valid replay, 403 clears, duplicate branch rejected");
   await page.close();
 }
 }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
