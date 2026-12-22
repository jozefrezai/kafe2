"use strict";
const assert=require("node:assert/strict");
const fs=require("node:fs");
const path=require("node:path");
const { chromium }=require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const root=path.resolve(__dirname,"../../src/Kafe2.Web/wwwroot");
const origin="https://kafe2-appearance-fixture.local";
const colors={
    light:{background:"#FAF4EC",surface:"#FFFDF9",text:"#2B1B16",muted:"#65473B",primary:"#78350F",onPrimary:"#FFFFFF",focus:"#78350F"},
    dark:{background:"#19110E",surface:"#2C1B14",text:"#FFF5E7",muted:"#DFC5B3",primary:"#F5D0A9",onPrimary:"#19110E",focus:"#FFD9AA"}
};
const staticAssets={
    "/discovery.css":"text/css","/ops-panels.css":"text/css","/typography.css":"text/css",
    "/ui13-ocean.css":"text/css","/ui13-brand.js":"text/javascript","/cafe-icon.svg":"image/svg+xml",
    "/fonts/Vazirmatn.woff2":"font/woff2"
};
const fixture=fs.readFileSync(path.join(root,"ui13-organization.html"),"utf8")
    .replaceAll("{{role}}","مالک آزمایشی").replaceAll("{{roleKey}}","owner");
const channels=x=>x.slice(1).match(/../g).map(n=>parseInt(n,16));
const rgb=x=>"rgb("+channels(x).join(", ")+")";
const linear=n=>(n/=255)<=.04045?n/12.92:((n+.055)/1.055)**2.4;
const light=( [r,g,b] )=>.2126*linear(r)+.7152*linear(g)+.0722*linear(b);
function ratio(a,b){
    const hues=x=>x.match(/\d+/g).map(Number);
    const l=[light(hues(a)),light(hues(b))].sort((a,b)=>a-b);
    return (l[1]+.05)/(l[0]+.05);
}
(async()=>{
    const browser=await chromium.launch(process.env.CHROMIUM_PATH ? {executablePath:process.env.CHROMIUM_PATH,headless:true} : {channel:"chrome",headless:true});
    try{
        for(const [width,os,stored,current] of [[390,"dark","auto","dark"],[390,"dark","light","light"],
            [1366,"light","auto","light"],[1366,"light","dark","dark"]]){
            const context=await browser.newContext({colorScheme:os,viewport:{width,height:900},serviceWorkers:"block"});
            try{
                await context.addInitScript(pref=>localStorage.setItem("kafe2-color-mode",pref),stored);
                await context.route("**/*",route=>{
                    const url=new URL(route.request().url()), resource=url.pathname;
                    if(url.origin!==origin)return route.abort();
                    if(resource==="/owner/login")return route.fulfill({contentType:"text/html; charset=utf-8",body:fixture});
                    if(resource==="/ui13-organization.js")return route.fulfill({contentType:"text/javascript",body:""});
                    if(resource==="/ui13/appearance/owner")return route.fulfill({json:{surface:"owner",palette:{id:"espresso",...colors},
                        readability:"standard",geometry:"standard",fontFamily:"vazir",textSize:"standard",effects:"none",
                        storyPreset:"standard",markPreset:"standard",artPreset:"none"}});
                    if(Object.hasOwn(staticAssets,resource))return route.fulfill({contentType:staticAssets[resource],body:fs.readFileSync(path.join(root,resource))});
                    return route.abort();
                });
                const page=await context.newPage();
                await page.goto(origin+"/owner/login");
                await page.locator("html[data-brand-palette=espresso]").waitFor({state:"attached"});
                await page.locator("#portal-login").fill("synthetic-login");
                const actual=await measure(page);
                console.log(JSON.stringify({width,os,stored,current,...actual,contrast:ratio(actual.text,actual.bg)}));
                if(!process.argv.includes("--sample")){
                    compare(actual,current);
                    // An explicit choice in a different tab should update this open role login.
                    const other=await context.newPage();
                    const next=current==="dark"?"light":"dark";
                    await other.goto(origin+"/owner/login");
                    await other.evaluate(pref=>localStorage.setItem("kafe2-color-mode",pref),next);
                    await page.locator("html[data-theme="+next+"]").waitFor({state:"attached"});
                    compare(await measure(page),next);
                }
            }finally{await context.close();}
        }
    }finally{await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1;});
async function measure(page){
    return page.locator("#portal-login").evaluate(input=>{
        const i=getComputedStyle(input),root=getComputedStyle(document.documentElement);
        return {text:i.color,bg:i.backgroundColor,body:getComputedStyle(document.body).backgroundColor,
            scheme:root.colorScheme,stored:document.documentElement.dataset.theme??null,
            outlineFits:document.documentElement.scrollWidth<=innerWidth};
    });
}
function compare(actual,scheme){
    assert.ok(actual.scheme===scheme || (scheme==="light" && actual.stored==="auto" && actual.scheme==="light dark"));
    assert.equal(actual.text,rgb(colors[scheme].text));
    assert.equal(actual.bg,rgb(colors[scheme].background));
    assert.equal(actual.body,actual.bg);
    assert.ok(ratio(actual.text,actual.bg)>=4.5);
    assert.equal(actual.outlineFits,true);
}