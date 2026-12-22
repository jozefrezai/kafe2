"use strict";
const assert=require("node:assert/strict"),path=require("node:path"),{chromium}=require("playwright-core");
const base=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot"),origin="https://localhost",api="/ui13/organization/manager/appearance";
const palette={id:"ocean",light:{background:"#F8FAFC",surface:"#FFFFFF",text:"#0F172A",muted:"#475569",primary:"#075985",onPrimary:"#FFFFFF",focus:"#075985"},
    dark:{background:"#0F172A",surface:"#14293C",text:"#F8FAFC",muted:"#CBD5E1",primary:"#7DD3FC",onPrimary:"#0F172A",focus:"#BAE6FD"}};
const roleDefault=surface=>({surface,palette,revision:0,readability:"standard",geometry:"standard",fontFamily:"vazir",textSize:"standard",
    effects:"none",storyPreset:"standard",markPreset:"standard",artPreset:"none",tabIconPreset:"standard",primaryPreset:"base",accentPreset:"base",
    accent:{light:{color:palette.light.primary,onColor:palette.light.onPrimary},dark:{color:palette.dark.primary,onColor:palette.dark.onPrimary}}});
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]});
 try{
 for(const width of [390,1366]){
   const page=await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"}),posts=[],errors=[];
   let settingsMode=200,previewMode=200,saveMode=403,settingsGets=0;
   page.on("pageerror",e=>errors.push(e.message));
   await page.route("**/*",route=>{
     const r=route.request(),u=new URL(r.url()),p=u.pathname;
     if(u.origin!==origin)return route.abort();
     if(p==="/fixture")return route.fulfill({contentType:"text/html; charset=utf-8",body:'<meta charset="utf-8"><body data-role="manager"><section id="portal-account"></section><script type="module">import {mount} from "/ui13-manager-appearance.js";mount(document.getElementById("portal-account"),()=>{});</script></body>'});
     if(p==="/ui13-manager-appearance.js"||p==="/ui13-brand.js")return route.fulfill({path:path.join(base,p.slice(1)),contentType:"text/javascript"});
     if(p==="/ui13/appearance/manager")return route.fulfill({json:roleDefault("manager")});
     if(p.endsWith(".svg"))return route.fulfill({path:path.join(base,p.slice(1)),contentType:"image/svg+xml"});
     if(p===api+"/settings"){settingsGets++;return settingsMode===200?route.fulfill({json:{settings:["manager","owner","marketer","customer"].map(roleDefault)}}):route.fulfill({status:settingsMode});}
     if(p===api+"/preview"){posts.push(p);return previewMode===200?route.fulfill({json:roleDefault(r.postDataJSON().surface)}):route.fulfill({status:previewMode});}
     if(p===api+"/save"){posts.push(p);return saveMode===200?route.fulfill({json:roleDefault(r.postDataJSON().surface)}):route.fulfill({status:saveMode});}
     if(p===api+"/reset"){posts.push(p);return route.fulfill({status:403});}
     return route.fulfill({status:404});
   });
   const field=x=>page.locator("#manager-appearance-"+x);
   const open=()=>field("open").click();
   await page.goto(origin+"/fixture");await open();
   await field("sample").waitFor();
   assert(await field("save").isEnabled());
   await field("preview").click();await page.getByText("پیش‌نمایش ذخیره نشده است.",{exact:true}).waitFor();
   const reply=page.waitForResponse(r=>new URL(r.url()).pathname===api+"/save");
   await field("save").click();assert.equal((await reply).status(),403);
   await field("status").getByText(/درخواست انجام نشد|این حساب مجوز/).waitFor();
   // Once the backend denies authority, stale preview and all controls must vanish.
   assert(await field("sample").isHidden(),"403 must clear the old preview");
   assert.equal(await field("sample").textContent(),"","403 must discard stale preview contents");
   for(const name of ["preview","save","reset","palette","surface"])assert(await field(name).isDisabled(),"403 must disable "+name);
   assert.equal(posts.length,2);
   await open();settingsMode=403;await open();await page.getByText("این حساب مجوز تنظیم سراسری ظاهر را ندارد.",{exact:true}).waitFor();
   assert(await field("sample").isHidden());assert(await field("save").isDisabled());
   await open();settingsMode=200;await open();await field("sample").waitFor();
   previewMode=403;await field("preview").click();await page.getByText("این حساب مجوز تنظیم سراسری ظاهر را ندارد.",{exact:true}).waitFor();
   assert(await field("save").isDisabled());assert.equal(await field("sample").textContent(),"");
   // Conflict with failed reload also leaves no stale controls or stored colors.
   await open();await open();await field("sample").waitFor();
   saveMode=409;settingsMode=503;await field("save").click();await page.getByText("تنظیمات دریافت نشد.",{exact:true}).waitFor();
   assert(await field("sample").isHidden());assert(await field("save").isDisabled());
   await open();settingsMode=200;await open();await field("sample").waitFor();
   await field("reset").click();await page.getByText("این حساب مجوز تنظیم سراسری ظاهر را ندارد.",{exact:true}).waitFor();
   assert(await field("sample").isHidden());assert(await field("reset").isDisabled());
   await open();await open();await field("sample").waitFor();
   saveMode=200;await field("save").click();
   await field("status").getByText(/پاسخ قطعی دریافت نشد|رنگ ذخیره شد/).waitFor();
   assert.equal(await field("status").textContent(),"پاسخ قطعی دریافت نشد؛ تنظیمات را دوباره باز کنید.");
   assert(await field("sample").isHidden());assert(await field("save").isDisabled());
   assert.equal(settingsGets,7);
   assert.deepEqual(errors,[]);
   console.log("PASS appearance",width,"save/preview/reset 403 clears stale data, denied reload remains closed, 409+503 and stale 200 fail closed");
   await page.close();
 }
 }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
