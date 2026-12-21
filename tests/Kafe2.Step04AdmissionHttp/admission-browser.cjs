"use strict";
const assert=require("node:assert/strict");
const readline=require("node:readline");
const {chromium}=require(process.env.UI13_PLAYWRIGHT_PATH||"../../artifacts/ui13-gate01/playwright/node_modules/playwright-core");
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
    const browser=await chromium.launch({channel:"chrome",headless:true});
    try{
        for(let index=0;index<2;index++){
            const account=setup.accounts[index], width=[390,1366][index];
            const ctx=await browser.newContext({viewport:{width,height:900},serviceWorkers:"block"});
            try{
                let deliverOldSearch, oldSearchArrived, oldSearchSettled;
                let deliverRefund, oldRefundArrived, oldRefundSettled;
                const routeLocal=async route=>{
                    const request=route.request(),url=new URL(request.url());
                    const assets=["/admin/login","/ui13-organization.js","/ui13-manager-admission.js","/ui13-manager-ratings.js","/ui13-manager-no-show-refunds.js","/ui13-manager-invoice-disputes.js","/ui13-manager-map-readiness.js","/ui13-manager-commission-tiers.js","/discovery.css",
                        "/ops-panels.css","/typography.css","/cafe-icon.svg"];
                    const appearanceReads=["/owner/login","/ui13-brand.js","/ui13-manager-appearance.js","/ui13/appearance/manager","/ui13/appearance/owner"];
                    if(url.origin!==origin||!(assets.includes(url.pathname)||(request.method()==="GET"&&appearanceReads.includes(url.pathname))||url.pathname.startsWith("/fonts/")||
                            url.pathname.startsWith("/ui13/organization/manager/")))return route.abort();
                    const headers=await request.allHeaders();
                    try{
                        const response=await bridge({url:url.pathname+url.search,method:request.method(),
                            body:request.postData(),origin:headers.origin,cookie:headers.cookie});
                        if(url.pathname.endsWith("/commission-tiers")&&url.searchParams.get("q")==="Commission 001"&&oldSearchArrived){
                            await new Promise(resolve=>{deliverOldSearch=resolve;oldSearchArrived();});
                            try{await route.fulfill({status:response.status,headers:response.headers,body:Buffer.from(response.body,"base64")});}
                            catch{/* The browser may already have aborted. */}
                            finally{oldSearchSettled();}
                        }else if(url.pathname.endsWith("/no-show-refunds")&&url.searchParams.get("q")==="Synthetic"&&oldRefundArrived){
                            await new Promise(resolve=>{deliverRefund=resolve;oldRefundArrived();});
                            try{await route.fulfill({status:response.status,headers:response.headers,body:Buffer.from(response.body,"base64")});}
                            catch{/* The browser may already have aborted. */}
                            finally{oldRefundSettled();}
                        }else await route.fulfill({status:response.status,headers:response.headers,body:Buffer.from(response.body,"base64")});
                    }catch{await route.abort();}
                };
                await ctx.route("**/*",routeLocal);
                const page=await ctx.newPage();page.setDefaultTimeout(7500);
                await page.goto(origin+"/admin/login");
                assert.equal(await page.locator("#manager-admission-open").count(),0);
                assert.equal(await page.locator("#manager-offer-queue-open").count(),0);
                assert.equal(await page.locator("#manager-ratings-open").count(),0);
                assert.equal(await page.locator("#manager-no-show-refunds-open").count(),0);
                assert.equal(await page.locator("#manager-invoice-disputes-open").count(),0);
                assert.equal(await page.locator("#manager-map-readiness-open").count(),0);
                await page.locator("#portal-login").fill(account.login);
                await page.locator("#portal-password").fill(account.password);
                await page.locator("#portal-code").fill(account.code);
                await page.locator("#portal-submit").click();
                const mapNav=page.locator("#manager-map-readiness-open");
                const mapRows=page.locator("#manager-map-readiness-rows");
                await mapNav.click();
                const mapBranch=index===0?"Synthetic branch A":"Synthetic branch B";
                const mapState=index===0?"موقعیت تأییدشده":"در انتظار بررسی موقعیت";
                const validity=index===0?"مقادیر مختصات معتبر است.":"مختصات ثبت نشده یا نامعتبر است.";
                await mapRows.getByText(mapBranch,{exact:true}).waitFor();
                await mapRows.getByText(mapState,{exact:true}).waitFor();
                await mapRows.getByText(validity,{exact:true}).waitFor();
                assert.deepEqual(await mapRows.locator("strong").allTextContents(),[mapBranch]);
                assert.equal(await mapRows.locator("form, button").count(),0);
                const mapQuery=page.locator("#manager-map-readiness-query"),mapApply=page.locator("#manager-map-readiness-apply");
                const otherMapBranch=index===0?"Synthetic branch B":"Synthetic branch A";
                for(const q of [mapBranch,otherMapBranch,mapBranch]){
                    await mapQuery.fill(q);
                    const response=page.waitForResponse(r=>r.request().method()==="GET"&&new URL(r.url()).searchParams.get("q")===q);
                    if(q===mapBranch)await mapQuery.press("Enter");else await mapApply.click();
                    assert.equal((await response).status(),200);
                    if(q===mapBranch)await mapRows.getByText(mapBranch,{exact:true}).waitFor();
                    else await page.locator("#manager-map-readiness-status").getByText("شعبه‌ای با این نام در محدودهٔ حساب پیدا نشد.",{exact:true}).waitFor();
                    assert.equal(await mapRows.locator("li").count(),q===mapBranch?1:0);
                    assert.equal(await mapRows.locator("form, button").count(),0);
                }
                assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                assert.equal((await bridge({visibility:index===0?"revoke-map-mobile":"revoke-map-desktop"})).ok,true);
                await page.locator("#manager-map-readiness-refresh").click();
                await mapNav.waitFor({state:"detached"});
                assert.equal(await mapRows.count(),0);
                assert.equal(await page.locator("#portal-logout").evaluate(el=>el===document.activeElement),true);
                assert.equal(await page.locator("#manager-invoice-disputes-open").isVisible(),true);
                console.log("PASS manager browser via TestServer "+width+" location-readiness no raw location, scope and live revocation");
                if(setup.mapOnly){
                    await page.locator("#portal-logout").click();
                    await page.locator("#portal-form").waitFor();
                    assert.equal(await mapNav.count(),0);
                    continue;
                }
                const commissionNav=page.locator("#manager-commission-tiers-open");
                const commission=page.locator("#manager-commission-tiers-panel");
                await commissionNav.waitFor();
                await commissionNav.click();
                const choice=commission.locator("#manager-commission-tiers-branch");
                await choice.locator("option").nth(1).waitFor({state:"attached"});
                assert.equal(await choice.inputValue(),"");
                assert.equal(await choice.locator("option").count(),2);
                assert.equal(await commission.locator("table").isVisible(),false);
                const branchLabel=index===0?"Synthetic branch A":"Synthetic branch B";
                assert.equal(await choice.locator("option").nth(1).textContent(),branchLabel);
                await choice.selectOption({label:branchLabel});
                if(index===0){
                    await commission.getByText("۸٫۷۵٪",{exact:true}).waitFor();
                    assert.equal(await commission.locator("tbody tr").count(),2);
                    assert.equal(await commission.getByText("بدون سقف",{exact:true}).count(),1);
                    assert.equal(await commission.getByText("۰٪",{exact:true}).count(),1);
                }else{
                    await commission.getByText("در این لحظه پلکان فعالی تنظیم نشده است.",{exact:true}).waitFor();
                    assert.equal(await commission.locator("table").isVisible(),false);
                }
                assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                await commissionNav.click();
                console.log("PASS manager browser via TestServer "+width+" commission explicitly selected configured or unconfigured branch");
                assert.equal((await bridge({visibility:"seed-commission-search"})).ok,true);
                await commissionNav.click();
                const search=commission.locator("#manager-commission-tiers-search");
                const searchNote=commission.locator("#manager-commission-tiers-note");
                assert.equal(await commission.evaluate(el=>getComputedStyle(el).direction),"rtl");
                assert.equal(await search.evaluate(el=>el.labels[0].htmlFor),await search.getAttribute("id"));
                await choice.locator("option").nth(index===0?100:1).waitFor({state:"attached"});
                assert.equal(await choice.getByText("ZZ Commission 101 Target",{exact:true}).count(),0);
                assert.equal(await choice.locator("option").count(),index===0?101:2);
                const started=new Promise(resolve=>{oldSearchArrived=resolve;});
                const settled=new Promise(resolve=>{oldSearchSettled=resolve;});
                await search.fill("Commission 001");
                await search.press("Enter");
                await started;
                await search.fill("101 Target");
                deliverOldSearch();
                await settled;
                assert.equal(await choice.locator("option").count(),0);
                assert.equal(await choice.isDisabled(),true);
                assert.equal(await commission.locator("table").isVisible(),false);
                if(index===0)await search.press("Enter");else await commission.locator("form button").click();
                if(index===0){
                    await choice.getByText("ZZ Commission 101 Target",{exact:true}).waitFor({state:"attached"});
                    assert.equal(await choice.locator("option").count(),2);
                    assert.equal(await choice.inputValue(),"");
                    await choice.selectOption({label:"ZZ Commission 101 Target"});
                    await commission.getByText("در این لحظه پلکان فعالی تنظیم نشده است.",{exact:true}).waitFor();
                }else {
                    await searchNote.filter({hasText:"پیدا نشد"}).waitFor();
                    assert.equal(await choice.locator("option").count(),1);
                }
                assert.equal(await choice.getByText(/Outside/).count(),0);
                assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                await commissionNav.click();
                assert.equal((await bridge({visibility:"clear-commission-search"})).ok,true);
                console.log("PASS manager browser via TestServer "+width+" commission selector scoped search with keyboard and stale response discard");
                const disputeNav=page.locator("#manager-invoice-disputes-open");
                const disputeRows=page.locator("#manager-invoice-disputes-rows");
                await disputeNav.click();
                const expectedDisputeStatus=index===0?["در انتظار رسیدگی روی فاکتور جاری","وضعیت پرونده نیازمند بررسی است"]:["رسیدگی‌شده","اعتراض رد شده"];
                for(const label of expectedDisputeStatus)await disputeRows.getByText(label,{exact:true}).waitFor();
                const expectedDisputeBranch=index===0?"Synthetic branch A":"Synthetic branch B";
                assert.deepEqual(await disputeRows.locator("strong").allTextContents(),[expectedDisputeBranch,expectedDisputeBranch]);
                assert.equal(await disputeRows.getByText(/Synthetic private dispute/).count(),0);
                assert.equal(await page.locator("#manager-invoice-disputes-panel form[role=search]").count(),1);
                assert.equal(await page.locator("#manager-invoice-disputes-panel form[method=post]").count(),0);
                const disputeFilter=page.locator("#manager-invoice-disputes-filter");
                assert.equal(await disputeFilter.inputValue(),"");
                const restricted=index===0?"pending":"resolved";
                await disputeFilter.focus();
                await disputeFilter.press("Home");
                for(let step=0;step<(index===0?1:3);step++)await disputeFilter.press("ArrowDown");
                assert.equal(await disputeFilter.inputValue(),restricted);
                await disputeRows.getByText(expectedDisputeStatus[0],{exact:true}).waitFor();
                assert.equal(await disputeRows.locator("li").count(),1);
                await disputeFilter.selectOption(index===0?"resolved":"pending");
                await page.getByText("اعتراضی با این وضعیت در محدودهٔ این حساب ثبت نشده است.",{exact:true}).waitFor();
                assert.equal(await disputeRows.locator("li").count(),0);
                await disputeFilter.selectOption(restricted);
                await disputeRows.getByText(expectedDisputeStatus[0],{exact:true}).waitFor();
                const disputeSearch=page.locator("#manager-invoice-disputes-query");
                const searchResponse=()=>page.waitForResponse(r=>new URL(r.url()).pathname.endsWith("/invoice-disputes")&&new URL(r.url()).searchParams.has("q"));
                await disputeSearch.fill(index===0?"Synthetic branch B":"Synthetic branch A");
                assert.equal(await disputeRows.locator("li").count(),0);
                const deniedSearch=searchResponse();
                await disputeSearch.press("Enter");
                assert.equal((await deniedSearch).status(),200);
                await page.getByText("اعتراضی با این فیلتر در محدودهٔ این حساب پیدا نشد.",{exact:true}).waitFor();
                await disputeSearch.fill(expectedDisputeBranch);
                const matchedSearch=searchResponse();
                await page.locator("#manager-invoice-disputes-apply").click();
                const matchRequest=await matchedSearch;
                assert.deepEqual(Object.fromEntries(new URL(matchRequest.url()).searchParams),{status:restricted,q:expectedDisputeBranch});
                await disputeRows.getByText(expectedDisputeStatus[0],{exact:true}).waitFor();
                assert.equal(await disputeRows.locator("li").count(),1);
                assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                const disputeFrom=page.locator("#manager-invoice-disputes-from");
                const disputeThrough=page.locator("#manager-invoice-disputes-through");
                await disputeFrom.fill("۱۴۰۰/۰۱/۱۲");
                await disputeFrom.press("Enter");
                await page.getByText("برای فیلتر تاریخ، هر دو تاریخ شمسی را مانند ۱۴۰۵/۰۱/۰۱ وارد کنید.",{exact:true}).waitFor();
                await disputeThrough.fill("۱۴۰۰/۰۱/۱۲");
                const datedSearch=page.waitForResponse(r=>new URL(r.url()).pathname.endsWith("/invoice-disputes")&&new URL(r.url()).searchParams.has("from"));
                await disputeThrough.press("Enter");
                assert.equal((await datedSearch).status(),200);
                await page.getByText("اعتراضی با این فیلتر در محدودهٔ این حساب پیدا نشد.",{exact:true}).waitFor();
                assert.equal(await disputeRows.locator("li").count(),0);
                console.log("PASS manager browser via TestServer "+width+" invoice dispute Persian dates, keyboard and same-status scope");
                await disputeFrom.fill("");
                await disputeThrough.fill("");
                assert.equal((await bridge({visibility:index===0?"revoke-disputes-mobile":"revoke-disputes-desktop"})).ok,true);
                await page.locator("#manager-invoice-disputes-refresh").click();
                await disputeNav.waitFor({state:"detached"});
                assert.equal(await disputeRows.count(),0);
                assert.equal(await page.locator("#portal-logout").evaluate(el=>el===document.activeElement),true);
                console.log("PASS manager browser via TestServer "+width+" invoice disputes read only, active/history state, scope and live revocation");
                const refundNav=page.locator("#manager-no-show-refunds-open");
                const refundRows=page.locator("#manager-no-show-refunds-rows");
                await refundNav.click();
                const expectedRefundBranch=index===0?"Synthetic branch A":"Synthetic branch B";
                const expectedRefundState=index===0?"در انتظار رسیدگی":"تأییدشده";
                await refundRows.getByText(expectedRefundBranch,{exact:true}).waitFor();
                await refundRows.getByText(expectedRefundState,{exact:true}).waitFor();
                assert.equal(await refundRows.getByRole("listitem").count(),1);
                assert.equal(await refundRows.getByText(/Synthetic secret/).count(),0);
                const refundSearch=page.getByLabel("نام شعبه",{exact:true});
                const refundFilter=page.getByLabel("وضعیت درخواست",{exact:true});
                const refundApply=page.locator("#manager-no-show-refunds-apply");
                const refundStatus=page.locator("#manager-no-show-refunds-status");
                assert.equal(await refundRows.locator("form,button,input").count(),0);
                assert.equal(await refundSearch.evaluate(el=>el.labels[0].htmlFor),await refundSearch.getAttribute("id"));
                await refundFilter.selectOption(index===0?"pending":"accepted");
                const waitOldRefund=new Promise(resolve=>{oldRefundArrived=resolve;});
                const waitRefundSettlement=new Promise(resolve=>{oldRefundSettled=resolve;});
                await refundSearch.fill("Synthetic");
                await refundSearch.press("Enter");
                await waitOldRefund;
                await refundSearch.fill(index===0?"branch B":"branch A");
                deliverRefund();await waitRefundSettlement;
                assert.equal(await refundRows.getByRole("listitem").count(),0);
                assert.match(await refundStatus.textContent(),/فیلتر را اعمال کنید/);
                await refundApply.click();
                await refundStatus.getByText("درخواستی با این فیلتر در محدودهٔ حساب پیدا نشد.").waitFor();
                assert.equal(await refundRows.getByRole("listitem").count(),0);
                await refundSearch.fill(expectedRefundBranch);
                await refundSearch.press("Enter");
                await refundRows.getByText(expectedRefundBranch,{exact:true}).waitFor();
                assert.equal(await refundRows.getByRole("listitem").count(),1);
                assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                const date = await page.evaluate(async () => {
                    const response = await fetch('/ui13/organization/manager/no-show-refunds');
                    const rows = (await response.json()).cases;
                    const parts = new Intl.DateTimeFormat("en-u-ca-persian-nu-latn",{timeZone:"Asia/Tehran",year:"numeric",month:"2-digit",day:"2-digit"}).formatToParts(new Date(rows[0].openedUtc));
                    return ["year","month","day"].map(type=>parts.find(p=>p.type===type).value).join("/");
                });
                const refundFrom=page.locator("#manager-no-show-refunds-from");
                const refundThrough=page.locator("#manager-no-show-refunds-through");
                await refundFrom.fill(date);
                await refundFrom.press("Enter");
                await refundStatus.getByText(/هر دو تاریخ شمسی/).waitFor();
                await refundThrough.fill(date.replace(/[0-9]/g,x=>"۰۱۲۳۴۵۶۷۸۹"[Number(x)]));
                await refundThrough.press("Enter");
                await refundRows.getByText(expectedRefundBranch,{exact:true}).waitFor();
                assert.equal(await refundRows.getByRole("listitem").count(),1);
                await refundThrough.fill("۱۴۰۰/۰۱/۰۱");
                await refundThrough.press("Enter");
                await refundStatus.getByText("بازهٔ تاریخ ثبت معتبر نیست.").waitFor();
                assert.equal(await refundRows.getByRole("listitem").count(),0);
                await refundFrom.fill("");
                await refundThrough.fill("");
                assert.equal((await bridge({visibility:index===0?"revoke-refunds-mobile":"revoke-refunds-desktop"})).ok,true);
                await page.locator("#manager-no-show-refunds-refresh").click();
                await refundNav.waitFor({state:"detached"});
                assert.equal(await refundRows.count(),0);
                assert.equal(await page.locator("#portal-logout").evaluate(el=>el===document.activeElement),true);
                console.log("PASS manager browser via TestServer "+width+" no-show refunds filtered, keyboard/stale response and live revocation");
                const ratingNav=page.locator("#manager-ratings-open");
                const ratingSelect=page.locator("#manager-ratings-branch");
                await ratingNav.click();
                const branch=index===0?"Synthetic branch A":"Synthetic branch B";
                const label=index===0?"<b>Synthetic private A</b>":"<i>Synthetic private B</i>";
                await ratingSelect.selectOption({label:branch});
                assert.equal(await ratingSelect.locator('option:not([value=""])').count(),1);
                const ratingRows=page.locator("#manager-ratings-rows");
                await ratingRows.getByText(label,{exact:true}).waitFor();
                assert.equal(await ratingRows.locator("b,i").count(),0);
                assert.equal(await ratingRows.getByText(/Synthetic private/).count(),1);
                const starFilter=page.locator("#manager-ratings-stars");
                await starFilter.selectOption(index===0?"2":"4");
                await page.locator("#manager-ratings-status").getByText("ارزیابی‌ای با این تعداد ستاره پیدا نشد.",{exact:true}).waitFor();
                assert.equal(await ratingRows.locator("li").count(),0);
                await starFilter.selectOption(index===0?"4":"2");
                await ratingRows.getByText(label,{exact:true}).waitFor();
                assert.equal(await ratingRows.locator("li").count(),1);
                assert.equal((await bridge({visibility:index===0?"revoke-ratings-mobile":"revoke-ratings-desktop"})).ok,true);
                await page.locator("#manager-ratings-refresh").click();
                await ratingNav.waitFor({state:"detached"});
                assert.equal(await ratingRows.count(),0);
                assert.equal(await page.locator("#portal-logout").evaluate(el=>el===document.activeElement),true);
                console.log("PASS manager browser via TestServer "+width+" private scoped ratings, plain text, isolated branch and live revocation");
                const queue=page.locator("#manager-admission-queue");
                const nav=page.locator("#manager-admission-open");
                const notice=page.locator("#manager-admission-status");
                const decision=page.locator("#manager-admission-action");
                const reason=page.locator("#manager-admission-reason");
                const offerQueue=page.locator("#manager-offer-queue-open");
                const offerRows=page.locator("#manager-offer-queue-rows");
                await offerQueue.click();
                await offerRows.getByText("Synthetic branch A").waitFor();
                assert.equal(await offerRows.getByRole("listitem").count(),1);
                assert.equal(await offerRows.getByText("Synthetic branch B").count(),0);
                assert.match(await offerRows.textContent(),/۱۵٫۴۵/);
                assert.match(await offerRows.textContent(),/۲۰:۳۰ تا ۰۱:۳۰ روز بعد/);
                const offerApprove=offerRows.locator(".manager-offer-approve-form");
                const offerReject=offerRows.locator(".manager-offer-reject-form");
                assert.equal(await offerApprove.count(),1);
                assert.equal(await offerReject.count(),1);
                const approveButton=offerApprove.getByRole("button");
                assert.ok(await approveButton.isDisabled());
                await offerApprove.getByRole("checkbox").check();
                assert.ok(await approveButton.isEnabled());
                assert.ok(await offerReject.getByRole("button").isDisabled());
                await approveButton.click();
                await page.locator("#manager-offer-queue-panel [role=status]").filter({hasText:"پیشنهاد تأیید شد"}).waitFor();
                await offerRows.getByRole("listitem").waitFor({state:"detached"});
                assert.equal((await bridge({visibility:index===0?"check-offer-approved-mobile":"check-offer-approved-desktop"})).ok,true);
                await offerQueue.click();
                const approvedQueue=page.locator("#manager-approved-offer-queue-open");
                const approvedRows=page.locator("#manager-approved-offer-queue-rows");
                await approvedQueue.click();
                const selectedOffer=approvedRows.getByRole("listitem").filter({hasText:/۱۷٪/});
                const unaffectedOffer=approvedRows.getByRole("listitem").filter({hasText:/۱۵٪/});
                await selectedOffer.getByText("Synthetic branch A").waitFor();
                const newlyApproved=approvedRows.getByRole("listitem").filter({hasText:/۱۵٫۴۵/});
                assert.equal(await approvedRows.getByRole("listitem").count(),3);
                await newlyApproved.getByRole("checkbox").check();
                await newlyApproved.getByRole("button").click();
                await newlyApproved.waitFor({state:"detached"});
                const stopOffer=selectedOffer.locator("form");
                const stopButton=stopOffer.getByRole("button");
                assert.ok(await stopButton.isDisabled());
                await stopOffer.getByRole("checkbox").check();
                await stopButton.click();
                await page.locator("#manager-approved-offer-queue-panel [role=status]").filter({hasText:"برای خرید جدید متوقف شد"}).waitFor();
                await selectedOffer.waitFor({state:"detached"});
                assert.equal(await unaffectedOffer.count(),1,"unselected approved-offer row stays visible");
                assert.equal((await bridge({visibility:index===0?"check-offer-stopped-mobile":"check-offer-stopped-desktop"})).ok,true);
                await approvedQueue.click();
                console.log("PASS manager browser via TestServer "+width+" separate approved-offer list and audited stop for new purchases");
                const verifyOfferRevocation=async()=>{
                    await offerQueue.click();
                    await offerRows.getByText("Synthetic branch A").waitFor();
                    assert.equal((await bridge({visibility:index===0?"revoke-offer-mobile":"revoke-offer-desktop"})).ok,true);
                    await page.locator("#manager-offer-queue-refresh").click();
                    await offerQueue.waitFor({state:"detached"});
                    assert.equal(await offerRows.count(),0);
                    await approvedQueue.click();
                    await approvedQueue.waitFor({state:"detached"});
                    assert.equal(await approvedRows.count(),0);
                    assert.equal(await page.locator("#portal-logout").evaluate(el=>el===document.activeElement),true);
                    assert.equal(await page.locator("#manager-appearance-open").isVisible(),true);
                    console.log("PASS manager browser via TestServer "+width+" scoped offer queue, exact discount/overnight slot, audited approval, independent revocation");
                };
                if(setup.offerOnly){
                    await verifyOfferRevocation();
                    await nav.waitFor();
                    await page.locator("#portal-logout").click();
                    await page.locator("#portal-form").waitFor();
                    assert.equal(await offerQueue.count(),0);
                    continue;
                }
                await nav.click();
                await queue.getByRole("button",{name:/Synthetic branch A/}).click();
                await decision.waitFor();
                assert.equal(await queue.getByRole("button").count(),1);
                assert.equal(await queue.getByText("Synthetic branch B").count(),0);
                assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                const commit=async(action,cause)=>{
                    await decision.selectOption(action);await reason.selectOption(cause);
                    await page.locator("#manager-admission-confirm").check();
                    await page.locator("#manager-admission-submit").click();
                };
                if(index===0){
                    await bridge({race:true});
                    await commit("reject","business-information");
                    await notice.filter({hasText:"پرونده پیش از ثبت تغییر کرده است"}).waitFor();
                    await page.locator("#manager-admission-detail").getByText(/وضعیت پرونده: نیازمند اصلاح/).waitFor();
                }else{
                    await commit("request-corrections","existing-evidence");
                    await notice.filter({hasText:"تصمیم ثبت شد"}).waitFor();
                }
                await commit("approve","requirements-verified");
                await notice.filter({hasText:"تصمیم ثبت شد"}).waitFor();
                await page.locator("#manager-admission-detail").getByText(/وضعیت پرونده: تأیید شده/).waitFor();
                await commit("reject","business-information");
                await page.locator("#manager-admission-detail").getByText(/وضعیت پرونده: رد شده/).waitFor();
                assert.equal((await bridge({visibility:"rejected"})).ok,true);
                await commit("approve","requirements-verified");
                await page.locator("#manager-admission-detail").getByText(/وضعیت پرونده: تأیید شده/).waitFor();
                assert.equal((await bridge({visibility:"accepted"})).ok,true);
                await commit("suspend","temporary-review");
                await decision.locator("option[value=resume]").waitFor({state:"attached"});
                assert.equal((await bridge({visibility:"suspended"})).ok,true);
                await commit("resume","operations-resumed");
                await decision.locator("option[value=suspend]").waitFor({state:"attached"});
                assert.equal((await bridge({visibility:"accepted"})).ok,true);
                await page.locator("#manager-admission-refresh").click();
                await page.locator("#manager-admission-detail").getByText(/وضعیت پرونده: تأیید شده/).waitFor();
                const appearance=page.locator("#manager-appearance-open");
                const surface=page.locator("#manager-appearance-surface");
                const palette=page.locator("#manager-appearance-palette");
                const readability=page.locator("#manager-appearance-readability");
                const sample=page.locator("#manager-appearance-sample");
                const status=page.locator("#manager-appearance-status");
                const ownerContext=await browser.newContext({viewport:{width,height:900},serviceWorkers:"block"});
                try{
                    await ownerContext.route("**/*",routeLocal);
                    const ownerPage=await ownerContext.newPage();ownerPage.setDefaultTimeout(7500);
                    const ownerShows=async (expected,preset="standard")=>{
                        await ownerPage.goto(origin+"/owner/login");
                        await ownerPage.locator('#portal-form').waitFor();
                        await ownerPage.locator('html[data-brand-palette="'+expected+'"][data-brand-readability="'+preset+'"]').waitFor({state:"attached"});
                        for (const scheme of ["light","dark"]) {
                            await ownerPage.emulateMedia({colorScheme:scheme});
                            const computed=await ownerPage.locator(".role-story").evaluate(el=>({
                                bg:getComputedStyle(el).backgroundColor, fg:getComputedStyle(el.querySelector("h2")).color
                            }));
                            const expectedColors=scheme==="dark"
                                ? {ocean:"rgb(125, 211, 252)",plum:"rgb(216, 180, 254)",orange:"rgb(253, 186, 116)",espresso:"rgb(245, 208, 169)",blackgold:"rgb(250, 204, 21)"}
                                : {ocean:"rgb(7, 89, 133)",plum:"rgb(107, 33, 168)",orange:"rgb(154, 52, 18)",espresso:"rgb(120, 53, 15)",blackgold:"rgb(133, 77, 14)"};
                            assert.equal(computed.bg,expectedColors[expected],scheme+" login story palette");
                            assert.equal(computed.fg,scheme==="dark"?({espresso:"rgb(25, 17, 14)",blackgold:"rgb(17, 17, 17)"}[expected]??"rgb(15, 23, 42)"):"rgb(255, 255, 255)",scheme+" login story text");
                        }
                        await ownerPage.emulateMedia({colorScheme:"light"});
                        const size=await ownerPage.locator(".role-auth").evaluate(el=>parseFloat(getComputedStyle(el).fontSize));
                        if(preset==="spacious"){
                            assert.ok(size>16);
                            assert.ok((await ownerPage.locator("#portal-submit").boundingBox()).height>=48);
                        }

                        assert.equal(await ownerPage.locator("#manager-appearance-open").count(),0);
                        assert.equal(await ownerPage.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                    };
                    const press=async action=>{
                        const target="/ui13/organization/manager/appearance/"+action;
                        const [response]=await Promise.all([
                            page.waitForResponse(r=>new URL(r.url()).pathname===target&&r.request().method()==="POST"),
                            page.locator("#manager-appearance-"+action).click()
                        ]);
                        assert.equal(response.status(),200);
                        await page.locator("#manager-appearance-save:enabled").waitFor();
                        assert.ok((await status.textContent()).trim());
                    };
                    await ownerShows("ocean");
                    await appearance.click();await surface.selectOption("owner");
                    await palette.selectOption("plum");await readability.selectOption("spacious");await press("preview");
                    assert.equal(await sample.getAttribute("data-brand-readability"),"spacious");
                    assert.equal(await sample.getAttribute("data-brand-palette"),"plum");
                    await ownerShows("ocean");
                    await press("save");await ownerShows("plum","spacious");
                    await page.locator('html[data-brand-palette="ocean"]').waitFor({state:"attached"});
                    assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                    await press("reset");assert.equal(await palette.inputValue(),"ocean");assert.equal(await readability.inputValue(),"standard");await ownerShows("ocean");
                    for (const id of ["orange","espresso","blackgold"]) {
                        await palette.selectOption(id);await press("preview");
                        assert.equal(await sample.getAttribute("data-brand-palette"),id);
                        await ownerShows("ocean");
                        await press("save");await ownerShows(id);
                        await press("reset");await ownerShows("ocean");
                    }
                    console.log("PASS manager browser via TestServer "+width+" orange/espresso/black-gold preview, cross-role persistence, light/dark and reset");
                    const geometry=page.locator("#manager-appearance-geometry");
                    const ownerGeometry=async(expected,size,buttonRadius,shadow)=>{
                        await ownerPage.goto(origin+"/owner/login");
                        await ownerPage.locator('html[data-brand-geometry="'+expected+'"]').waitFor({state:"attached"});
                        const frame=await ownerPage.locator(".role-signin").evaluate(el=>({radius:getComputedStyle(el).borderTopLeftRadius,shadow:getComputedStyle(el).boxShadow}));
                        assert.equal(frame.radius,size);
                        assert.equal(frame.shadow==="none",!shadow);
                        assert.equal(await ownerPage.locator("#portal-submit").evaluate(el=>getComputedStyle(el).borderTopLeftRadius),buttonRadius);
                    };
                    for(const [preset,radius,button,shadow] of [["soft","24px","14px",true],["flat","4px","4px",false]]){
                        await geometry.selectOption(preset);await press("preview");
                        assert.equal(await sample.evaluate(el=>getComputedStyle(el).borderTopLeftRadius),radius);
                        await ownerPage.goto(origin+"/owner/login");
                        await ownerPage.locator('html[data-brand-geometry="standard"]').waitFor({state:"attached"});
                        await press("save");await ownerGeometry(preset,radius,button,shadow);
                        await press("reset");
                        assert.equal(await geometry.inputValue(),"standard");
                        await ownerPage.goto(origin+"/owner/login");
                        await ownerPage.locator('html[data-brand-geometry="standard"]').waitFor({state:"attached"});
                    }
                    console.log("PASS manager browser via TestServer "+width+" geometry preview/save/cross-role style/reset");
                    const font=page.locator("#manager-appearance-font");
                    const textSize=page.locator("#manager-appearance-text-size");
                    const typeStyle=element=>element.evaluate(el=>({
                        firstFont:getComputedStyle(el).fontFamily.split(",")[0].trim(),
                        size:parseFloat(getComputedStyle(el).fontSize)
                    }));
                    const ownerTypography=async(family,size,firstFont,rootSize)=>{
                        await ownerPage.goto(origin+"/owner/login");
                        const root=ownerPage.locator('html[data-brand-font="'+family+'"][data-brand-text-size="'+size+'"]');
                        await root.waitFor({state:"attached"});
                        assert.deepEqual(await typeStyle(ownerPage.locator("body")),{firstFont,size:rootSize});
                        assert.equal((await typeStyle(root)).size,rootSize);
                        assert.equal(await ownerPage.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                    };
                    await ownerTypography("vazir","standard","Vazirmatn",16);
                    await font.selectOption("system");await textSize.selectOption("large");await press("preview");
                    assert.deepEqual(await typeStyle(sample),{firstFont:"Tahoma",size:18});
                    await ownerTypography("vazir","standard","Vazirmatn",16);
                    await press("save");await ownerTypography("system","large","Tahoma",18);
                    assert.deepEqual(await typeStyle(page.locator("body")),{firstFont:"Vazirmatn",size:16});
                    await press("reset");
                    assert.equal(await font.inputValue(),"vazir");assert.equal(await textSize.inputValue(),"standard");
                    await ownerTypography("vazir","standard","Vazirmatn",16);
                    console.log("PASS manager browser via TestServer "+width+" typography computed preview/save/cross-role/reset");
                    const effects=page.locator("#manager-appearance-effects"),frame=ownerPage.locator(".role-signin");
                    const fx=element=>element.evaluate(el=>{
                        const s=getComputedStyle(el);
                        return [s.animationName,s.animationDuration,s.backdropFilter];
                    });
                    const effectsRoot=preset=>ownerPage.locator('html[data-brand-effects="'+preset+'"]').waitFor({state:"attached"});
                    await effectsRoot("none");
                    await page.emulateMedia({reducedMotion:"no-preference",forcedColors:"none"});
                    await effects.selectOption("both");await press("preview");
                    assert.deepEqual(await fx(sample),["ui13-brand-arrive","0.14s","blur(8px)"]);
                    await effectsRoot("none");
                    assert.equal((await fx(frame))[2],"none");
                    await press("save");
                    await ownerPage.emulateMedia({reducedMotion:"no-preference",forcedColors:"none"});
                    await ownerPage.goto(origin+"/owner/login");
                    await effectsRoot("both");
                    assert.deepEqual(await fx(frame),["ui13-brand-arrive","0.14s","blur(8px)"]);
                    const authIsOpaque=await ownerPage.locator(".role-auth").evaluate(el=>{
                        const marker=document.createElement("span");
                        marker.style.color="var(--ui13-brand-surface)";
                        el.append(marker);
                        const expected=getComputedStyle(marker).color;
                        marker.remove();
                        return getComputedStyle(el).backgroundColor===expected && expected.startsWith("rgb(");
                    });
                    assert.equal(authIsOpaque,true);
                    assert.equal(await ownerPage.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                    await ownerPage.emulateMedia({reducedMotion:"reduce",forcedColors:"none"});
                    assert.deepEqual(await fx(frame),["none","0s","blur(8px)"]);
                    await ownerPage.emulateMedia({reducedMotion:"reduce",forcedColors:"active"});
                    assert.deepEqual(await fx(frame),["none","0s","none"]);
                    await ownerPage.emulateMedia({reducedMotion:"no-preference",forcedColors:"none"});
                    await press("reset");
                    assert.equal(await effects.inputValue(),"none");
                    await ownerPage.goto(origin+"/owner/login");
                    await effectsRoot("none");
                    assert.deepEqual(await fx(frame),["none","0s","none"]);
                    console.log("PASS manager browser via TestServer "+width+" visual effects preview/save/opaque text panels/reduced motion/forced colors/reset");
                    const story=page.locator("#manager-appearance-login-story"),mark=page.locator("#manager-appearance-login-mark");
                    const ownerStory=ownerPage.locator(".role-story"),ownerTitle=ownerStory.locator("h2");
                    const startingTitle=await ownerTitle.textContent();
                    const instruction=await ownerStory.locator("p").last().textContent();
                    const authTitle=await ownerPage.locator("#portal-title").textContent();
                    const managerTitle=await page.locator(".role-story h2").textContent();
                    await story.selectOption("bushehr");await mark.selectOption("monogram");await press("preview");
                    assert.equal(await sample.locator(".ui13-preview-headline").textContent(),"کافه‌یاب، همراه کافه‌های بوشهر");
                    assert.equal(await sample.locator(".ui13-login-slogan").textContent(),"برای کافه‌ها و کافه‌دوستان بوشهر.");
                    assert.equal(await sample.locator(".ui13-login-monogram").getAttribute("aria-hidden"),"true");
                    await ownerPage.goto(origin+"/owner/login");
                    await effectsRoot("none");
                    assert.equal(await ownerTitle.textContent(),startingTitle);
                    assert.equal(await ownerStory.locator(".ui13-login-monogram").count(),0);
                    await press("save");await ownerPage.goto(origin+"/owner/login");
                    await ownerStory.getByRole("heading",{name:"کافه‌یاب، همراه کافه‌های بوشهر",exact:true}).waitFor();
                    assert.equal(await ownerStory.locator(".ui13-login-monogram").textContent(),"ک");
                    assert.equal(await ownerStory.locator(".ui13-login-slogan").textContent(),"برای کافه‌ها و کافه‌دوستان بوشهر.");
                    assert.equal(await ownerStory.locator("p").last().textContent(),instruction);
                    assert.equal(await ownerPage.locator("#portal-title").textContent(),authTitle);
                    assert.equal(await page.locator(".role-story h2").textContent(),managerTitle);
                    assert.equal(await ownerPage.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                    await press("reset");
                    assert.equal(await story.inputValue(),"standard");assert.equal(await mark.inputValue(),"standard");
                    await ownerPage.goto(origin+"/owner/login");
                    await effectsRoot("none");
                    assert.equal(await ownerTitle.textContent(),startingTitle);
                    assert.equal(await ownerStory.locator(".ui13-login-slogan").count(),0);
                    assert.equal(await ownerStory.locator('img[src="/cafe-icon.svg"]').getAttribute("alt"),"");
                    console.log("PASS manager browser via TestServer "+width+" login identity preview/save/role isolation/auth instructions/reset");
                    const art=page.locator("#manager-appearance-login-art");
                    const ownerArt=ownerStory.locator(".ui13-login-art");
                    for(const preset of ["coast","coffee"]){
                        await art.selectOption(preset);await press("preview");
                        const piece=sample.locator('.ui13-login-art[data-art="'+preset+'"]');
                        assert.equal(await piece.getAttribute("aria-hidden"),"true");
                        assert.match(await piece.evaluate(el=>getComputedStyle(el).backgroundImage),/gradient\(/);
                        assert.equal(await ownerArt.count(),0);
                    }
                    await press("save");
                    await ownerPage.goto(origin+"/owner/login");
                    await ownerArt.waitFor();
                    assert.equal(await ownerArt.getAttribute("data-art"),"coffee");
                    assert.equal(await ownerArt.getAttribute("aria-hidden"),"true");
                    assert.equal(await ownerPage.locator(".role-story p").last().textContent(),instruction);
                    assert.equal(await page.locator(".role-story .ui13-login-art").count(),0);
                    for(const scheme of ["light","dark"]){
                        await ownerPage.emulateMedia({colorScheme:scheme,forcedColors:"none"});
                        const measured=await ownerArt.evaluate(el=>({bg:getComputedStyle(el).backgroundImage, width:el.getBoundingClientRect().width,
                            dark:matchMedia("(prefers-color-scheme: dark)").matches, fits:document.documentElement.scrollWidth<=innerWidth}));
                        assert.equal(measured.dark,scheme==="dark");
                        assert.ok(measured.width>120&&measured.fits);
                        assert.match(measured.bg,/gradient\(/);
                        assert.doesNotMatch(measured.bg,/url\(/);
                    }
                    await ownerPage.emulateMedia({forcedColors:"active"});
                    await ownerArt.waitFor({state:"hidden"});
                    await ownerPage.emulateMedia({colorScheme:"light",forcedColors:"none"});
                    await press("reset");
                    assert.equal(await art.inputValue(),"none");
                    await ownerPage.goto(origin+"/owner/login");
                    await effectsRoot("none");
                    assert.equal(await ownerArt.count(),0);
                    console.log("PASS manager browser via TestServer "+width+" built-in login art preview/persist/isolation/light-dark/forced colors/reset");
                    await surface.selectOption("manager");
                    await palette.selectOption("plum");await press("save");
                    await page.locator('html[data-brand-palette="plum"]').waitFor({state:"attached"});
                    for(const scheme of ["light","dark"]){
                        await page.emulateMedia({colorScheme:scheme});
                        const actual=await appearance.evaluate(button=>({
                            nav:getComputedStyle(button).backgroundColor,
                            navText:getComputedStyle(button).color,
                            card:getComputedStyle(document.getElementById("manager-appearance-panel")).backgroundColor,
                            text:getComputedStyle(document.getElementById("manager-appearance-panel")).color,
                            expected:["primary","on-primary","surface","text"].map(key=>{
                                const sample=document.createElement("span");
                                sample.style.color="var(--ui13-brand-"+key+")";
                                document.body.append(sample);
                                const color=getComputedStyle(sample).color;sample.remove();return color;
                            })
                        }));
                        assert.deepEqual([actual.nav,actual.navText,actual.card,actual.text],actual.expected);
                        assert.equal(actual.nav,scheme==="dark"?"rgb(216, 180, 254)":"rgb(107, 33, 168)");
                        assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
                        console.log("PASS manager browser via TestServer menu and workspace card "+width+" "+scheme);
                    }
                    await press("reset");
                    await page.locator('html[data-brand-palette="ocean"]').waitFor({state:"attached"});
                    console.log("PASS manager browser via TestServer "+width+" palette and readability preview/save/owner isolation/reset");
                }finally{await ownerContext.close();}
                assert.equal((await bridge({visibility:index===0?"revoke-mobile":"revoke-desktop"})).ok,true);
                await page.locator("#manager-admission-refresh").click();
                await nav.waitFor({state:"detached"});
                assert.equal(await queue.count(),0,"revocation clears detached queue");
                assert.equal(await page.locator("#manager-admission-submit").count(),0,"revocation removes previous decision");
                assert.equal(await page.locator("#portal-logout").evaluate(el=>el===document.activeElement),true,"revocation restores focus to signout");
                assert.equal(await appearance.isVisible(),true,"revocation preserves separately permitted appearance");
                console.log("PASS manager browser via TestServer "+width+" admission navigation removed on live grant loss; other work remains available");
                await verifyOfferRevocation();
                await page.locator("#portal-logout").click();
                await page.locator("#portal-form").waitFor();
                assert.equal(await nav.count(),0);assert.equal(await queue.getByRole("button").count(),0);
                assert.equal(await appearance.count(),0);
                console.log("PASS manager browser via TestServer "+width+" approve/reject/suspend/resume/public visibility");
            }finally{await ctx.close();}
        }
    }finally{await browser.close();input.close();process.stdin.pause();}
})().catch(err=>{console.error("manager admission browser: "+err.stack);process.exitCode=1;});
