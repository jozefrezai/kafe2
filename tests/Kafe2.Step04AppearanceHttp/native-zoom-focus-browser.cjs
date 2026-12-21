"use strict";
const assert=require("node:assert/strict");
const fs=require("node:fs");
const path=require("node:path");
const os=require("node:os");
const { chromium }=require("../../tests/Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const base=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot");
const origin="https://kafe2-compact-preview-fixture.local";
const file=name=>fs.readFileSync(path.join(base,name));
const tested=file("ui13-manager-appearance.js");
if (!process.argv[2]) throw Error("Provide a new evidence directory.");
const output=path.resolve(process.argv[2]);
fs.mkdirSync(output);
const types={
    "/discovery.css":"text/css","/ops-panels.css":"text/css","/typography.css":"text/css","/ui13-ocean.css":"text/css",
    "/ui13-brand.js":"text/javascript","/ui13-manager-appearance.js":"text/javascript",
    "/cafe-icon.svg":"image/svg+xml","/ui13-login-icon-cup.svg":"image/svg+xml","/fonts/Vazirmatn.woff2":"font/woff2"
};
const palette={id:"ocean",light:{background:"#F8FAFC",surface:"#FFFFFF",text:"#0F172A",muted:"#475569",primary:"#075985",onPrimary:"#FFFFFF",focus:"#075985"},
    dark:{background:"#0F172A",surface:"#14293C",text:"#F8FAFC",muted:"#CBD5E1",primary:"#7DD3FC",onPrimary:"#0F172A",focus:"#BAE6FD"}};
const espresso={id:"espresso",light:{background:"#FAF4EC",surface:"#FFFDF9",text:"#2B1B16",muted:"#65473B",primary:"#065F46",onPrimary:"#FFFFFF",focus:"#065F46"},
    dark:{background:"#19110E",surface:"#2C1B14",text:"#FFF5E7",muted:"#DFC5B3",primary:"#6EE7B7",onPrimary:"#0F172A",focus:"#A7F3D0"}};
const complement={light:{color:"#6B21A8",onColor:"#FFFFFF"},dark:{color:"#D8B4FE",onColor:"#0F172A"}};
const roleDefault=surface=>({surface,palette,revision:0,readability:"standard",geometry:"standard",fontFamily:"vazir",textSize:"standard",
    effects:"none",storyPreset:"standard",markPreset:"standard",artPreset:"none",tabIconPreset:"standard",primaryPreset:"base",accentPreset:"base"});
const selectors={surface:"manager",palette:"espresso",primary:"emerald",accent:"plum",readability:"spacious",geometry:"soft",font:"system",
    "text-size":"large",effects:"both","login-story":"bushehr","login-mark":"monogram","login-art":"coast","tab-icon":"cup"};
const exact={surface:"manager",palette:"espresso",primaryPreset:"emerald",accentPreset:"plum",readability:"spacious",geometry:"soft",
    fontFamily:"system",textSize:"large",effects:"both",storyPreset:"bushehr",markPreset:"monogram",artPreset:"coast",tabIconPreset:"cup"};
const nodes=[".ui13-preview-headline",".ui13-login-slogan",".ui13-login-monogram",".ui13-login-art",".ui13-preview-tab-icon",
    ".ui13-brand-example",".ui13-accent-example",".ui13-preview-chart"];
const rgb=h=>"rgb("+h.slice(1).match(/../g).map(x=>parseInt(x,16)).join(", ")+")";
const loginHtml=role=>file("ui13-organization.html").toString("utf8").replaceAll("{{role}}","نقش آزمایشی").replaceAll("{{roleKey}}",role);
const mount='if(document.body.dataset.role==="manager"){document.getElementById("portal-account").hidden=false;import("/ui13-manager-appearance.js").then(m=>m.mount(document.getElementById("portal-account"),()=>{}));}';
const snapshot=page=>page.evaluate(()=>{
    const story=document.querySelector(".role-story"),root=document.documentElement;
    return {heading:story.querySelector("h2").textContent,slogan:story.querySelector(".ui13-login-slogan")?.textContent??null,
      stockLogo:story.querySelector('img[src="/cafe-icon.svg"]')?.getAttribute("src")??null,
      tabIcon:document.getElementById("ui13-role-favicon").getAttribute("href"),art:story.querySelector(".ui13-login-art")?.dataset.art??null,
      palette:root.dataset.brandPalette};
});
const zoom=(page)=>page.evaluate(()=>({w:innerWidth,h:innerHeight,dpr:devicePixelRatio,outer:outerWidth,visual:visualViewport.scale}));
async function tabTo(page,selector){
  const node=page.locator(selector);await node.waitFor();
  for(let n=0;n<100;n++){
    if(await node.evaluate(el=>el===document.activeElement)){
      const style=await node.evaluate(el=>{
        const box=el.getBoundingClientRect(),s=getComputedStyle(el);
        return {id:el.id,ring:el.matches(":focus-visible")&&s.outlineStyle!=="none"&&parseFloat(s.outlineWidth)>0,
          inView:box.left>=-1&&box.right<=innerWidth+1&&box.top>=-1&&box.bottom<=innerHeight+1};
      });
      assert.ok(style.ring&&style.inView,JSON.stringify(style));return style;
    }
    await page.keyboard.press("Tab");
  }
  throw Error("not reachable by tab: "+selector);
}
async function keySelect(page,id,value){
  await tabTo(page,id);
  const el=page.locator(id);
  if(await el.inputValue()===value)return;
  const index=await el.evaluate((select,choice)=>[...select.options].findIndex(x=>x.value===choice),value);
  assert.ok(index>=0);await page.keyboard.press("Home");
  for(let i=0;i<index;i++)await page.keyboard.press("ArrowDown");
  assert.equal(await el.inputValue(),value);
}
(async()=>{
  for(const [factor,scheme] of [[2,"light"],[4,"dark"]]){
   const profile=fs.mkdtempSync(path.join(os.tmpdir(),"Kafe2-zoom-fixture-"));
   console.log("Generated disposable profile "+profile);
   const context=await chromium.launchPersistentContext(profile,{channel:"chrome",headless:true,viewport:null,locale:"en-US",
     colorScheme:scheme,reducedMotion:"reduce",serviceWorkers:"block",
     args:["--window-size=1280,900","--lang=en-US","--disable-background-networking","--disable-component-update","--disable-sync","--no-first-run"]});
   const posts=[],external=[],errors=[];
   const rows=["owner","manager","marketer","customer"].map(roleDefault);
   const unchanged=JSON.stringify(rows);
   const focus=[];
   let pauseNextPreview;
   try {
    const settings=await context.newPage();await settings.goto("chrome://settings/appearance");
    const pageZoom=settings.locator("#zoomLevel");await pageZoom.waitFor();await pageZoom.selectOption("1");
    await context.route("**/*",async route=>{
      const request=route.request(),url=new URL(request.url()),p=url.pathname;
      if(url.protocol==="chrome:")return route.continue();
      if(url.origin!==origin){external.push(url.origin);return route.abort();}
      if(p==="/")return route.fulfill({contentType:"text/html",body:"<meta name=viewport content=width=device-width><div>zoom fixture</div>"});
      if(p==="/admin/login"||p==="/owner/login")return route.fulfill({contentType:"text/html; charset=utf-8",body:loginHtml(p==="/admin/login"?"manager":"owner")});
      if(p==="/ui13-organization.js")return route.fulfill({contentType:"text/javascript",body:mount});
      if(p==="/ui13-manager-appearance.js")return route.fulfill({contentType:"text/javascript",body:tested});
      if(Object.hasOwn(types,p))return route.fulfill({contentType:types[p],body:file(p)});
      if(p.startsWith("/ui13/appearance/"))return route.fulfill({json:rows.find(r=>r.surface===p.split("/").at(-1))});
      if(p.endsWith("/manager/appearance/settings"))return route.fulfill({json:{settings:rows}});
      const action=p.match(/\/manager\/appearance\/(preview|save|reset)$/)?.[1];
      if(action){
        const input=request.postDataJSON();posts.push({action,input});
        const i=rows.findIndex(r=>r.surface===input.surface),old=rows[i];
        const next=action==="reset"?{...roleDefault(input.surface),revision:old.revision+1}
          :{...old,...input,palette:espresso,accent:complement,revision:action==="preview"?old.revision:old.revision+1,persisted:action!=="preview"};
        if(action!=="preview")rows[i]=next;
        if(action==="preview" && pauseNextPreview){
          const paused=pauseNextPreview;pauseNextPreview=null;paused.arrived();await paused.resume;
        }
        return route.fulfill({json:next});
      }
      if(request.method()!=="GET")posts.push({path:p,method:request.method()});
      return route.fulfill({status:404,body:""});
    });
    const probe=await context.newPage();await probe.goto(origin+"/");const baselineZoom=await zoom(probe);await probe.close();
    await pageZoom.selectOption(String(factor));
    assert.equal((await pageZoom.locator("option:checked").textContent()).trim(),factor*100+"%");
    await settings.close();
    const manager=await context.newPage(), owner=await context.newPage();
    for(const page of [manager,owner]){page.setDefaultTimeout(7500);page.on("pageerror",e=>errors.push(e.message));}
    await manager.goto(origin+"/admin/login");await owner.goto(origin+"/owner/login");
    for(const page of [manager,owner])await page.locator("html[data-brand-palette=ocean]").waitFor({state:"attached"});
    const native=await zoom(manager);
    assert.ok(Math.abs(native.dpr/baselineZoom.dpr-factor)<.03&&Math.abs(native.w*factor/baselineZoom.w-1)<.03&&
       native.outer===baselineZoom.outer&&native.visual===1,JSON.stringify({baselineZoom,native}));
    const baselineManager=await snapshot(manager),baselineOwner=await snapshot(owner);
    focus.push(await tabTo(manager,"#manager-appearance-open"));await manager.keyboard.press("Enter");
    await manager.locator("#manager-appearance-surface:enabled").waitFor();
    await manager.evaluate(()=>document.fonts.ready);
    const pairing=await manager.locator("#manager-appearance-panel form").evaluate(form=>{
      const labels=[...form.querySelectorAll("label[for]")];
      return labels.map(label=>{
        const control=label.control;
        const L=label.getBoundingClientRect(),C=control?.getBoundingClientRect();
        const field=label.parentElement;
        return {id:control?.id, paired:!!C&&L.width>0&&C.width>0&&L.bottom<=C.top+1&&
          Math.min(L.right,C.right)-Math.max(L.left,C.left)>0,
          grouped:field.classList.contains("ui13-appearance-field")&&field===control?.parentElement};
      });
    });
    assert.equal(pairing.length,Object.keys(selectors).length);
    const misaligned=pairing.filter(x=>!x.paired);
    assert.deepEqual(misaligned,[],"every visible setting label must sit directly above its own control");
    assert.ok(pairing.every(x=>x.grouped),"each label and control must share its visual field");
    const effectsControl=manager.locator("#manager-appearance-effects");
    assert.equal(await effectsControl.evaluate(e=>document.getElementById(e.getAttribute("aria-describedby"))?.parentElement===e.parentElement),true);
    console.log("PASS visual label pairing "+factor*100+"% "+scheme+" for "+pairing.length+" controls");
    for(const [id,value] of Object.entries(selectors))await keySelect(manager,"#manager-appearance-"+id,value);
    const act=async(action,status)=>{
       focus.push(await tabTo(manager,"#manager-appearance-"+action));
       const waiting=manager.waitForResponse(r=>r.request().method()==="POST"&&new URL(r.url()).pathname.endsWith("/appearance/"+action));
       await manager.keyboard.press("Enter");assert.equal((await waiting).status(),200);
       await manager.waitForFunction(text=>document.getElementById("manager-appearance-status").textContent===text,status);
       return manager.evaluate(()=>document.activeElement.id||document.activeElement.tagName);
    };
    const afterPreview=await act("preview","پیش‌نمایش ذخیره نشده است.");
    const sample=manager.locator("#manager-appearance-sample");
    await sample.waitFor();
    assert.equal(await sample.locator(".ui13-preview-headline").textContent(),"کافه‌یاب، همراه کافه‌های بوشهر");
    assert.equal(await sample.locator(".ui13-login-slogan").textContent(),"برای کافه‌ها و کافه‌دوستان بوشهر.");
    assert.equal(await sample.locator(".ui13-login-monogram").textContent(),"ک");
    assert.equal(await sample.locator(".ui13-login-art").getAttribute("data-art"),"coast");
    const fig=sample.locator(".ui13-preview-tab-icon img");
    assert.equal(await fig.getAttribute("src"),"/ui13-login-icon-cup.svg");
    assert.equal(await fig.getAttribute("alt"),"");
    await fig.evaluate(img=>img.decode());
    assert.equal(await sample.locator(".ui13-preview-chart span[aria-hidden=true]").count(),2);
    assert.ok(await manager.locator("#manager-appearance-save").isVisible() && await manager.locator("#manager-appearance-save").isEnabled());
    assert.ok(await manager.locator("#manager-appearance-reset").isVisible() && await manager.locator("#manager-appearance-reset").isEnabled());
    await manager.evaluate(()=>document.fonts.ready);
    const metrics=await sample.evaluate((s,selectors)=>{
      const rect=e=>{const r=e.getBoundingClientRect();return {left:r.left,right:r.right,top:r.top,bottom:r.bottom,width:r.width,height:r.height};};
      const restrict=(r,p)=>r.left>=p.left-1&&r.right<=p.right+1&&r.top>=p.top-1&&r.bottom<=p.bottom+1;
      const parent=s.closest("#manager-appearance-panel"),parentRect=rect(parent),sampleRect=rect(s),d=document.documentElement;
      const details=selectors.map(sel=>{
        const el=s.querySelector(sel),r=rect(el),css=getComputedStyle(el);
        const text=document.createRange();text.selectNodeContents(el);
        const lines=[...text.getClientRects()];
        return {selector:sel,visible:css.display!=="none"&&css.visibility==="visible"&&r.width>0&&r.height>0,
          withinSample:restrict(r,sampleRect),withinPanel:restrict(r,parentRect),
          withinDocument:r.left>=-1&&r.right<=d.clientWidth+1&&r.top+scrollY>=-1&&r.bottom+scrollY<=d.scrollHeight+1,
          uncutText:lines.every(x=>x.left>=sampleRect.left-1&&x.right<=sampleRect.right+1&&x.top>=sampleRect.top-1&&x.bottom<=sampleRect.bottom+1),
          font:css.fontSize,color:css.color,bg:css.backgroundColor,width:r.width,height:r.height};
      });
      return {viewport:[innerWidth,innerHeight],documentWidth:d.clientWidth,documentScrollWidth:d.scrollWidth,sampleWidth:s.clientWidth,
        sampleScrollWidth:s.scrollWidth,panelWidth:parent.clientWidth,panelScrollWidth:parent.scrollWidth,
        font:getComputedStyle(s).fontSize,dark:matchMedia("(prefers-color-scheme: dark)").matches,
        chartColor:getComputedStyle(s.querySelector(".ui13-preview-chart span")).backgroundColor,details};
    },nodes);
    assert.deepEqual(metrics.viewport,[native.w,native.h]);
    assert.ok(metrics.documentScrollWidth<=metrics.documentWidth+1,"no horizontal document overflow");
    assert.ok(metrics.sampleScrollWidth<=metrics.sampleWidth+1,"no horizontal preview overflow");
    assert.ok(metrics.panelScrollWidth<=metrics.panelWidth+1,"no horizontal manager appearance panel overflow");
    assert.equal(metrics.font,"20.25px");assert.equal(metrics.dark,scheme==="dark");
    assert.equal(metrics.chartColor,rgb(espresso[scheme].primary));
    const find=key=>metrics.details.find(x=>x.selector===key);
    assert.equal(find(".ui13-brand-example").bg,rgb(espresso[scheme].primary));
    assert.equal(find(".ui13-accent-example").bg,rgb(complement[scheme].color));
    for(const x of metrics.details)
      assert.ok(x.visible&&x.withinSample&&x.withinPanel&&x.withinDocument&&x.uncutText,JSON.stringify(x));
    assert.deepEqual(await snapshot(manager),baselineManager);
    assert.deepEqual(await snapshot(owner),baselineOwner);
    await owner.reload();await owner.locator("html[data-brand-palette=ocean]").waitFor({state:"attached"});
    assert.deepEqual(await snapshot(owner),baselineOwner);
    assert.deepEqual(posts,[{action:"preview",input:exact}]);assert.equal(JSON.stringify(rows),unchanged);
    await sample.screenshot({path:path.join(output,"manager-appearance-native-"+factor+"-"+scheme+".png")});
    const afterSave=await act("save","رنگ ذخیره شد.");
    await manager.locator("html[data-brand-palette=espresso]").waitFor({state:"attached"});
    assert.equal((await snapshot(manager)).heading,"کافه‌یاب، همراه کافه‌های بوشهر");
    assert.equal((await snapshot(manager)).tabIcon,"/ui13-login-icon-cup.svg");
    await owner.reload();await owner.locator("html[data-brand-palette=ocean]").waitFor({state:"attached"});
    assert.deepEqual(await snapshot(owner),baselineOwner);
    const afterReset=await act("reset","رنگ پیش‌فرض بازیابی شد.");
    await manager.locator("html[data-brand-palette=ocean]").waitFor({state:"attached"});
    assert.deepEqual(await snapshot(manager),baselineManager);
    assert.deepEqual(await snapshot(owner),baselineOwner);
    assert.deepEqual(posts,[{action:"preview",input:exact},{action:"save",input:{...exact,revision:0}},{action:"reset",input:{surface:"manager",revision:1}}]);
    const focusAfter=[afterPreview,afterSave,afterReset];
    console.log("Focus after preview/save/reset "+factor*100+"% "+JSON.stringify(focusAfter));
    assert.deepEqual(focusAfter,["manager-appearance-preview","manager-appearance-save","manager-appearance-reset"],
       "Keyboard action focus dropped");
    let arrived,resume;
    const requested=new Promise(r=>arrived=r), allowed=new Promise(r=>resume=r);
    pauseNextPreview={arrived,resume:allowed};
    await tabTo(manager,"#manager-appearance-preview");
    await manager.keyboard.press("Enter");
    await requested;
    try{await tabTo(manager,"#portal-logout");}finally{resume();}
    await manager.waitForFunction(()=>document.getElementById("manager-appearance-status").textContent==="پیش‌نمایش ذخیره نشده است.");
    assert.equal(await manager.evaluate(()=>document.activeElement.id),"portal-logout",
       "Do not steal focus from a different control chosen while the request was pending");
    assert.equal(posts.filter(p=>p.action==="save"||p.action==="reset").length,2);
    assert.deepEqual(external,[]);assert.deepEqual(errors,[]);
    console.log(JSON.stringify({factor,scheme,baselineZoom,native,input:exact,metrics,focus,afterPreview,afterSave,afterReset,keptMovedFocus:"portal-logout",requests:posts,crossRoleIsolated:true}));
    console.log("PASS native "+factor*100+"% Chrome "+scheme+" keyboard preview/save/reset and no clipping; focus after actions "+[afterPreview,afterSave,afterReset].join(", "));
   }finally{await context.close();const real=fs.realpathSync(profile);const allowed=fs.realpathSync(os.tmpdir());if(path.dirname(real)===allowed&&/^Kafe2-zoom-fixture-[A-Za-z0-9]{6}$/.test(path.basename(real)))fs.rmSync(real,{recursive:true,maxRetries:3,retryDelay:200});}
  }
})().catch(err=>{console.error(err);process.exitCode=1;});