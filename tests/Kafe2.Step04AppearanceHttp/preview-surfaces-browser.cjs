"use strict";
const assert=require("node:assert/strict");
const fs=require("node:fs");
const path=require("node:path");
const { chromium }=require("../../tests/Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const base=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot");
const origin="https://kafe2-tab-icon-fixture.local";
const file=name=>fs.readFileSync(path.join(base,name));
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
    const browser=await chromium.launch(process.env.CHROMIUM_PATH?{executablePath:process.env.CHROMIUM_PATH,headless:true,args:["--disable-gpu"]}:{channel:"chrome",headless:true});
    try{
        for(const [width,scheme,forced] of [[390,"light","none"],[1366,"dark","none"],[1366,"dark","active"]]){
            const rows=new Map(["owner","manager","marketer","customer"].map(role=>[role,roleDefault(role)]));
            let assetReads=0;
            const managerSaveRevisions=[];
            const managerResetRevisions=[];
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
                        if(action==="save" && input.surface==="manager") managerSaveRevisions.push(input.revision);
                        if(action==="reset" && input.surface==="manager") managerResetRevisions.push(input.revision);
                        if(action!=="preview" && input.revision!==old.revision)
                            return route.fulfill({status:409,json:{error:"appearance_revision_conflict"}});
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
                const sample=manager.locator("#manager-appearance-sample");
                const surfaces=sample.locator(".ui13-preview-surfaces"),menu=surfaces.locator(".ui13-preview-selected-menu"),card=surfaces.locator(".ui13-preview-card");
                const actualMenu=manager.locator("#manager-appearance-open"),actualCard=manager.locator("#manager-appearance-panel");
                const ownerAction=owner.locator("#portal-submit");
                const bgfg=locator=>locator.evaluate(n=>{const s=getComputedStyle(n);return [s.backgroundColor,s.color];});
                const startOwner=await bgfg(ownerAction);
                const startMenu=await bgfg(actualMenu);
                await manager.locator("#manager-appearance-primary").selectOption("emerald");
                await manager.locator("#manager-appearance-preview").click();
                await sample.getByText("نمونهٔ رنگ نمودار").waitFor();
                assert.equal(await menu.count(),1,"manager preview must display recognizable menu example");
                assert.equal(await card.count(),1,"manager preview must display recognizable card example");
                assert.match(await menu.innerText(),/منوی/);assert.match(await card.innerText(),/کارت/);
                assert.equal(await surfaces.locator("a,button,input,[tabindex],[role=button]").count(),0);
                assert.equal(await surfaces.evaluate(n=>n.scrollWidth===n.clientWidth&&document.documentElement.scrollWidth===innerWidth),true);
                assert.equal(rows.get("manager").revision,0);assert.deepEqual(await bgfg(ownerAction),startOwner);
                assert.deepEqual(await bgfg(actualMenu),startMenu);
                const tokens=await surfaces.evaluate(n=>{
                    const t=getComputedStyle(n), color=k=>t.getPropertyValue("--ui13-brand-"+k);
                    const b=n.querySelector(".ui13-preview-selected-menu"),c=n.querySelector(".ui13-preview-card");
                    const rgb=x=>"rgb("+x.trim().slice(1).match(/../g).map(y=>parseInt(y,16)).join(", ")+")";
                    return {bg:rgb(color("background")),menu:["primary","on-primary"].map(k=>rgb(color(k))),card:["surface","text"].map(k=>rgb(color(k))),forced:[getComputedStyle(b).borderTopWidth,getComputedStyle(c).borderTopWidth]};
                });
                if(forced==="none"){
                    assert.deepEqual(await bgfg(menu),tokens.menu);
                    assert.deepEqual(await bgfg(card),tokens.card);
                    assert.equal((await bgfg(surfaces))[0],tokens.bg);
                    assert.notEqual(tokens.card[0],tokens.bg);
                }else{assert.deepEqual(tokens.forced,["2px","1px"]);}
                // Another editor saves while this form still holds revision zero.
                rows.set("manager",{...rows.get("manager"),primaryPreset:"plum",revision:1});
                const primary=manager.locator("#manager-appearance-primary");
                const save=manager.locator("#manager-appearance-save");
                const waitStatus=text=>manager.waitForFunction(text=>document.getElementById("manager-appearance-status").textContent.includes(text),text);
                await save.click();
                await waitStatus("نسخهٔ تازه بارگیری شد");
                assert.deepEqual(managerSaveRevisions,[0]);
                assert.equal(rows.get("manager").revision,1);
                assert.equal(await primary.inputValue(),"plum");
                await sample.getByText("ظاهر ذخیره‌شده",{exact:false}).waitFor();
                if(forced==="none") assert.equal((await bgfg(menu))[0],rgb(stock.plum[scheme==="light"?0:1][0]));
                await primary.selectOption("emerald");
                await save.click();
                await waitStatus("رنگ ذخیره شد.");
                assert.deepEqual(managerSaveRevisions,[0,1]);
                assert.equal(rows.get("manager").revision,2);
                const eventually=expected=>manager.waitForFunction(([expected,forced])=>{
                    const button=document.querySelector("#manager-appearance-open");
                    return !document.querySelector("#manager-appearance-save").disabled && (forced||getComputedStyle(button).backgroundColor===expected);
                },[expected,forced!=="none"]);
                await eventually(tokens.menu[0]);assert.equal(rows.get("manager").primaryPreset,"emerald");
                if(forced==="none"){assert.deepEqual(await bgfg(actualMenu),tokens.menu);assert.deepEqual(await bgfg(actualCard),tokens.card);}
                await manager.reload();await actualMenu.click();await eventually(tokens.menu[0]);
                if(forced==="none"){assert.deepEqual(await bgfg(actualMenu),tokens.menu);assert.deepEqual(await bgfg(actualCard),tokens.card);}
                assert.deepEqual(await bgfg(ownerAction),startOwner);
                await manager.locator("#manager-appearance-surface").selectOption("owner");
                await manager.locator("#manager-appearance-preview").click();
                await sample.getByText("نمونهٔ دکمه").waitFor();assert.equal(await surfaces.count(),0);
                await manager.locator("#manager-appearance-surface").selectOption("manager");
                const reset=manager.locator("#manager-appearance-reset");
                const peer={...rows.get("manager"),primaryPreset:"plum",revision:3};
                rows.set("manager",peer);
                await reset.click();
                await waitStatus("نسخهٔ تازه بارگیری شد");
                assert.deepEqual(managerResetRevisions,[2]);
                assert.deepEqual(rows.get("manager"),peer);
                assert.equal(await primary.inputValue(),"plum");
                if(forced==="none")assert.equal((await bgfg(menu))[0],rgb(stock.plum[scheme==="light"?0:1][0]));
                assert.deepEqual(await bgfg(ownerAction),startOwner);
                await reset.click();
                await waitStatus("رنگ پیش‌فرض بازیابی شد.");
                assert.deepEqual(managerResetRevisions,[2,3]);
                assert.equal(rows.get("manager").revision,4);
                await eventually(startMenu[0]);
                assert.equal(rows.get("manager").primaryPreset,"base");assert.equal(rows.get("owner").revision,0);
                console.log("PASS "+width+" "+scheme+"/"+forced+" menu/card preview, isolation, 409 recovery, save/reload and reset");
            }finally{await context.close();}
        }
    }finally{await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});