"use strict";
const {chromium}=require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const assert=require("node:assert/strict");
const fs=require("node:fs");
const read=name=>fs.readFileSync("src/Kafe2.Web/wwwroot/"+name,"utf8");
const origin="https://localhost";
(async()=>{
    const browser=await chromium.launch(process.env.CHROMIUM_PATH ? {executablePath:process.env.CHROMIUM_PATH,headless:true} : {channel:"chrome",headless:true});
    try{
        const page=await browser.newPage({viewport:{width:390,height:844},serviceWorkers:"block"});
        page.setDefaultTimeout(8000);
        let role="unknown", responseMode="role", sent=0, valid=true, escaped=false;
        await page.route("**/*",route=>{
            const request=route.request(), url=new URL(request.url()), path=url.pathname;
            if(url.origin!==origin){escaped=true;return route.abort();}
            const html=body=>route.fulfill({contentType:"text/html; charset=utf-8",body});
            if(path==="/")return html(read("index.html"));
            if(path==="/api/discovery")return route.fulfill({json:{preview:false,offers:[]}});
            if(path==="/street-map.js")return route.fulfill({contentType:"application/javascript",body:"window.KafeStreetMap={streets:async()=>{}};"});
            if(path==="/enter")return html(read("ui13-enter.html").replace('data-ready="false"','data-ready="true"'));
            if(["/discovery.js","/ui13-enter.js","/discovery.css","/ui13-enter.css","/typography.css","/ops-panels.css"].includes(path))
                return route.fulfill({contentType:path.endsWith(".js")?"application/javascript":"text/css",body:read(path.slice(1))});
            if(path==="/ui13/organization/signin"){
                const data=request.postDataJSON();
                sent++;
                valid=valid && request.method()==="POST" && data.code==="123456" && !("role" in data);
                if(responseMode==="limit")return route.fulfill({status:429});
                if(responseMode==="offline")return route.abort("failed");
                return route.fulfill({json:{role}});
            }
            if(["/admin/login","/marketer/login","/owner/login","/login"].includes(path))return html("<p>fixture</p>");
            return route.abort();
        });
        await page.goto(origin+"/");
        const entry=page.locator(".map-filters a[href='/enter']");
        await entry.waitFor();
        assert.equal(await page.locator("a[href='/enter']").count(),1);
        assert.ok(await entry.evaluate(a=>getComputedStyle(a).pointerEvents==="auto"&&a.getBoundingClientRect().height>=44));
        await entry.focus();
        await page.keyboard.press("Enter");
        await page.waitForURL(origin+"/enter");
        assert.ok(await page.evaluate(()=>document.dir==="rtl" && document.documentElement.scrollWidth<=innerWidth));
        const customer=page.getByRole("link",{name:/ورود مشتری/});
        await customer.focus();
        await page.keyboard.press("Enter");
        await page.waitForURL(origin+"/login");
        assert.equal(sent,0);
        for(const [returned,target] of [["https://invalid.example",null],["manager","/admin/login"],["owner","/owner/login"],["marketer","/marketer/login"]]){
            role=returned;
            await page.goto(origin+"/enter");
            await page.locator("#login").fill("synthetic");
            await page.keyboard.press("Tab");
            await page.keyboard.insertText(require("node:crypto").randomUUID());
            await page.keyboard.press("Tab");
            await page.keyboard.insertText("۱۲۳۴۵۶");
            await page.keyboard.press("Enter");
            if(target)await page.waitForURL(origin+target);
            else{
                await page.getByText(/ورود انجام نشد/).waitFor();
                assert.equal(page.url(),origin+"/enter");
            }
        }
        assert.ok(valid && !escaped && sent===4);
        console.log("PASS shared entry mobile keyboard, OTP link and fixed destinations");
        for(const [mode,expected] of [["limit","کمی صبر کنید"],["offline","ارتباط برقرار نشد"]]){
            responseMode=mode;
            const before=sent;
            await page.goto(origin+"/enter");
            await page.locator("#login").fill("synthetic");
            await page.locator("#password").fill(require("node:crypto").randomUUID());
            await page.locator("#code").fill("۱۲۳۴۵۶");
            await page.locator("form button").click();
            await page.getByText(expected,{exact:false}).waitFor();
            assert.equal(page.url(),origin+"/enter");
            assert.equal(await page.locator("#password").inputValue(),"");
            assert.equal(await page.locator("#code").inputValue(),"");
            assert.ok(await page.locator("form button").isEnabled());
            assert.ok(await page.locator("#password").evaluate(el=>document.activeElement===el));
            assert.equal(sent,before+1);
            console.log("PASS shared entry "+mode+" clears proof and allows explicit retry");
        }
        assert.ok(valid && !escaped && sent===6);
    }finally{await browser.close();}
})().catch(error=>{const line=String(error.stack).match(/entry\.cjs:(\d+):\d+/)?.[1]??"unknown";console.error("Shared entry browser check failed at line "+line);process.exitCode=1;});
