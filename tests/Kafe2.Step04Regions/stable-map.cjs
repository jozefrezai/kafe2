"use strict";
const assert=require("node:assert/strict"),path=require("node:path");
const { chromium }=require(process.env.UI13_PLAYWRIGHT_PATH||"../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const lines=require("node:readline").createInterface({input:process.stdin});
const input=lines[Symbol.asyncIterator]();
const origin="https://localhost",output=process.argv[2];
if(!output)throw Error("Evidence directory is required");

(async()=>{
    const options=JSON.parse((await input.next()).value);
    const width=options.scope==="global"?1366:390;
    const browser=await chromium.launch({channel:"chrome",headless:true,args:["--disable-background-networking","--host-resolver-rules=MAP * ~NOTFOUND"]});
    try{
        const page=await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"});
        page.setDefaultTimeout(7500);
        let queue=Promise.resolve(), assetRequests=0, externalRequests=0;
        page.on("request",r=>{if(new URL(r.url()).pathname==="/maps/bushehr-streets.json")assetRequests++;});
        await page.route("**/*",route=>{
            const req=route.request(), url=new URL(req.url());
            if(url.origin!==origin){externalRequests++;return route.abort();}
            if(req.method()!=="GET")assert.equal(req.headers().origin,origin);
            return queue=queue.then(async()=>{
                console.log(JSON.stringify({path:url.pathname+url.search,method:req.method(),body:req.postData()}));
                const r=JSON.parse((await input.next()).value);
                const headers=r.csp?{"Content-Security-Policy":r.csp}:{};
                if(r.createCity)headers["X-Kafe2-City-Create"]=r.createCity;
                await route.fulfill({status:r.status,headers,contentType:r.type||"text/plain",body:Buffer.from(r.body,"base64")});
            });
        });
        await page.goto(origin+"/admin/login");
        await page.locator("#portal-login").fill(options.login);
        await page.locator("#portal-password").fill(options.password);
        await page.locator("#portal-code").fill(options.code);
        await page.locator("#portal-submit").click();
        await page.locator("#manager-region-toggle").click();
        const city=page.locator("#manager-neighborhood-city");
        const form=page.locator("#manager-neighborhood-create"),manual=page.locator("#manager-neighborhood-manual");
        const open=page.locator("#manager-neighborhood-pick"),hint=page.locator("#manager-neighborhood-map-hint");
        const dialog=page.locator("#manager-neighborhood-dialog"),host=page.locator("#manager-neighborhood-map");
        const choose=async name=>{
            const result=page.waitForResponse(r=>r.request().method()==="GET"&&new URL(r.url()).pathname.endsWith("/neighborhoods"));
            await city.selectOption({label:name});
            const response=await result;
            assert.equal(response.status(),200);
            await form.waitFor();
            return response.json();
        };
        if(options.scope==="regional")assert.equal(await city.locator("option").filter({hasText:"City C"}).count(),0);
        const wrong=await choose("بوشهر");
        assert.equal(wrong.offlineMapMode,"manual");
        assert.equal(await manual.isVisible(),true);
        assert.equal(await open.isVisible(),false);
        assert.equal(await hint.isVisible(),true);
        assert.equal(assetRequests,0,"a misleading display name cannot load the Bushehr asset");
        const verified=await choose("Verified Pilot");
        assert.equal(verified.offlineMapMode,"configuredCity");
        assert.equal(await open.isVisible(),true);
        assert.equal(await manual.isVisible(),false);
        assert.equal(await hint.isVisible(),false);
        assert.equal(assetRequests,0,"bundled map asset loads only when requested");
        const fail=route=>route.fulfill({status:404,body:""});
        await page.route("**/maps/bushehr-streets.json",fail);
        await open.click();
        await host.getByRole("status").filter({hasText:"نقشه در دسترس نیست"}).waitFor();
        assert.equal(await host.locator("svg").count(),0);
        await host.getByLabel("عرض جغرافیایی").fill("28.971");
        await host.getByLabel("طول جغرافیایی").fill("50.8373");
        await host.getByRole("button",{name:"انتخاب مختصات دستی"}).click();
        assert.equal(await page.locator("#manager-neighborhood-apply").isEnabled(),true);
        await page.locator("#manager-neighborhood-cancel").click();
        assert.equal(await dialog.isVisible(),false);
        assert.equal(await page.locator("#manager-neighborhood-save").isEnabled(),false);
        await page.unroute("**/maps/bushehr-streets.json",fail);
        await open.click();
        await host.locator("svg").waitFor();
        assert.equal(assetRequests,2);
        await page.screenshot({path:path.join(output,"stable-map-"+width+".png")});
        await page.locator("#manager-neighborhood-cancel").click();
        assert.equal((await choose("بوشهر")).offlineMapMode,"manual");
        assert.equal(await open.isVisible(),false);
        assert.equal(await page.locator("#manager-neighborhood-save").isEnabled(),false);
        assert.equal(assetRequests,2,"switching to other city never asks for Bushehr geography");
        assert.equal(externalRequests,0,"the map uses no external asset or network service");
        console.error("PASS Chrome",width,"verified GUID survives rename, misleading city manual, missing asset fallback, same origin only");
    }finally{await browser.close();lines.close();process.stdin.pause();}
})().catch(err=>{console.error(err.stack);process.exitCode=1;});
