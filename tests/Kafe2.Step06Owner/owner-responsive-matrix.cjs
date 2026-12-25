"use strict";
// Step 11 partial owner layout evidence: exact owner template/assets with a
// synthetic authenticated session and local route fixture. No SQL/map/network.
const assert=require("node:assert/strict"),fs=require("node:fs"),path=require("node:path");
const { chromium }=require("playwright-core");
const root=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot"),origin="https://localhost";
const sizes=[[360,800],[430,932],[768,1024],[1366,768],[1920,1080]];
const assets=new Set(["ui13-organization.js","ui13-neighborhood-map.js","ui13-manager-marketer-assignments.js",
 "ui13-manager-report-layout.js","ui13-brand.js","ui13-owner-operations.js","discovery.css","ops-panels.css",
 "typography.css","ui13-ocean.css","cafe-icon.svg","fonts/Vazirmatn.woff2"]);
const mime={".css":"text/css",".js":"text/javascript",".svg":"image/svg+xml",".woff2":"font/woff2"};
const api="/ui13/organization/owner",branch="11111111-1111-4111-8111-111111111111",item="22222222-2222-4222-8222-222222222222";
const seat="44444444-4444-4444-8444-444444444444",base=api+"/branches/"+branch;
const branchName="کافه باغ ساحلی بوشهر، شعبه آزمایشی با نام طولانی";
const menuName="نوشیدنی قهوه با شیر و شکلات ویژه باغ ساحلی";
const reports=[],themeColors=new Map();
async function run(browser,width,height,mode){
 const page=await browser.newPage({viewport:{width,height},colorScheme:mode,reducedMotion:"reduce",serviceWorkers:"block"});
 const issues=[],errors=[],calls=[],fail=(phase,msg)=>issues.push(phase+": "+msg);
 const check=(phase,ok,msg)=>{if(!ok)fail(phase,msg);};
 page.setDefaultTimeout(5000);
 let signed=false;
 page.on("pageerror",err=>errors.push(err.message));
 await page.addInitScript(mode=>{try{localStorage.setItem("kafe2-color-mode",mode);}catch{}},mode);
 await page.route("**/*",route=>{
  const req=route.request(),u=new URL(req.url()),p=u.pathname;
  if(u.origin!==origin){errors.push("unexpected origin "+u.origin);return route.abort();}
  if(req.method()==="GET"){
   if(p==="/owner/login")return route.fulfill({contentType:"text/html; charset=utf-8",body:fs.readFileSync(path.join(root,"ui13-organization.html"),"utf8").replaceAll("{{roleKey}}","owner").replaceAll("{{role}}","کافه‌دار")});
   if(assets.has(p.slice(1)))return route.fulfill({path:path.join(root,p.slice(1)),contentType:mime[path.extname(p)]});
   if(p==="/favicon.ico")return route.fulfill({status:204});
   calls.push(["GET",p]);
   if(p==="/ui13/appearance/owner")return route.fulfill({status:503});
   if(p===api+"/sessions")return signed
    ?route.fulfill({json:{sessions:[{isCurrent:true,issuedUtc:"2026-01-01T10:00:00Z",expiresUtc:"2027-01-01T10:00:00Z"}],lastSuccessfulLoginUtc:"2026-01-01T10:00:00Z"}})
    :route.fulfill({status:401});
   if(!signed){errors.push("unauthenticated synthetic route "+p);return route.fulfill({status:403});}
   if(p===api+"/alternate-roles")return route.fulfill({json:[]});
   if(p===api+"/branches")return route.fulfill({json:[{id:branch,name:branchName}]});
   if(p===base)return route.fulfill({json:{id:branch,name:branchName,isPublic:true}});
   if(p===base+"/menu-publication")return route.fulfill({json:{isPublic:true,truncated:false,items:[{id:item,name:menuName,isActive:false}]}});
   if(p===base+"/table-blocks")return route.fulfill({json:{seats:[{id:seat,label:"میز چهار نفره کنار پنجره"}],days:["2035-01-01","2035-01-02"],closures:[],truncated:false}});
   if(p===base+"/offers")return route.fulfill({json:{minimumPercent:10}});
  }
  if(req.method()==="POST"&&p===api+"/signin"){
   calls.push(["POST",p]);const body=req.postDataJSON();
   if(signed||body.login!=="fixture-owner"||body.password!=="FixtureOwner!2026"||body.code!=="123456"){errors.push("unexpected sign-in fixture body");return route.fulfill({status:401});}
   signed=true;return route.fulfill({status:204});
  }
  if(req.method()==="POST"&&p===api+"/signout"){
   calls.push(["POST",p]);if(!signed){errors.push("unexpected sign-out");return route.fulfill({status:401});}
   signed=false;return route.fulfill({status:204});
  }
  errors.push("unexpected "+req.method()+" "+p);return route.fulfill({status:403});
 });
 async function doc(phase){
  const state=await page.evaluate(()=>({w:innerWidth,h:innerHeight,root:document.documentElement.scrollWidth,
    body:document.body.scrollWidth,dir:getComputedStyle(document.documentElement).direction,
    theme:document.documentElement.dataset.theme,font:getComputedStyle(document.body).fontFamily}));
  check(phase,state.w===width&&state.h===height,"viewport differs");
  check(phase,state.root<=width+1&&state.body<=width+1,"horizontal overflow root/body="+state.root+"/"+state.body+" width="+width);
  check(phase,state.dir==="rtl","RTL missing");
  check(phase,state.theme===mode,"theme not applied: "+state.theme);
  check(phase,state.font.includes("Vazirmatn"),"Vazirmatn not in computed stack: "+state.font);
 }
 async function control(phase,locator,label){
  await locator.waitFor({state:"visible"});
  await locator.scrollIntoViewIfNeeded();
  const g=await locator.evaluate(el=>{
   const r=el.getBoundingClientRect(),x=r.left+r.width/2,y=r.top+r.height/2;
   const hit=document.elementFromPoint(x,y),style=getComputedStyle(el);
   return {w:r.width,h:r.height,left:r.left,right:r.right,top:r.top,bottom:r.bottom,
    visible:x>=0&&x<innerWidth&&y>=0&&y<innerHeight&&!!hit&&(hit===el||el.contains(hit)),
    labelCount:el.matches("input,select,textarea")?el.labels?.length:null,
    visibleStyle:style.visibility,tag:el.tagName};
  });
  check(phase,g.left>=-1&&g.right<=width+1,label+" clipped horizontally: "+g.left.toFixed(1)+".."+g.right.toFixed(1));
  check(phase,g.w>=44&&g.h>=44,label+" touch target "+g.w.toFixed(1)+"x"+g.h.toFixed(1)+" (<44x44)");
  check(phase,g.visible&&g.visibleStyle==="visible",label+" center covered/offscreen after scroll");
  if(g.labelCount!==null)check(phase,g.labelCount>=1,label+" has no native label");
 }
 async function colors(selector,phase){
  const c=await page.locator(selector).evaluate(el=>{
   const rgba=s=>{const parts=s.match(/[\d.]+/g);return parts&&parts.length>=3?[+parts[0],+parts[1],+parts[2],parts.length>3?+parts[3]:1]:null;};
   const composite=(f,b)=>[0,1,2].map(i=>f[i]*f[3]+b[i]*(1-f[3])).concat(1);
   const chain=[];let source=el,gradient=false;
   while(source){
    const s=getComputedStyle(source),color=rgba(s.backgroundColor);
    if(s.backgroundImage!=="none")gradient=true;
    if(color)chain.push(color);
    if(color?.[3]===1)break;
    source=source.parentElement;
   }
   let bg=[255,255,255,1];
   for(const p of chain.reverse())bg=composite(p,bg);
   const fg=rgba(getComputedStyle(el).color);
   const lum=x=>x.slice(0,3).map(v=>{v/=255;return v<=.04045?v/12.92:Math.pow((v+.055)/1.055,2.4);})
     .reduce((a,v,i)=>a+v*[.2126,.7152,.0722][i],0);
   const f=fg?lum(composite(fg,bg)):null,b=lum(bg);
   return {bg,gradient,ratio:f===null?null:(Math.max(f,b)+.05)/(Math.min(f,b)+.05)};
  });
  // Only solid-color text/background combinations count; gradient backgrounds
  // are not assessed by this metric and require separate visual analysis.
  if(!c.gradient)check(phase,c.ratio!==null&&c.ratio>=4.5,selector+" solid text contrast "+String(c.ratio));
  return c;
 }
 async function capture(name){
  const out=process.env.UI13_MATRIX_CAPTURE;
  if(out&&(process.env.UI13_MATRIX_CAPTURE_ALL==="1"||(width===360&&mode==="dark")||(width===1920&&mode==="light")))await page.screenshot({path:path.join(out,width+"x"+height+"-"+mode+"-"+name+".png"),fullPage:true});
 }
 try{
  await page.goto(origin+"/owner/login");await page.locator("#portal-form").waitFor();
  await page.waitForFunction(mode=>document.documentElement.dataset.theme===mode,mode);
  const fonts=await page.evaluate(async()=>{await document.fonts.ready;return [...document.fonts].map(x=>[x.family,x.status]);});
  check("login",fonts.some(([family,status])=>family==="Vazirmatn"&&status==="loaded"),"bundled font not loaded: "+JSON.stringify(fonts));
  await doc("login");
  const layout=await page.locator(".role-signin").evaluate(el=>getComputedStyle(el).gridTemplateColumns.split(" ").length);
  check("login",layout===(width<=670?1:2),"unexpected grid column count "+layout);
  for(const id of ["portal-login","portal-password","portal-reveal","portal-code","portal-submit"]){
   await control("login",page.locator("#"+id),id);await colors("#"+id,"login");
  }
  const loginBg=await page.locator("#portal-login").evaluate(el=>getComputedStyle(el).backgroundColor);
  themeColors.set(width+":"+mode,loginBg);
  await page.locator("#portal-login").focus();
  await page.keyboard.press("Tab");
  const keyFocus=await page.locator("#portal-password").evaluate(el=>({active:document.activeElement===el,match:el.matches(":focus-visible"),outline:getComputedStyle(el).outlineWidth}));
  check("login",keyFocus.active&&keyFocus.match&&parseFloat(keyFocus.outline)>=1,"keyboard focus ring not visible: "+JSON.stringify(keyFocus));
  await page.locator("#portal-reveal").click();
  check("login",await page.locator("#portal-password").getAttribute("type")==="text","password reveal did not work");
  await page.locator("#portal-reveal").click();
  check("login",await page.locator("#portal-password").getAttribute("type")==="password","password hide did not work");
  check("login",await page.locator(".role-story").isVisible(),"pre-auth story must remain visible");
  const shellBefore=await page.locator(".role-signin").boundingBox(),authBefore=await page.locator(".role-auth").boundingBox();
  await capture("login");
  await page.locator("#portal-login").fill("fixture-owner");
  await page.locator("#portal-password").fill("FixtureOwner!2026");
  await page.locator("#portal-code").fill("123456");
  await page.locator("#portal-submit").click();
  const branchButton=page.getByRole("button",{name:branchName,exact:true});
  await control("owner branch",branchButton,"branch selector");
  await branchButton.click();await page.locator("#owner-label").waitFor({state:"attached"});
  await doc("owner branch");
  const shellAfter=await page.locator(".role-signin").boundingBox(),authAfter=await page.locator(".role-auth").boundingBox();
  check("owner branch",!(await page.locator(".role-story").isVisible()),"authenticated sign-in story still visible");
  check("owner branch",await page.locator(".role-signin").evaluate(el=>getComputedStyle(el).gridTemplateColumns.split(" ").length===1),"authenticated shell not single-column");
  check("owner branch",authAfter.width>=shellAfter.width-2,"auth does not fill shell");
  if(width>670)check("owner branch",authAfter.width>=authBefore.width*1.7,"auth workspace insufficiently widened");
  if(width>=1366)check("owner branch",shellAfter.width>=1100,"desktop shell insufficiently wide");
  console.log("MEASURE",width,height,mode,"shell/auth pre:",shellBefore.width,authBefore.width,"post:",shellAfter.width,authAfter.width);
  // Only test selector scoping; these are not authenticated manager/marketer flows.
  for(const other of ["manager","marketer","customer"]){
   await page.evaluate(role=>document.body.dataset.role=role,other);
   check("role scope",await page.locator(".role-story").isVisible(),other+" unexpectedly affected by owner rule");
  }
  await page.evaluate(()=>document.body.dataset.role="owner");
  check("role scope",!(await page.locator(".role-story").isVisible()),"owner rule not restored");
  const details=[
   ["افزودن میز",["#owner-label","#owner-seats","#owner-onlineSeats","#owner-minutes","#owner-minimumRial"],"ثبت میز"],
   ["افزودن آیتم منو",["#owner-title","#owner-category","#owner-size","#owner-priceRial","#owner-preparation","#owner-stock","#owner-ingredients"],"ذخیره پیش‌نویس"],
   ["مدیریت انتشار منو",[],"انتشار "+menuName],
   ["زمان‌های غیرفعال میز",["#block-seat","#block-day","#block-start","#block-end"],"ثبت زمان غیرفعال"],
   ["ارسال تخفیف",["#owner-offer-percent","#owner-offer-first","#owner-offer-last","#owner-offer-start","#owner-offer-end","#owner-offer-quota"],"ثبت و ارسال برای بررسی مدیر"]
  ];
  for(const [name,fields,action] of details){
   const summary=page.locator("summary").filter({hasText:new RegExp("^"+name+"$")});
   await control(name,summary,"summary");await summary.click();await doc(name);
   for(const id of fields)await control(name,page.locator(id),id);
   if(name==="افزودن میز"||name==="افزودن آیتم منو"){
    const positions=await page.locator(fields[0]).evaluate(input=>{
     const form=input.form,controls=[...form.querySelectorAll("input")];
     const box=el=>{const r=el.getBoundingClientRect();return {x:r.x,y:r.y,w:r.width,h:r.height};};
     return {cols:getComputedStyle(form).gridTemplateColumns.split(" ").length,controls:controls.map(el=>({input:box(el),label:box(el.labels[0]),id:el.id})),button:box(form.querySelector("button")),form:box(form)};
    });
    check(name,positions.cols===(width>=760?2:1),"unexpected editor column count "+positions.cols);
    for(let i=0;i<positions.controls.length;i++){
     const c=positions.controls[i];
     check(name,Math.abs(c.input.x-c.label.x)<=1&&c.label.y+c.label.h<=c.input.y,"label and input not paired: "+c.id);
     if(i>0){
      const prev=positions.controls[i-1];
      if(width>=760&&i%2===1){
       check(name,c.input.x+c.input.w<prev.input.x&&Math.abs(c.input.y-prev.input.y)<=1,"RTL paired row not aligned: "+c.id);
      }else check(name,c.label.y>=prev.input.y+prev.input.h,"next field group overlaps previous: "+c.id);
     }
    }
    check(name,positions.button.y>=Math.max(...positions.controls.map(c=>c.input.y+c.input.h)),"submit not placed after all fields");
    const domOrder=positions.controls.map(c=>"#"+c.id);
    await page.locator(domOrder[0]).focus();
    for(const id of domOrder.slice(1)){
     await page.keyboard.press("Tab");
     check(name,await page.locator(id).evaluate(el=>document.activeElement===el),"keyboard tab order changed at "+id);
    }
    await page.keyboard.press("Tab");
    check(name,await page.getByRole("button",{name:action,exact:true}).evaluate(el=>document.activeElement===el),"submit keyboard tab order changed");
    console.log("EDITOR",width,height,mode,name,positions.cols,"columns; input width",positions.controls[0].input.w);
   }
   const button=page.getByRole("button",{name:action,exact:true});
   await control(name,button,"action");
   if(name==="ارسال تخفیف")await page.waitForFunction(()=>document.querySelector("#owner-offer-percent").min==="10");
   check(name,await button.isEnabled(),"expected fixture action disabled");
   if(name==="افزودن آیتم منو")await capture("menu-editor");
   if(name==="مدیریت انتشار منو")await capture("menu-publication");
   await summary.click();
  }
  await doc("owner closed");
  await page.locator("#portal-logout").click();
  await page.locator("#portal-form").waitFor({state:"visible"});
  await doc("signed out");
  check("signed out",await page.locator(".role-story").isVisible(),"story not restored after logout");
  check("signed out",await page.locator("#portal-account").isHidden(),"account still visible after logout");
  const shellClosed=await page.locator(".role-signin").boundingBox(),authClosed=await page.locator(".role-auth").boundingBox();
  check("signed out",Math.abs(shellBefore.width-shellClosed.width)<=1&&Math.abs(authBefore.width-authClosed.width)<=1,"sign-in dimensions not restored");
  const signedCalls=calls.filter(x=>x[0]==="POST");
  assert.deepEqual(signedCalls,[["POST",api+"/signin"],["POST",api+"/signout"]],"unexpected write in synthetic layout fixture");
 }catch(err){issues.push("scenario: "+String(err.message).split("\n")[0]);}
 finally{
  if(errors.length)issues.push("page/route errors: "+errors.join(" | "));
  reports.push({width,height,mode,issues,calls});
  console.log(issues.length?"FAIL":"PASS",width+"x"+height,mode,issues.length?issues.join(" | "):"RTL/theme/local font, layout/no overflow, touch targets, hit test, native labels, focus, real controls");
  await page.close();
 }
}
(async()=>{
 const browser=await chromium.launch(process.env.CHROMIUM_PATH?{executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]}:{channel:"chrome",headless:true});
 try{console.log("Synthetic browser:",browser.version(),"Playwright:",require("playwright-core/package.json").version);
  for(const [width,height] of sizes)for(const mode of ["light","dark"])await run(browser,width,height,mode);
  for(const [width] of sizes){
   const l=themeColors.get(width+":light"),d=themeColors.get(width+":dark");
   if(!l||!d||l===d){
    const findings=reports.find(r=>r.width===width&&r.mode==="dark");
    findings.issues.push("actual computed login field background did not differ between light and dark");
   }
  }
  const passed=reports.filter(x=>!x.issues.length).length,failed=reports.length-passed;
  console.log(JSON.stringify({passed,failed,reports},null,2));
  if(failed)process.exitCode=1;
 }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
