"use strict";
const assert=require("node:assert/strict"),path=require("node:path"),fs=require("node:fs");
const {chromium}=require("playwright-core");
const root=path.resolve("src/Kafe2.Web/wwwroot"),origin="https://localhost",api="/ui13/organization/manager";
(async()=>{
 const browser=await chromium.launch(process.env.CHROMIUM_PATH?
   {executablePath:process.env.CHROMIUM_PATH,headless:true}:{channel:"chrome",headless:true});
 try{
  console.log("Chromium",browser.version());
  for(const width of [390,1366]){
   const page=await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"});
   page.setDefaultTimeout(7500);
   let signed=false, count=0;
   const errors=[];
   page.on("pageerror",e=>errors.push(e.name));
   await page.route("**/*",route=>{
    const req=route.request(),u=new URL(req.url()),p=u.pathname;
    if(u.origin!==origin)return route.abort();
    const status=status=>route.fulfill({status});
    const json=json=>route.fulfill({json});
    if(p==="/admin/login")return route.fulfill({contentType:"text/html; charset=utf-8",body:fs.readFileSync(path.join(root,"ui13-organization.html"),"utf8").replaceAll("{{role}}","مدیر").replaceAll("{{roleKey}}","manager")});
    if(/^\/(?:ui13-[a-z-]+\.js|[a-z0-9-]+\.css|cafe-icon\.svg|fonts\/[\w.-]+\.woff2)$/.test(p)){
     const file=path.join(root,p.slice(1));
     return fs.existsSync(file)?route.fulfill({path:file}):status(404);
    }
    if(p===api+"/signin"&&req.method()==="POST"){signed=true;return status(204);}
    if(!signed)return status(401);
    if(p===api+"/sessions")return json({sessions:[{isCurrent:true,issuedUtc:"2026-12-19T12:00:00Z",expiresUtc:"2026-12-19T20:00:00Z"}],lastSuccessfulLoginUtc:"2026-12-19T12:00:00Z"});
    if(p===api+"/alternate-roles")return json([]);
    if(p===api+"/reports/access")return status(204);
    if(p===api+"/reports")return json({branches:[{id:"00000000-0000-4000-8000-000000000001",name:"شعبه آزمایشی",bookingRecords:1,arrived:1,cancelled:0,noShow:0}],truncated:false});
    if(p===api+"/reports/finance")return ++count===1?json({from:"2026-12-19",through:"2026-12-19",dateBasis:"ledgerPosted",platformRevenueNetRial:"1200"}):status(403);
    return status(403);
   });
   const by=id=>page.locator("#"+id), report=id=>by("manager-report-"+id);
   await page.goto(origin+"/admin/login");
   await by("portal-login").fill("synthetic-only");
   await by("portal-password").fill(require("node:crypto").randomUUID());
   await by("portal-code").fill("123456");
   await by("portal-submit").click();
   await report("open").click();
   for(const field of ["from","through"])await report(field).fill("۱۴۰۵/۰۹/۲۸");
   async function apply(expected){
    const reply=page.waitForResponse(r=>new URL(r.url()).pathname===api+"/reports/finance");
    await report("apply").click();
    assert.equal((await reply).status(),expected);
    await page.locator("#manager-report-apply:enabled").waitFor();
   }
   await apply(200);
   const value=report("finance-value");
   assert.equal(await value.innerText(),"۱۲۰ تومان");
   for(const format of ["xlsx","print"]){
    const link=report("finance-"+format);
    assert.ok(await link.isVisible());
    assert.equal(new URL(await link.getAttribute("href"),origin).searchParams.get("format"),format);
   }
   await apply(403);
   assert.equal(await report("finance").isVisible(),false);
   assert.equal(await value.textContent(),"");
   for(const format of ["xlsx","print"]){
    const link=report("finance-"+format);
    assert.equal(await link.isVisible(),false);
    assert.equal(await link.getAttribute("href"),null);
   }
   assert.match(await report("rows").innerText(),/شعبه آزمایشی/);
   assert.ok(await report("xlsx").isVisible());
   assert.equal(count,2);
   assert.deepEqual(errors,[]);
   console.log("PASS",width,"finance 200 -> 403 clears amount and both hrefs; booking exports remain");
   await page.close();
  }
 } finally {await browser.close();}
})().catch(e=>{console.error(e.stack);process.exitCode=1;});

