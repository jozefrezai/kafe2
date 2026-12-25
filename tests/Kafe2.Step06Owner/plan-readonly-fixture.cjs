"use strict";
const assert=require("node:assert/strict"),path=require("node:path");
const { chromium }=require("playwright-core");
const root=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot");
const origin="https://localhost";
const id=i=>"11111111-1111-4111-8111-"+String(i).padStart(12,"0");
const branch=id(1), hallA=id(2), hallB=id(3), floorA=id(4), floorB=id(5), seat=id(6);
const base="/ui13/organization/owner/branches/"+branch;
const plan=label=>({hallLabel:label,latestRevision:2,publishedRevision:1,viewingRevision:2,
    floors:[{floorId:floorA,label:"همکف",level:0,widthMm:5000,heightMm:6000},
        {floorId:floorB,label:"بالا",level:1,widthMm:null,heightMm:null}],
    inventory:[{seatId:seat,label:"میز چهار نفره",capacity:4,widthMm:1000,depthMm:800}],
    placements:[{seatId:seat,floorId:floorA,xMm:2400,yMm:3000,rotationDegrees:90}]});
(async()=>{
const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]});
try{
for(const width of [390,1366]){
 const page=await browser.newPage({viewport:{width,height:800},serviceWorkers:"block"});
 const calls=[],errors=[];
 page.on("pageerror",err=>errors.push(err.message));
 let action="healthy";
 await page.route("**/*",async route=>{
  const r=route.request(),u=new URL(r.url()),p=u.pathname;
  if(u.origin!==origin||r.method()!=="GET") {errors.push("unexpected "+r.method()+" "+p);return route.abort();}
  if(p==="/fixture")return route.fulfill({contentType:"text/html; charset=utf-8",body:'<meta charset="utf-8"><body><div id="host"></div></body>'});
  if(p==="/ui13-owner-plan-readonly.js")return route.fulfill({path:path.join(root,p.slice(1)),contentType:"text/javascript"});
  calls.push(p);
  if(p===base+"/restaurant-halls"){
   if(action==="denied")return route.fulfill({status:401});
   if(action==="forbidden")return route.fulfill({status:403});
   return route.fulfill({json:{halls:[{hallId:hallA,label:"سالن الف"},{hallId:hallB,label:"سالن ب"}]}});
  }
  if(p===base+"/halls/"+hallA+"/restaurant-plan"){
   const data=plan("سالن الف");
   if(action==="invalid")data.placements[0].xMm=1;
   return route.fulfill({json:data});
  }
  if(p===base+"/halls/"+hallB+"/restaurant-plan")return route.fulfill({json:{...plan("سالن ب"),viewingRevision:1}});
  errors.push("unexpected "+p);return route.fulfill({status:403});
 });
 await page.goto(origin+"/fixture");
 await page.evaluate(async branchId=>{
   window.planModule=await import("/ui13-owner-plan-readonly.js");
   window.host=document.getElementById("host");
   await window.planModule.mountOwnerRestaurantHallPicker(window.host,{branchId});
 },branch);
 const pick=page.getByRole("combobox",{name:"انتخاب سالن"}),floor=page.getByRole("combobox",{name:"انتخاب طبقه"});
 await pick.selectOption(hallA);
 await page.locator('[data-plan-state="ready"]').waitFor();
 assert.equal(await page.locator("[data-plan-revision]").getAttribute("data-plan-revision"),"draft");
 assert.equal(await page.locator("[data-plan-seat]").count(),1);
 assert.equal(await page.locator("[data-plan-seat]").getAttribute("transform"),"translate(2400 3000) rotate(90)");
 await floor.selectOption(floorB);
 assert.equal(await page.locator("[data-plan-map]").count(),0);
 await page.getByText("ابعاد این طبقه هنوز ثبت نشده است.",{exact:true}).waitFor();
 await floor.selectOption(floorA);
 assert.equal(await page.locator("[data-plan-seat]").count(),1);
 assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth),true);
 await pick.selectOption("");
 assert.equal(await page.locator("[data-owner-plan]").count(),0);
 action="invalid";await pick.selectOption(hallA);
 await page.locator('[data-plan-state="error"]').waitFor();
 assert.equal(await page.locator("[data-plan-map]").count(),0);
 action="delay";
 await page.evaluate(path=>{
  const original=window.fetch.bind(window);
  const gate=new Promise(resolve=>{window.releasePlan=resolve;});
  window.fetch=async (input,init)=>{
   const response=await original(input,init);
   if(new URL(response.url).pathname===path){
    const read=response.json.bind(response);
    response.json=async()=>{const data=await read();window.oldSignal=init.signal;await gate;return data;};
   }
   return response;
  };
 },base+"/halls/"+hallA+"/restaurant-plan");
 await pick.selectOption("");await pick.selectOption(hallA);
 await page.waitForFunction(()=>window.oldSignal);
 await pick.selectOption(hallB);
 await page.locator('[data-plan-state="ready"]').waitFor();
 assert.equal(await page.locator("[data-plan-revision]").getAttribute("data-plan-revision"),"published");
 assert.equal(await page.evaluate(()=>window.oldSignal.aborted),true);
 await page.evaluate(()=>window.releasePlan());
 await page.waitForTimeout(150);
 assert.equal(await page.getByRole("heading",{name:"سالن الف"}).count(),0);
 assert.equal(await page.getByRole("heading",{name:"سالن ب"}).count(),1);
 await page.evaluate(()=>window.planModule.unmountOwnerRestaurantPlan(window.host));
 assert.equal(await page.locator("[data-owner-plan]").count(),0);
 action="denied";await page.evaluate(branchId=>window.planModule.mountOwnerRestaurantHallPicker(window.host,{branchId}),branch);
 await page.locator('[data-halls-state="unauthorized"]').waitFor();
 assert.equal(await page.getByRole("combobox").count(),0);
 action="forbidden";await page.evaluate(branchId=>window.planModule.mountOwnerRestaurantHallPicker(window.host,{branchId}),branch);
 await page.locator('[data-halls-state="error"]').waitFor();
 assert.equal(await page.getByRole("combobox").count(),0);
 assert.deepEqual(errors,[]);
 console.log("PASS owner read-only plan",width,"draft/published, rotated table, blank floor, invalid geometry, branch switch, unmount, 401/403");
 await page.close();
}
}finally{await browser.close()}
})().catch(err=>{console.error(err);process.exitCode=1});
