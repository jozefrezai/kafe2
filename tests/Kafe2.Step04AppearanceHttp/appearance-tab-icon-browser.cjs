"use strict";
const assert=require("node:assert/strict");
const fs=require("node:fs");
const path=require("node:path");
const { chromium }=require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const base=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot");
const origin="https://kafe2-tab-icon-fixture.local";
const file=(name)=>fs.readFileSync(path.join(base,name));
const staticTypes={
    "/discovery.css":"text/css","/ops-panels.css":"text/css","/typography.css":"text/css","/ui13-ocean.css":"text/css",
    "/ui13-brand.js":"text/javascript","/ui13-manager-appearance.js":"text/javascript","/cafe-icon.svg":"image/svg+xml",
    "/ui13-login-icon-cup.svg":"image/svg+xml","/fonts/Vazirmatn.woff2":"font/woff2"
};
const standard="/cafe-icon.svg",cup="/ui13-login-icon-cup.svg";
const palette={id:"ocean",light:{background:"#F8FAFC",surface:"#FFFFFF",text:"#0F172A",muted:"#475569",primary:"#075985",onPrimary:"#FFFFFF",focus:"#075985"},
    dark:{background:"#0F172A",surface:"#14293C",text:"#F8FAFC",muted:"#CBD5E1",primary:"#7DD3FC",onPrimary:"#0F172A",focus:"#BAE6FD"}};
const roleDefault=surface=>({surface,palette,revision:0,readability:"standard",geometry:"standard",fontFamily:"vazir",textSize:"standard",
    effects:"none",storyPreset:"standard",markPreset:"standard",artPreset:"none",tabIconPreset:"standard",primaryPreset:"base",accentPreset:"base"});
const stock={
    emerald:[["#065F46","#FFFFFF","#065F46"],["#6EE7B7","#0F172A","#A7F3D0"]],
    plum:[["#6B21A8","#FFFFFF","#6B21A8"],["#D8B4FE","#0F172A","#E9D5FF"]]
};
function colorResponse(row){
    const composed={...palette,light:{...palette.light},dark:{...palette.dark}};
    const accent={};
    for(const [i,mode] of ["light","dark"].entries()){
        const base=palette[mode],src=stock[row.primaryPreset]?.[i]??[base.primary,base.onPrimary,base.focus];
        [composed[mode].primary,composed[mode].onPrimary,composed[mode].focus]=src;
        const pair=stock[row.accentPreset]?.[i]??[base.primary,base.onPrimary];
        accent[mode]={color:pair[0],onColor:pair[1]};
    }
    return {...row,palette:composed,accent};
}
const rgb=hex=>"rgb("+hex.slice(1).match(/../g).map(x=>parseInt(x,16)).join(", ")+")";
const loginHtml=role=>file("ui13-organization.html").toString("utf8").replaceAll("{{role}}","نقش آزمایشی").replaceAll("{{roleKey}}",role);
const mountPreview='if(document.body.dataset.role==="manager"){document.getElementById("portal-account").hidden=false;import("/ui13-manager-appearance.js").then(m=>m.mount(document.getElementById("portal-account"),()=>{}));}';
const favicon=page=>page.locator("head #ui13-role-favicon[rel=icon][type='image/svg+xml']");
const loginLogo=page=>page.locator(".role-story .ui13-login-monogram");
(async()=>{
    const browser=await chromium.launch(process.env.CHROMIUM_PATH ? {executablePath:process.env.CHROMIUM_PATH,headless:true} : {channel:"chrome",headless:true});
    try{
        for(const [width,scheme,forced] of [[390,"light","none"],[1366,"dark","none"],[1366,"dark","active"]]){
            const rows=new Map(["owner","manager","marketer","customer"].map(role=>[role,roleDefault(role)]));
            let assetReads=0;
            const context=await browser.newContext({viewport:{width,height:900},colorScheme:scheme,forcedColors:forced,serviceWorkers:"block"});
            try{
                await context.route("**/*",route=>{
                    const request=route.request(),url=new URL(request.url()),p=url.pathname;
                    if(url.origin!==origin)return route.abort();
                    if(p==="/admin/login"||p==="/owner/login")return route.fulfill({contentType:"text/html; charset=utf-8",body:loginHtml(p==="/admin/login"?"manager":"owner")});
                    if(p==="/ui13-organization.js")return route.fulfill({contentType:"text/javascript",body:mountPreview});
                    if(Object.hasOwn(staticTypes,p)){
                        if(p===cup)assetReads++;
                        return route.fulfill({contentType:staticTypes[p],body:file(p)});
                    }
                    if(p.startsWith("/ui13/appearance/"))return route.fulfill({json:colorResponse(rows.get(p.split("/").at(-1)))});
                    const action=p.match(/^\/ui13\/organization\/manager\/appearance\/(settings|preview|save|reset)$/)?.[1];
                    if(action==="settings")return route.fulfill({json:{settings:[...rows.values()].map(colorResponse)}});
                    if(action){
                        const input=request.postDataJSON(),old=rows.get(input.surface);
                        const next=action==="reset"?{...roleDefault(input.surface),revision:old.revision+1}
                            :{...old,...input,palette,revision:action==="preview"?old.revision:old.revision+1};
                        if(action!=="preview")rows.set(input.surface,next);
                        return route.fulfill({json:colorResponse(next)});
                    }
                    return route.abort();
                });
                const manager=await context.newPage(), owner=await context.newPage();
                await manager.goto(origin+"/admin/login");await owner.goto(origin+"/owner/login");
                await owner.locator("html[data-brand-palette=ocean]").waitFor({state:"attached"});
                const preserveAuth=await owner.locator("#portal-title").textContent();
                assert.equal(await favicon(owner).getAttribute("href"),standard);
                assert.equal(await favicon(manager).getAttribute("href"),standard);
                await manager.locator("#manager-appearance-open").click();
                const bars=manager.locator("#manager-appearance-sample .ui13-preview-chart > span");
                await bars.first().waitFor();
                const rootColor=()=>manager.evaluate(()=>getComputedStyle(document.documentElement).getPropertyValue("--ui13-brand-primary"));
                const before=await rootColor();
                await manager.locator("#manager-appearance-primary").selectOption("emerald");
                assert.ok(await bars.first().isHidden());
                await manager.locator("#manager-appearance-preview").click();
                await bars.first().waitFor();
                const samples=await bars.evaluateAll(nodes=>nodes.map(node=>{
                    const rect=node.getBoundingClientRect();
                    return {width:rect.width,inside:rect.left>=0&&rect.right<=innerWidth,color:getComputedStyle(node).backgroundColor};
                }));
                assert.equal(samples.length,2);
                assert.ok(samples[0].width>samples[1].width&&samples[1].width>0&&samples.every(s=>s.inside));
                if(forced==="none")assert.ok(samples.every(s=>s.color===rgb(stock.emerald[scheme==="dark"?1:0][0])));
                assert.equal(await rootColor(),before);
                assert.equal(rows.get("manager").revision,0);
                await manager.locator("#manager-appearance-surface").selectOption("owner");
                assert.equal(await bars.count(),0);
                await manager.locator("#manager-appearance-login-mark").selectOption("monogram");
                await manager.locator("#manager-appearance-save").click();
                await manager.waitForFunction(()=>document.getElementById("manager-appearance-status").textContent==="رنگ ذخیره شد.");
                await owner.reload();await loginLogo(owner).waitFor();
                assert.equal(await favicon(owner).getAttribute("href"),standard);
                await manager.locator("#manager-appearance-tab-icon").selectOption("cup");
                await manager.locator("#manager-appearance-preview").click();
                const preview=manager.locator('#manager-appearance-sample .ui13-preview-tab-icon img[src="'+cup+'"]');
                await preview.waitFor();
                await preview.evaluate(img=>img.decode());
                assert.ok(await preview.evaluate(img=>img.naturalWidth>0));
                assert.equal(await manager.locator("#manager-appearance-sample .ui13-login-monogram").textContent(),"ک");
                assert.equal(await favicon(owner).getAttribute("href"),standard);
                assert.equal(await favicon(manager).getAttribute("href"),standard);
                await manager.locator("#manager-appearance-save").click();
                await manager.waitForFunction(()=>document.getElementById("manager-appearance-status").textContent==="رنگ ذخیره شد.");
                await owner.reload();await owner.locator('head #ui13-role-favicon[href="'+cup+'"]').waitFor({state:"attached"});
                assert.equal(await loginLogo(owner).textContent(),"ک");
                assert.equal(await favicon(manager).getAttribute("href"),standard);
                assert.equal(await owner.locator("#portal-title").textContent(),preserveAuth);
                const svg=await owner.evaluate(async()=> {
                    const r=await fetch(document.getElementById("ui13-role-favicon").href);
                    return [r.ok,r.headers.get("content-type"),(await r.text()).includes("<svg")];
                });
                assert.deepEqual(svg,[true,"image/svg+xml",true]);
                assert.ok(assetReads>=1);
                await manager.locator("#manager-appearance-reset").click();
                await manager.waitForFunction(()=>document.getElementById("manager-appearance-status").textContent==="رنگ پیش‌فرض بازیابی شد.");
                await owner.reload();await owner.locator("html[data-brand-palette=ocean]").waitFor({state:"attached"});
                assert.equal(await favicon(owner).getAttribute("href"),standard);
                assert.equal(await loginLogo(owner).count(),0);
                assert.equal(await owner.locator("#portal-title").textContent(),preserveAuth);
                console.log("PASS Chrome "+width+" "+scheme+"/"+forced+" favicon link, decoded asset, preview isolation, unchanged mark, reset");

                await manager.emulateMedia({colorScheme:scheme,forcedColors:"none"});
                await owner.emulateMedia({colorScheme:scheme,forcedColors:"none"});
                const modeIndex=scheme==="light"?0:1;
                const actualColor=locator=>locator.evaluate(el=>getComputedStyle(el).backgroundColor);
                const ownerAction=owner.locator("#portal-submit");
                const managerAction=manager.locator("#portal-submit");
                const neutral=rgb(palette[scheme].primary);
                const start=await actualColor(ownerAction);
                assert.equal(start,neutral);
                const primary=manager.locator("#manager-appearance-primary"),accentSetting=manager.locator("#manager-appearance-accent");
                await primary.selectOption("emerald");await accentSetting.selectOption("plum");
                await manager.locator("#manager-appearance-preview").click();
                await manager.waitForFunction(()=>document.getElementById("manager-appearance-status").textContent==="پیش‌نمایش ذخیره نشده است.");
                const primarySwatch=manager.locator("#manager-appearance-sample .ui13-brand-example");
                const accentSwatch=manager.locator("#manager-appearance-sample .ui13-accent-example");
                assert.equal(await actualColor(primarySwatch),rgb(stock.emerald[modeIndex][0]));
                assert.equal(await actualColor(accentSwatch),rgb(stock.plum[modeIndex][0]));
                assert.equal(await actualColor(ownerAction),neutral);
                assert.equal(await actualColor(managerAction),neutral);
                await manager.locator("#manager-appearance-save").click();
                await manager.waitForFunction(()=>document.getElementById("manager-appearance-status").textContent==="رنگ ذخیره شد.");
                await owner.reload();await owner.locator("html[data-brand-accent-custom]").waitFor({state:"attached"});
                assert.equal(await actualColor(ownerAction),rgb(stock.emerald[modeIndex][0]));
                assert.equal(await actualColor(owner.locator("body")),rgb(palette[scheme].background));
                const stripe=()=>owner.locator(".role-auth").evaluate(el=>{
                    const css=getComputedStyle(el);return [css.borderBlockStartWidth,css.borderBlockStartColor];
                });
                assert.deepEqual(await stripe(),["4px",rgb(stock.plum[modeIndex][0])]);
                assert.equal(await owner.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),true);
                assert.equal(await actualColor(managerAction),neutral);
                await primary.selectOption("base");await manager.locator("#manager-appearance-save").click();
                await manager.waitForFunction(()=>document.getElementById("manager-appearance-status").textContent==="رنگ ذخیره شد.");
                await owner.reload();await owner.locator("html[data-brand-accent-custom]").waitFor({state:"attached"});
                assert.equal(await actualColor(ownerAction),neutral);
                assert.deepEqual(await stripe(),["4px",rgb(stock.plum[modeIndex][0])]);
                await manager.locator("#manager-appearance-reset").click();
                await manager.waitForFunction(()=>document.getElementById("manager-appearance-status").textContent==="رنگ پیش‌فرض بازیابی شد.");
                assert.equal(await primary.inputValue(),"base");assert.equal(await accentSetting.inputValue(),"base");
                await owner.reload();await owner.locator("html[data-brand-palette=ocean]").waitFor({state:"attached"});
                assert.equal(await owner.locator("html[data-brand-accent-custom]").count(),0);
                assert.equal(await actualColor(ownerAction),neutral);
                console.log("PASS Chrome "+width+" "+scheme+" independently previewed and saved primary/accent, stable background and other role, reset");
            }finally{await context.close();}
        }
    }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});