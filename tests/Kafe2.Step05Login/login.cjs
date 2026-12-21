"use strict";
const assert=require("node:assert/strict");
const path=require("node:path");
const readline=require("node:readline");
const {chromium}=require("../../artifacts/ui13-gate01/playwright/node_modules/playwright-core");
const origin="https://localhost",input=readline.createInterface({input:process.stdin,crlfDelay:Infinity});
const iterator=input[Symbol.asyncIterator]();
let channel=Promise.resolve();
function bridge(value){
    const transaction=channel.then(async()=>{
        process.stdout.write("REQ "+JSON.stringify(value)+"\n");
        const line=await iterator.next();
        if(line.done)throw Error("Browser test bridge closed");
        return JSON.parse(line.value);
    });
    channel=transaction.catch(()=>{});
    return transaction;
}
(async()=>{
    const setup=JSON.parse((await iterator.next()).value);
    const browser=await chromium.launch({channel:"chrome",headless:true,args:["--disable-background-networking","--host-resolver-rules=MAP * ~NOTFOUND"]});
    try{
        for(let index=0;index<3;index++){
            const account=setup.accounts[index], width=[390,1366,390][index];
            const ctx=await browser.newContext({viewport:{width,height:900},serviceWorkers:"block"});
            try{
                let operations = 0;
                await ctx.route("**/*",async route=>{
                    const request=route.request(),url=new URL(request.url());
                    const assets=["/marketer/login","/owner/login","/ui13-marketer-operations.js","/admin/login","/ui13-organization.js","/ui13-manager-admission.js","/discovery.css",
                        "/ops-panels.css","/typography.css","/cafe-icon.svg"];
                    if(url.origin!==origin||!(assets.includes(url.pathname)||url.pathname.startsWith("/fonts/")||
                            url.pathname.startsWith("/ui13/organization/")))return route.abort();
                    if(url.pathname==="/ui13/organization/marketer/operations")operations++;
                    const headers=await request.allHeaders();
                    try{
                        const response=await bridge({url:url.pathname+url.search,method:request.method(),
                            body:request.postData(),origin:headers.origin,cookie:headers.cookie});
                        await route.fulfill({status:response.status,headers:response.headers,body:Buffer.from(response.body,"base64")});
                    }catch{await route.abort();}
                });
                const page=await ctx.newPage();page.setDefaultTimeout(7500);
                await page.goto(origin+["/admin/login","/owner/login","/marketer/login"][index]);
                assert.equal(await page.locator("#manager-admission-open").count(),0);
                assert.equal(await page.locator('script[src="/ui13-marketer-operations.js"]').count(),index===2?1:0);
                assert.equal(await page.locator("#marketer-operations").count(),0);
                assert.equal(operations,0);
                await page.locator("#portal-login").fill(account.login);
                await page.locator("#portal-password").fill(account.password);
                await page.locator("#portal-code").fill(account.code);
                await page.locator("#portal-submit").click();
                await page.locator("#portal-account").waitFor();
                const panel=page.locator("#portal-account section[dir=rtl]").filter({hasText:"گزارش فعالیت من"});
                if(index===0)await page.locator("#manager-admission-open").waitFor();
                if(index===1)await page.locator("#portal-branch-links button").first().waitFor();
                if(index<2)assert.equal(await panel.count(),0);
                else {
                    console.log("PASS marketer login");
                    const states=(group,key)=>panel.locator('[data-case-scope="'+group+'"] [data-case-state="'+key+'"]');
                    const assertStates=async(day,delegated="۱")=>{
                        const values=await Promise.all(["pending","approved","rejected","needsChanges","suspended"]
                            .map(key=>states("introduced",key).textContent()));
                        assert.deepEqual(values,({"7":["۰","۱","۰","۰","۰"],"30":["۰","۱","۰","۱","۰"],"90":["۰","۱","۰","۱","۱"]})[day]);
                        assert.equal(await states("assigned","rejected").textContent(),delegated);
                        assert.equal(await states("assigned","approved").textContent(),"۰");
                        assert.equal(await states("assigned","unknown").count(),0);
                    };
                    for(const [day,counts] of [["30","۲۱۱"],["7","۱۱۱"],["90","۳۲۱"]]){
                        const select=panel.locator("select");
                        if(day==="30")assert.equal(await select.inputValue(),day);else await select.selectOption(day);
                        await panel.locator("li").first().waitFor();
                        assert.equal((await panel.locator("li").allTextContents()).map(s=>s.slice(-1)).join(""),counts);
                        await assertStates(day);
                        console.log("PASS period "+day+" with separate current case breakdown");
                    }
                    await panel.getByText(/درآمد و تسویه.*در دسترس نیست/).waitFor();
                    const output=process.env.KAFE2_STEP05_ARTIFACTS||"artifacts/ui13-panels-prep-codex/portal05";
                    await panel.screenshot({path:path.join(output,"case-status-390.png")});
                    assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                    await page.setViewportSize({width:1366,height:900});
                    const select=panel.locator("select");
                    await select.selectOption("30");
                    await panel.locator("li").first().waitFor();
                    assert.equal((await panel.locator("li").allTextContents()).map(s=>s.slice(-1)).join(""),"۲۱۱");
                    assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                    await assertStates("30");
                    await panel.screenshot({path:path.join(output,"case-status-1366.png")});
                    console.log("PASS marketer operations 390 and 1366 with no horizontal scrolling");
                    const emptyStates={pending:0,approved:0,rejected:0,needsChanges:0,suspended:0,unknown:0};
                    await page.route(origin+"/ui13/organization/marketer/operations?days=7",route=>route.fulfill({json:{
                        days:7,fromUtc:"2026-01-01T00:00:00Z",untilUtc:"2026-01-08T00:00:00Z",
                        registrations:{introducedCount:0,currentlyApprovedCount:0,byCaseState:emptyStates},
                        currentAssignments:{assignedCount:1,byCaseState:{...emptyStates,rejected:1}},
                        earnings:{status:"unavailable"},settlement:{status:"unavailable"}
                    }}),{times:1});
                    await select.selectOption("7");
                    await panel.getByText("در این بازه شعبه‌ای معرفی نکرده‌اید.",{exact:true}).waitFor();
                    const assigned=panel.locator('[data-case-scope="assigned"]');
                    await assigned.waitFor();
                    await states("assigned","rejected").waitFor();
                    assert.equal(await states("assigned","rejected").innerText(),"۱");
                    assert.equal((await panel.locator("li").allInnerTexts()).map(s=>s.slice(-1)).join(""),"۰۰۱");
                    console.log("PASS rejected assignment remains visible without introductions in 7 days");
                    await select.selectOption("30");
                    await panel.locator("li").first().waitFor();
                    await assertStates("30");
                    assert.equal((await bridge({race:true})).ok,true);
                    await select.selectOption("7");
                    await panel.locator("li").first().waitFor();
                    await assertStates("7","۰");
                    assert.equal((await panel.locator("li").allTextContents()).map(s=>s.slice(-1)).join(""),"۱۱۰");
                    console.log("PASS revoked delegation disappears on refresh while introduced counts remain");
                }
                await page.locator("#portal-logout").click();
                await page.locator("#portal-form").waitFor();
                assert.equal(await panel.count(),0);
                assert.equal(await page.locator("#manager-admission-open").count(),0);
                assert.equal(await page.locator("#portal-branch-links button").count(),0);
                if(index<2)assert.equal(operations,0);
                await page.reload();
                await page.locator("#portal-form").waitFor();
                assert.equal(await page.locator("#marketer-operations").count(),0);
                console.log("PASS "+["manager","owner","marketer"][index]+" login view logout");
            }finally{await ctx.close();}
        }
    }finally{await browser.close();input.close();process.stdin.pause();}
})().catch(err=>{console.error("Step05 "+err.message.split("\n")[0]);process.exitCode=1;});
