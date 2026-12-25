"use strict";
const assert=require("node:assert/strict"),path=require("node:path"),fs=require("node:fs");
const {chromium}=require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const origin="https://localhost",root=path.resolve("src/Kafe2.Web/wwwroot"),base="/ui13/organization/manager";
(async()=>{
 const browser=await chromium.launch(process.env.CHROMIUM_PATH?
    {executablePath:process.env.CHROMIUM_PATH,headless:true}:{channel:"chrome",headless:true});
 try {
  for(const width of [390,1366]){
   const page=await browser.newPage({viewport:{width,height:844},serviceWorkers:"block"}),posts=[],errors=[];
   page.setDefaultTimeout(5000);
   page.on("pageerror",error=>errors.push(error.message));
   let data={revision:0,minimumPercent:10},denied=false;
   await page.route("**/*",route=>{
    const req=route.request(),u=new URL(req.url()),p=u.pathname;
    if(u.origin!==origin)return route.abort();
    const status=status=>route.fulfill({status}),json=json=>route.fulfill({json});
    if(p==="/admin/login")return route.fulfill({contentType:"text/html; charset=utf-8",
      body:fs.readFileSync(path.join(root,"ui13-organization.html"),"utf8").replaceAll("{{role}}","مدیر").replaceAll("{{roleKey}}","manager")});
    if(/^\/(?:[a-z0-9-]+\.(?:js|css|svg)|fonts\/[\w.-]+\.woff2)$/.test(p)){
     const file=path.join(root,p.slice(1));return fs.existsSync(file)?route.fulfill({path:file}):status(404);
    }
    if(p===base+"/sessions")return json({sessions:[{isCurrent:true,issuedUtc:"2026-01-01",expiresUtc:"2027-01-01"}],lastSuccessfulLoginUtc:"2026-01-01"});
    if(p===base+"/alternate-roles")return json([]);
    if(p===base+"/offer-floor"){
     if(denied)return status(403);
     if(req.method()==="GET")return json(data);
     const proof=req.postDataJSON();posts.push(proof);
     if(posts.length===1)return status(503);
     if(posts.length===3){data={revision:2,minimumPercent:15};return status(409);}
     if(posts.length===5){denied=true;return status(403);}
     data={revision:data.revision+1,minimumPercent:proof.minimumPercent};
     return json({...data,status:"appended"});
    }
    return status(403);
   });
   await page.goto(origin+"/admin/login");
   const by=s=>page.locator("#manager-offer-floor-"+s);
   await by("open").click();
   await page.waitForFunction(()=>document.querySelector("#manager-offer-floor-percent")?.value==="10");
   async function write(percent,msg){
    await by("percent").fill(String(percent));await by("save").click();await page.getByText(msg,{exact:true}).waitFor();
   }
   await write(12.75,"ثبت تأیید نشد؛ می‌توانید با همان مقدار دوباره تلاش کنید.");
   assert.equal(await by("percent").inputValue(),"12.75");
   await by("save").click();
   await page.getByText("کف تخفیف ثبت شد.",{exact:true}).waitFor();
   assert.deepEqual(posts[0],posts[1]);assert.equal(posts[1].expectedRevision,0);
   await write(13,"مقدار تغییر کرده است؛ مقدار فعلی را دوباره دریافت کنید.");
   assert.ok(await by("save").isDisabled());
   await by("refresh").click();
   await page.waitForFunction(()=>document.querySelector("#manager-offer-floor-percent")?.value==="15");
   await write(17.5,"کف تخفیف ثبت شد.");
   assert.equal(posts[3].expectedRevision,2);assert.notEqual(posts[3].requestId,posts[2].requestId);
   await by("percent").fill("18");await by("save").click();
   await by("open").waitFor({state:"detached"});
   assert.equal(await by("percent").count(),0);assert.equal(posts.length,5);assert.deepEqual(errors,[]);
   console.log("PASS",width,"manager floor retry reuses request, stale reload, scope loss clears");
   await page.close();
  }
 }finally{await browser.close();}
})().catch(err=>{console.error(err.stack);process.exitCode=1;});
