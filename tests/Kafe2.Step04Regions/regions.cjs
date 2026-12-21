"use strict";
const assert=require("node:assert/strict"),path=require("node:path");
const { chromium }=require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const lines=require("node:readline").createInterface({input:process.stdin}); const input=lines[Symbol.asyncIterator]();
const origin="https://localhost",output=process.argv[2];
if(!output)throw Error("Evidence directory is required");
(async()=>{
 const options=JSON.parse((await input.next()).value);
 const browser=await chromium.launch({channel:"chrome",headless:true});
 try {
  const page=await browser.newPage({viewport:{width:options.scope==="global"?1366:390,height:900},serviceWorkers:"block"});
  page.setDefaultTimeout(7500);
  let queue=Promise.resolve(), holdArea, holdRegion;
  const errors=[];
  page.on("pageerror",e=>errors.push(e.message));
  await page.route("**/*",route=>{
   const req=route.request(), url=new URL(req.url());
   if(url.origin!==origin) return route.abort();
   if(req.method()!=="GET") assert.equal(req.headers().origin,origin);
   if(holdArea&&req.method()==="POST"&&url.pathname.endsWith("/neighborhoods")){
    const hold=holdArea;holdArea=undefined;hold.seen(req.postDataJSON());
    return hold.released.then(()=>route.fulfill({status:503,body:""}));
   }
   return queue=queue.then(async()=>{
    let revokeRegions=false;
    if(holdRegion&&url.pathname==="/ui13/organization/manager/regions"&&url.search===holdRegion.search&&req.method()==="GET"){
      const hold=holdRegion;holdRegion=undefined;hold.seen();await hold.released;
      if(hold.failure){await route.fulfill({status:503,body:""});return;}
      revokeRegions=hold.revoke===true;
    }
    console.log(JSON.stringify({path:url.pathname+url.search,method:req.method(),body:req.postData(),revokeRegions}));
    const r=JSON.parse((await input.next()).value);
    const headers=r.csp?{"Content-Security-Policy":r.csp}:{};
    if(r.createCity)headers["X-Kafe2-City-Create"]=r.createCity;
    await route.fulfill({status:r.status,headers,contentType:r.type||"text/plain",body:Buffer.from(r.body,"base64")});
   });
  });
  await page.goto(origin+"/admin/login");
  const open=page.locator("#manager-region-toggle"), rows=page.locator("#manager-region-list li");
  const allowed=["global","regional"].includes(options.scope);
  assert.equal(await open.isVisible(),false);
  const probe=page.waitForResponse(r=>r.url().endsWith("/manager/regions?access"));
  const gatewayProbe=page.waitForResponse(r=>r.url().endsWith("/manager/gateway-configuration?access"));
  const assignmentProbe=page.waitForResponse(r=>r.url().endsWith("/manager/marketer-assignments?access"));
  await page.locator("#portal-login").fill(options.login);
  await page.locator("#portal-password").fill(options.password);
  await page.locator("#portal-code").fill(options.code);
  await page.locator("#portal-submit").click();
  await page.locator("#portal-account").waitFor();
  assert.equal((await probe).status(),allowed?204:403);
  const gatewayVisible=options.scope!=="none", gate=page.locator("#manager-gateway-toggle"),
    gateRows=page.locator("#manager-gateway-list li");
  assert.equal((await gatewayProbe).status(),gatewayVisible?204:403);
  if(gatewayVisible){
    await gate.click();
    await gateRows.first().waitFor();
    assert.equal(await gateRows.count(),options.scope==="global"?5:options.scope==="regional"?2:1);
    assert.ok(!(await gateRows.allTextContents()).some(t=>t.includes("NOT_FOR_WIRE")||t.includes("test-global")));
    assert.equal(await gateRows.locator("*").count(),0);
    await page.locator("#manager-gateway-status").filter({hasText:"نه سلامت یا اتصال درگاه"}).waitFor();
    await gate.scrollIntoViewIfNeeded();
    await page.screenshot({path:path.join(output,"gateway-"+options.scope+".png")});
    console.error("PASS Chrome read-only gateway configuration",options.scope);
  }else assert.equal(await gate.isVisible(),false);
  const assignment=page.locator("#manager-assignments-toggle"), branchNames=page.locator("#manager-assignments-list bdi");
  assert.equal((await assignmentProbe).status(),gatewayVisible?204:403);
  const assignmentStatus=page.locator("#manager-assignments-status");
  const assignmentHint="منشأ مجوزها در این فهرست مشخص نیست. فقط واگذاری‌های ثبت‌شده از همین پنل قابل لغو هستند.";
  const expectAssignmentsResponse=()=>page.waitForResponse(r=>{
    const url=new URL(r.url());
    return r.request().method()==="GET"&&url.pathname==="/ui13/organization/manager/marketer-assignments"&&!url.search;
  });
  assert.equal(await assignmentStatus.textContent(),"");
  if(gatewayVisible){
    const listed=expectAssignmentsResponse();
    await assignment.click();
    assert.equal((await listed).status(),200);
    await branchNames.first().waitFor();
    assert.deepEqual(await branchNames.allTextContents(),options.scope==="global"?["Branch A","Branch B"]:["Branch A"]);
    assert.match(await page.locator("#manager-assignments-list li").first().innerText(),/پیش‌نویس: ۱.*پورسانت: ۱/);
    assert.equal(await assignmentStatus.textContent(),"مجوزهای فعلی همین شعبه، جدا از معرفی اولیهٔ کافه. "+assignmentHint);
    assert.equal(await page.locator("#manager-assignments-nav button").count(),3);
    assert.equal(await page.locator("#manager-assignments-filter button[type=submit]").count(),1);
    const filter=page.locator("#manager-assignments-branch");
    const resultFor=page.waitForResponse(r=>new URL(r.url()).searchParams.get("branch")==="Branch B");
    await filter.fill("Branch B");
    await filter.press("Enter");
    assert.equal((await resultFor).status(),200);
    if(options.scope==="global"){
      await branchNames.filter({hasText:"Branch B"}).waitFor();
      assert.deepEqual(await branchNames.allTextContents(),["Branch B"]);
    }else{
      await assignmentStatus.filter({hasText:"پیدا نشد"}).waitFor();
      assert.equal(await branchNames.count(),0);
    }
    const cleared=expectAssignmentsResponse();
    await filter.fill("");
    await filter.press("Enter");
    assert.equal((await cleared).status(),200);
    await branchNames.filter({hasText:"Branch A"}).waitFor();
    const writer=page.locator("#manager-delegation-form");
    for(const action of ["grant","revoke"]){
      await writer.waitFor();
      await writer.locator("#manager-delegation-branch").selectOption({label:"Branch A"});
      await writer.locator("#manager-delegation-user").fill("ui13delegatefixture");
      await writer.locator("#manager-delegation-permission").selectOption("Commission.Configure");
      await writer.locator("#manager-delegation-action").selectOption(action);
      await writer.locator("#manager-delegation-confirm").check();
      const saved=page.waitForResponse(r=>r.request().method()==="POST"&&r.url().endsWith("/marketer-assignments/delegation"));
      await writer.locator('button[type="submit"]').click();
      assert.equal((await saved).status(),200);
      await page.locator("#manager-delegation-status").filter({hasText:"درخواست ثبت شد"}).waitFor();
      assert.equal(await writer.locator("#manager-delegation-user").inputValue(),"");
      assert.match(await page.locator("#manager-assignments-list li").first().innerText(),action==="grant"?/۲$/:/۱$/);
    }
    console.error("PASS Chrome synthetic grant, revoke, refreshed counts and cleared username",options.scope);
    await assignment.scrollIntoViewIfNeeded();
    await page.screenshot({path:path.join(output,"assignments-"+options.scope+".png")});
    console.error("PASS Chrome eligible marketer assignment counts and scoped branches",options.scope);
  }else{
    assert.equal(await assignment.isVisible(),false);
    assert.equal(await branchNames.count(),0);
    assert.equal(await assignmentStatus.textContent(),"");
  }
  const regionPanel=page.locator("#manager-region-panel");
  const regionWait=(search)=>page.waitForResponse(r=>{
    const url=new URL(r.url());
    return url.pathname==="/ui13/organization/manager/regions"&&url.search===search;
  });
  const active=locator=>locator.evaluate(el=>document.activeElement===el);
  async function pressHeld(search,key,action,flags={}){
    let seen,release;
    const arrived=new Promise(resolve=>{seen=resolve;});
    const released=new Promise(resolve=>{release=resolve;});
    const response=regionWait(search);
    holdRegion={search,seen,released,...flags};
    try {
      await open.focus();await page.keyboard.press(key);
      await Promise.race([arrived,response.then(()=>{throw Error("City GET not held");})]);
      await action();
    } finally {release();}
    return (await response).status();
  }
  if(allowed){
    assert.equal(await open.getAttribute("aria-controls"),"manager-region-panel");
    const holdLoading=async()=>{
      assert.equal(await active(open),true);
      assert.equal(await open.getAttribute("aria-expanded"),"false");
      assert.equal(await regionPanel.getAttribute("aria-busy"),"true");
      assert.equal(await regionPanel.isVisible(),false);
      assert.equal(await rows.count(),0);
    };
    assert.equal(await pressHeld("","Enter",holdLoading,{failure:true}),503);
    await page.locator("#manager-region-status").filter({hasText:"دریافت فهرست ممکن نشد"}).waitFor();
    assert.equal(await active(open),true);
    assert.equal(await regionPanel.getAttribute("aria-busy"),null);
    assert.equal(await pressHeld("","Space",async()=>{await holdLoading();await gate.focus();}),200);
    await regionPanel.waitFor();
    assert.equal(await active(gate),true);
    assert.equal(await open.getAttribute("aria-expanded"),"true");
    await open.focus();await page.keyboard.press("Tab");
    assert.equal(await active(page.locator(options.scope==="global"?"#manager-region-city":"#manager-neighborhood-city")),true);
    assert.equal(await pressHeld("?access","Space",holdLoading),204);
    await page.locator("#manager-region-status").filter({hasText:/^$/}).waitFor();
    assert.equal(await active(open),true);
    assert.equal(await open.getAttribute("aria-expanded"),"false");
    assert.equal(await pressHeld("","Enter",holdLoading),200);
    await rows.first().waitFor();
    assert.equal(await active(open),true);
    console.error("PASS Chrome native City focus: loading, failure/retry, move away, Tab, collapse and reopen",options.scope);
    const expected=["City A","بوشهر"];
    if(options.scope==="global")expected.push("City C <b>plain</b>");
    assert.deepEqual((await rows.allTextContents()).sort(),[...expected].sort());
    assert.equal(await rows.locator("*").count(),0);
    const city=page.locator("#manager-neighborhood-city");
    const neighborhoods=page.locator("#manager-neighborhood-list li");
    await city.waitFor();
    assert.deepEqual((await city.locator("option").allTextContents()).sort(),["شهر را انتخاب کنید",...expected].sort());
    await city.selectOption({label:"City A"});
    await neighborhoods.last().waitFor();
    assert.equal(await neighborhoods.count(),100);
    assert.equal(await neighborhoods.first().innerText(),"Area 000 (غیرفعال)");
    assert.equal(await neighborhoods.last().innerText(),"Area 099");
    const more=page.locator("#manager-neighborhood-next"),back=page.locator("#manager-neighborhood-prev");
    await more.waitFor();
    assert.equal(await back.isEnabled(),false);
    const nextResponse=page.waitForResponse(r=>r.request().method()==="GET"&&new URL(r.url()).searchParams.has("after"));
    await more.focus();await page.keyboard.press("Enter");
    assert.equal((await nextResponse).status(),200);
    await neighborhoods.filter({hasText:/^Area 100$/}).waitFor();
    assert.equal(await neighborhoods.count(),1);
    assert.equal(await more.isEnabled(),false);
    assert.equal(await page.locator("#manager-neighborhood-status").evaluate(x=>x===document.activeElement),true);
    await back.click();
    await neighborhoods.filter({hasText:/^Area 099$/}).waitFor();
    assert.equal(await neighborhoods.count(),100);
    assert.equal(await back.isEnabled(),false);
    console.error("PASS Chrome scoped neighborhood paging forward and back",options.scope);
    assert.equal(await page.locator("#manager-neighborhood-manual").isVisible(),true);
    assert.equal(await page.locator("#manager-neighborhood-pick").isVisible(),false);
    assert.equal(await page.locator("#manager-neighborhood-map-hint").isVisible(),true);
    await city.selectOption({label:"بوشهر"});
    await neighborhoods.filter({hasText:"A different city <b>plain</b>"}).waitFor();
    assert.equal(await more.isVisible(),false);
    assert.equal(await back.isVisible(),false);
    assert.equal(await neighborhoods.count(),options.scope==="global"?1:2);
    assert.equal(await neighborhoods.locator("*").count(),0);
    if(options.scope==="global"){
      await city.selectOption({label:"City C <b>plain</b>"});
      await page.getByText("محله‌ای برای این شهر ثبت نشده است.",{exact:true}).waitFor();
      assert.equal(await neighborhoods.count(),0);
    }
    await city.selectOption({label:"بوشهر"});
    await neighborhoods.filter({hasText:"A different city <b>plain</b>"}).waitFor();
    await city.scrollIntoViewIfNeeded();
    await page.screenshot({path:path.join(output,"neighborhoods-"+options.scope+".png")});
    console.error("PASS Chrome normal neighborhoods",options.scope);
    const form=page.locator("#manager-neighborhood-create"), apply=page.locator("#manager-neighborhood-apply"),
      save=page.locator("#manager-neighborhood-save"), openMap=page.locator("#manager-neighborhood-pick");
    await form.waitFor();
    assert.equal(await save.isEnabled(),false);
    const mapHost=page.locator("#manager-neighborhood-map");
    const fallbackDialog=page.locator("#manager-neighborhood-dialog");
    let hideMap=true;
    const damagedAsset=route=>hideMap?route.fulfill({status:200,contentType:"application/json",
      body:JSON.stringify({version:1,nodes:[[28971000,50837200],[28972000,50837300]],minor:[],major:[]})}):route.fallback();
    await page.route("**/maps/bushehr-streets.json",damagedAsset);
    await openMap.click();
    await mapHost.getByRole("status").filter({hasText:"نقشه در دسترس نیست"}).waitFor();
    assert.equal(await mapHost.locator("svg").count(),0);
    const fallbackLat=mapHost.getByLabel("عرض جغرافیایی"),fallbackLon=mapHost.getByLabel("طول جغرافیایی");
    const choose=mapHost.getByRole("button",{name:"انتخاب مختصات دستی"});
    await fallbackLat.fill("91");await fallbackLon.fill("50");
    await choose.click();
    assert.equal(await apply.isEnabled(),false);
    await fallbackLat.fill("۲۸٫۹۷۱");await fallbackLon.fill("۵۰٫۸۳۷۲");
    await choose.click();
    assert.equal(await apply.isEnabled(),true);
    await page.locator("#manager-neighborhood-cancel").click();
    assert.equal(await fallbackDialog.isVisible(),false);
    assert.equal(await save.isEnabled(),false);
    hideMap=false;
    await page.unroute("**/maps/bushehr-streets.json",damagedAsset);
    console.error("PASS damaged Bushehr map returns to manual input and cancels without a save",options.scope);

    await openMap.click();
    const map=page.locator("#manager-neighborhood-map svg");
    await map.waitFor();
    assert.equal(await apply.isEnabled(),false);
    const attribution=page.getByRole("link",{name:"© OpenStreetMap"});
    assert.equal(await attribution.isVisible(),true);
    assert.equal(await attribution.getAttribute("href"),"https://www.openstreetmap.org/copyright");
    const a=await attribution.boundingBox(), dlg=await page.locator("#manager-neighborhood-dialog").boundingBox();
    assert.ok(a && dlg && a.x>=dlg.x && a.x+a.width<=dlg.x+dlg.width,"map credit is not clipped");
    await map.click();
    assert.equal(await apply.isEnabled(),true);
    await page.locator("#manager-neighborhood-cancel").click();
    assert.equal(await save.isEnabled(),false);
    await openMap.click();
    await map.waitFor();
    await map.press("ArrowRight");
    assert.match(await page.locator("#manager-neighborhood-preview").textContent(),/28\.971000.*50\.837300/);
    await page.screenshot({path:path.join(output,"neighborhood-map-"+options.scope+".png")});
    await apply.click();
    assert.equal(await save.isEnabled(),true);
    const title=options.scope==="global"?"محله آزمون مدیر":"محله آزمون منطقه";
    await page.locator("#manager-neighborhood-name").fill(title);
    await page.locator("#manager-neighborhood-slug").fill("map-"+options.scope);
    const created=page.waitForResponse(r=>r.request().method()==="POST"&&r.url().endsWith("/neighborhoods"));
    await save.click();
    const createdResponse=await created;
    const submitted=createdResponse.request().postDataJSON();
    assert.deepEqual(submitted,{name:title,slug:"map-"+options.scope,latitude:28.971,longitude:50.8373},"map selection and form values are posted together");
    assert.equal(createdResponse.status(),204,"registration of the synthetic map point");
    await neighborhoods.filter({hasText:title}).waitFor();
    await page.getByText("محله ثبت شد.",{exact:true}).waitFor();
    assert.equal(await save.isEnabled(),false);
    console.error("PASS Chrome neighborhood write from map",options.scope);
    const manual=page.locator("#manager-neighborhood-manual"),
      latitude=page.locator("#manager-neighborhood-lat"), longitude=page.locator("#manager-neighborhood-lon");
    assert.equal(await manual.isVisible(),false);
    const manualCity=options.scope==="global"?"City C <b>plain</b>":"City A";
    await city.selectOption({label:manualCity});
    await manual.waitFor();
    assert.equal(await openMap.isVisible(),false);
    await latitude.fill("۹۱");
    await longitude.fill("۴۹٫۱۲۳۴۵۶");
    assert.equal(await save.isEnabled(),false);
    await latitude.fill("۲۷٫۹۸۷۶۵۴");
    assert.equal(await save.isEnabled(),true);
    await city.selectOption({label:"بوشهر"});
    await openMap.waitFor();
    assert.equal(await latitude.inputValue(),"");
    assert.equal(await save.isEnabled(),false);
    await city.selectOption({label:manualCity});
    await manual.waitFor();
    await latitude.fill("۲۷٫۹۸۷۶۵۴");
    await longitude.fill("۴۹٫۱۲۳۴۵۶");
    const manualTitle=options.scope==="global"?"A New Global Area":"A New Regional Area";
    await page.locator("#manager-neighborhood-name").fill(manualTitle);
    await page.locator("#manager-neighborhood-slug").fill("manual-"+options.scope);
    const nameInput=page.locator("#manager-neighborhood-name"), slugInput=page.locator("#manager-neighborhood-slug");
    let release, see;
    const held=new Promise(resolve=>{see=resolve;});
    holdArea={seen:see,released:new Promise(resolve=>{release=resolve;})};
    await save.click();
    try{
      assert.deepEqual(await Promise.race([held,page.waitForTimeout(5000).then(()=>{throw Error("Pending neighborhood write not observed");})]),
        {name:manualTitle,slug:"manual-"+options.scope,latitude:27.987654,longitude:49.123456});
      for(const field of [nameInput,slugInput,latitude,longitude])assert.equal(await field.isEditable(),false);
      assert.equal(await save.isEnabled(),false);
    }finally{release();}
    await page.getByText("ساختار لازم برای ثبت محله در دسترس نیست.",{exact:true}).waitFor();
    for(const field of [nameInput,slugInput,latitude,longitude])assert.equal(await field.isEditable(),true);
    assert.equal(await nameInput.inputValue(),manualTitle);
    assert.equal(await latitude.inputValue(),"۲۷٫۹۸۷۶۵۴");
    await slugInput.fill("manual-"+options.scope);
    console.error("PASS Chrome neighborhood draft frozen during write, restored after failure",options.scope);
    const manualSaved=page.waitForResponse(r=>r.request().method()==="POST"&&r.url().endsWith("/neighborhoods"));
    await save.click();
    assert.equal((await manualSaved).status(),204);
    await neighborhoods.filter({hasText:manualTitle}).waitFor();
    console.error("PASS Chrome scoped manual neighborhood point; invalid coordinates and city switch",options.scope);
    const create=page.locator("#manager-region-create");
    assert.equal(await create.isVisible(),options.scope==="global");
    if(options.scope==="global"){
      await page.locator("#manager-region-city").fill("بوشهر نمونه");
      const reserved=page.waitForResponse(r=>r.url().endsWith("/manager/regions/cities")&&r.request().method()==="POST");
      await page.locator("#manager-region-save").click();
      assert.equal((await reserved).status(),409);
      await page.getByText("ثبت شهر به علت تداخل انجام نشد. دوباره بررسی کنید.",{exact:true}).waitFor();
      assert.deepEqual((await rows.allTextContents()).sort(),[...expected].sort());
      console.error("PASS Chrome global reserved city rejected with no success message");
      await page.locator("#manager-region-city").fill("Browser City");
      const mutation=page.waitForResponse(r=>r.url().endsWith("/manager/regions/cities"));
      await page.locator("#manager-region-save").click();
      assert.equal((await mutation).status(),204);
      await rows.getByText("Browser City",{exact:true}).waitFor();
      assert.deepEqual((await rows.allTextContents()).sort(),["Browser City",...expected].sort());
      console.error("PASS Chrome global create city from manager menu");
      const rename=page.locator("#manager-region-rename");
      await rename.waitFor();
      await page.locator("#manager-region-existing").selectOption({label:"Browser City"});
      assert.equal(await page.locator("#manager-region-name").inputValue(),"Browser City");
      const renameButton=page.locator("#manager-region-update");
      await page.locator("#manager-region-name").fill("City A");
      const duplicateRename=page.waitForResponse(r=>r.request().method()==="POST"&&r.url().endsWith("/rename"));
      await renameButton.click();
      assert.equal((await duplicateRename).status(),409);
      await page.getByText("نام تکراری است یا فهرست تغییر کرده؛ دوباره فهرست را باز کنید.",{exact:true}).waitFor();
      assert.deepEqual((await rows.allTextContents()).sort(),["Browser City",...expected].sort());
      assert.equal(await renameButton.isEnabled(),true);
      console.error("PASS Chrome global duplicate city rename rejected; list unchanged and retry available");
      // A separate same-origin edit commits while this form still holds Browser City.
      const existingCity=page.locator("#manager-region-existing");
      const cityId=await existingCity.inputValue();
      assert.ok(cityId);
      const renamePath="/ui13/organization/manager/regions/cities/"+encodeURIComponent(cityId)+"/rename";
      const independentStatus=await page.evaluate(async url=>{
        const result=await fetch(url,{method:"POST",credentials:"same-origin",redirect:"error",
          headers:{"Content-Type":"application/json"},
          body:JSON.stringify({expectedName:"Browser City",name:"Browser Updated"})});
        return result.status;
      },renamePath);
      assert.equal(independentStatus,204);
      await page.locator("#manager-region-name").fill("Browser Stale");
      const staleRename=page.waitForResponse(r=>r.request().method()==="POST"&&r.url()===origin+renamePath);
      await renameButton.click();
      const staleResponse=await staleRename;
      assert.deepEqual(staleResponse.request().postDataJSON(),{expectedName:"Browser City",name:"Browser Stale"});
      assert.equal(staleResponse.status(),409);
      await page.getByText("نام تکراری است یا فهرست تغییر کرده؛ دوباره فهرست را باز کنید.",{exact:true}).waitFor();
      assert.equal(await pressHeld("?access","Space",holdLoading),204);
      await page.locator("#manager-region-status").filter({hasText:/^$/}).waitFor();
      assert.equal(await pressHeld("","Enter",holdLoading),200);
      await rows.getByText("Browser Updated",{exact:true}).waitFor();
      assert.deepEqual((await rows.allTextContents()).sort(),["Browser Updated",...expected].sort());
      await existingCity.selectOption(cityId);
      assert.equal(await page.locator("#manager-region-name").inputValue(),"Browser Updated");
      await page.locator("#manager-region-name").fill("Browser Renamed");
      const renamed=page.waitForResponse(r=>r.url().endsWith("/rename"));
      await page.locator("#manager-region-update").click();
      const retryResponse=await renamed;
      assert.equal(retryResponse.url(),origin+renamePath);
      assert.deepEqual(retryResponse.request().postDataJSON(),{expectedName:"Browser Updated",name:"Browser Renamed"});
      assert.equal(retryResponse.status(),204);
      await rows.getByText("Browser Renamed",{exact:true}).waitFor();
      assert.deepEqual((await rows.allTextContents()).sort(),["Browser Renamed",...expected].sort());
      await page.getByText("نام شهر ذخیره شد.",{exact:true}).waitFor();
      console.error("PASS Chrome global rename city from manager menu");
    }
    if(options.scope!=="global")assert.equal(await page.locator("#manager-region-rename").isVisible(),false);
    await open.scrollIntoViewIfNeeded();
    await page.screenshot({path:path.join(output,"regions-"+options.scope+".png")});
    const collapse=regionWait("?access");
    await open.focus();await page.keyboard.press("Space");
    assert.equal((await collapse).status(),204);
    await page.locator("#manager-region-status").filter({hasText:/^$/}).waitFor();
    assert.equal(await pressHeld("?directory","Enter",async()=>{
      assert.equal(await active(open),true);
      assert.equal(await regionPanel.isVisible(),false);
      await gate.focus();
    },{revoke:true}),403);
    await open.waitFor({state:"hidden"});
    assert.equal(await regionPanel.isVisible(),false);
    assert.equal(await rows.count(),0);
    assert.equal(await city.locator("option").count(),0);
    assert.equal(await active(gate),true);
    assert.equal(await page.locator("#portal-account").isVisible(),true);
    console.error("PASS Chrome City real late grant revocation clears panel and leaves moved focus/session",options.scope);
  }else{
    assert.equal(await open.isVisible(),false);
    assert.equal(await rows.count(),0);
    await open.evaluate(el=>el.focus());
    assert.equal(await active(open),false);
  }
  if(gatewayVisible&&await assignment.getAttribute("aria-expanded")!=="true"){
    const listed=expectAssignmentsResponse();
    await assignment.click();
    assert.equal((await listed).status(),200);
  }
  if(gatewayVisible)await assignmentStatus.filter({hasText:assignmentHint}).waitFor();
  await page.locator("#portal-logout").click();
  await page.locator("#portal-account").waitFor({state:"hidden"});
  assert.equal(await rows.count(),0);
  assert.equal(await gateRows.count(),0);
  assert.equal(await gate.isVisible(),false);
  assert.equal(await branchNames.count(),0);
  assert.equal(await assignment.isVisible(),false);
  assert.equal(await page.locator("#manager-neighborhood-list li").count(),0);
  assert.equal(await page.locator("#manager-neighborhoods").isVisible(),false);
  assert.equal(await assignmentStatus.textContent(),"");
  if(options.scope==="global"){
    const destination=await page.goto(origin+"/marketer/login");
    assert.equal(destination.status(),200);
    assert.equal(await page.locator("body").getAttribute("data-role"),"marketer");
    assert.equal(await assignment.isVisible(),false);
    assert.equal(await assignmentStatus.textContent(),"");
    assert.equal(await page.evaluate(()=>typeof window.KafeManagerAssignments),"undefined");
  }
  console.error("PASS Chrome assignment provenance notice only on authorized expansion and not after logout",options.scope);
  assert.deepEqual(errors,[]);
  await queue;
 } finally {await browser.close();lines.close();process.stdin.pause();}
})().catch(err=>{console.error(err.message);process.exitCode=1;});
