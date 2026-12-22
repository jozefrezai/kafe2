"use strict";
const assert=require("node:assert/strict");
const fs=require("node:fs");
const path=require("node:path");
const { chromium }=require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const base=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot");
const origin="https://kafe2-brand-order-fixture.local";
const file=(name)=>fs.readFileSync(path.join(base,name));
const tested=file("ui13-brand.js");
const icon="/cafe-icon.svg",cup="/ui13-login-icon-cup.svg";
const types={
    "/discovery.css":"text/css","/ops-panels.css":"text/css","/typography.css":"text/css","/ui13-ocean.css":"text/css",
    "/ui13-manager-appearance.js":"text/javascript","/cafe-icon.svg":"image/svg+xml",
    "/ui13-login-icon-cup.svg":"image/svg+xml","/fonts/Vazirmatn.woff2":"font/woff2"
};
const palette={id:"ocean",light:{background:"#F8FAFC",surface:"#FFFFFF",text:"#0F172A",muted:"#475569",primary:"#075985",onPrimary:"#FFFFFF",focus:"#075985"},
    dark:{background:"#0F172A",surface:"#14293C",text:"#F8FAFC",muted:"#CBD5E1",primary:"#7DD3FC",onPrimary:"#0F172A",focus:"#BAE6FD"}};
const roleDefault=surface=>({surface,palette,revision:0,readability:"standard",geometry:"standard",fontFamily:"vazir",textSize:"standard",
    effects:"none",storyPreset:"standard",markPreset:"standard",artPreset:"none",tabIconPreset:"standard",primaryPreset:"base",accentPreset:"base"});
const loginHtml=role=>file("ui13-organization.html").toString("utf8").replaceAll("{{role}}","نقش آزمایشی").replaceAll("{{roleKey}}",role);
const mount='if(document.body.dataset.role==="manager"){document.getElementById("portal-account").hidden=false;import("/ui13-manager-appearance.js").then(m=>m.mount(document.getElementById("portal-account"),()=>{}));}';
const snapshot=page=>page.evaluate(()=>{
    const role=document.querySelector(".role-story");
    return {heading:role.querySelector("h2").textContent,slogan:role.querySelector(".ui13-login-slogan")?.textContent??null,
      monogram:role.querySelector(".ui13-login-monogram")?.textContent??null,
      icon:document.getElementById("ui13-role-favicon").getAttribute("href")};
});
const noBrand={heading:"حساب همکاران کافه‌یاب",slogan:null,monogram:null,icon};
const bushehr={heading:"کافه‌یاب، همراه کافه‌های بوشهر",slogan:"برای کافه‌ها و کافه‌دوستان بوشهر.",monogram:"ک",icon:cup};
const waitHeading=(page,heading)=>page.waitForFunction(h=>document.querySelector(".role-story h2")?.textContent===h,heading);
const status=(page,text)=>page.waitForFunction(x=>document.getElementById("manager-appearance-status")?.textContent===x,text);
function hold(){
    let seen,unblock;
    return {captured:new Promise(r=>seen=r),released:new Promise(r=>unblock=r),see:()=>seen(),release:()=>unblock()};
}
(async()=>{
    const browser=await chromium.launch(process.env.CHROMIUM_PATH ? {executablePath:process.env.CHROMIUM_PATH,headless:true} : {channel:"chrome",headless:true});
    try{
        for(const [width,scheme] of [[390,"light"],[1366,"dark"]]){
            const rows=new Map(["owner","manager","marketer","customer"].map(role=>[role,roleDefault(role)]));
            let nextHold=hold(),failNext=false,managerReads=0;
            const initial=nextHold;
            const context=await browser.newContext({viewport:{width,height:900},colorScheme:scheme,serviceWorkers:"block"});
            try{
                await context.route("**/*",async route=>{
                    const request=route.request(),url=new URL(request.url()),p=url.pathname;
                    if(url.origin!==origin)return route.abort();
                    if(p==="/admin/login"||p==="/owner/login")return route.fulfill({contentType:"text/html; charset=utf-8",body:loginHtml(p==="/admin/login"?"manager":"owner")});
                    if(p==="/ui13-organization.js")return route.fulfill({contentType:"text/javascript",body:mount});
                    if(p==="/ui13-brand.js")return route.fulfill({contentType:"text/javascript",body:tested});
                    if(Object.hasOwn(types,p))return route.fulfill({contentType:types[p],body:file(p)});
                    if(p==="/ui13/appearance/manager"){
                        managerReads++;
                        if(failNext){failNext=false;return route.fulfill({status:503,body:""});}
                        const captured=rows.get("manager");
                        const pending=nextHold;
                        if(pending){nextHold=null;pending.see();await pending.released;}
                        return route.fulfill({json:captured});
                    }
                    if(p.startsWith("/ui13/appearance/"))return route.fulfill({json:rows.get(p.split("/").at(-1))});
                    const action=p.match(/^\/ui13\/organization\/manager\/appearance\/(settings|preview|save|reset)$/)?.[1];
                    if(action==="settings")return route.fulfill({json:{settings:[...rows.values()]}});
                    if(action){
                        const input=request.postDataJSON(),old=rows.get(input.surface);
                        const next=action==="reset"?{...roleDefault(input.surface),revision:old.revision+1}
                            :{...old,...input,palette,revision:action==="preview"?old.revision:old.revision+1};
                        if(action!=="preview")rows.set(input.surface,next);
                        return route.fulfill({json:next});
                    }
                    return route.fulfill({status:404,body:""});
                });
                const manager=await context.newPage(), owner=await context.newPage();
                manager.setDefaultTimeout(7500);owner.setDefaultTimeout(7500);
                await manager.goto(origin+"/admin/login");await initial.captured;
                await owner.goto(origin+"/owner/login");
                await owner.locator("html[data-brand-palette=ocean]").waitFor({state:"attached"});
                assert.deepEqual(await snapshot(manager),noBrand,"default identity stays intact during pending baseline read");
                assert.deepEqual(await snapshot(owner),noBrand);
                await manager.locator("#manager-appearance-open").click();
                const story=manager.locator("#manager-appearance-login-story"),mark=manager.locator("#manager-appearance-login-mark"),
                    tab=manager.locator("#manager-appearance-tab-icon");
                await story.selectOption("bushehr");await mark.selectOption("monogram");await tab.selectOption("cup");
                await manager.locator("#manager-appearance-save").click();
                await status(manager,"رنگ ذخیره شد.");
                await waitHeading(manager,bushehr.heading);
                assert.deepEqual(await snapshot(manager),bushehr);
                initial.release();
                await manager.waitForLoadState("networkidle");
                assert.deepEqual(await snapshot(manager),bushehr,"OLD INITIAL RESPONSE must not undo newer saved mark, slogan or tab icon");
                console.log("PASS stale initial GET cannot undo save at "+width+" "+scheme);

                nextHold=hold();const staleSave=nextHold;
                await story.selectOption("welcome");await mark.selectOption("standard");await tab.selectOption("cup");
                await manager.locator("#manager-appearance-save").click();
                await status(manager,"رنگ ذخیره شد.");
                await staleSave.captured;
                await manager.locator("#manager-appearance-reset").click();
                await status(manager,"رنگ پیش‌فرض بازیابی شد.");
                await waitHeading(manager,noBrand.heading);
                assert.deepEqual(await snapshot(manager),noBrand);
                staleSave.release();
                await manager.waitForLoadState("networkidle");
                assert.deepEqual(await snapshot(manager),noBrand,"OLDER SAVE RESPONSE must not undo reset");
                console.log("PASS stale save GET cannot undo reset at "+width+" "+scheme);

                await story.selectOption("bushehr");await mark.selectOption("monogram");await tab.selectOption("cup");
                await manager.locator("#manager-appearance-save").click();
                await waitHeading(manager,bushehr.heading);
                failNext=true;
                await manager.evaluate(async()=>{const mod=await import("/ui13-brand.js");await mod.applyBrand("manager");});
                assert.deepEqual(await snapshot(manager),bushehr,"request error must not clear current branding");
                const before=managerReads;
                await owner.evaluate(async()=>{const mod=await import("/ui13-brand.js");await mod.applyBrand("manager");});
                assert.equal(managerReads,before,"an owner document must not fetch manager appearance");
                assert.deepEqual(await snapshot(owner),noBrand);
                console.log("PASS saved appearance survives a read error and owner defaults unchanged at "+width+" "+scheme);
            }finally{initial.release();nextHold?.release();await context.close();}
        }
    }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
