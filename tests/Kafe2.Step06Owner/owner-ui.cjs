"use strict";
const assert = require("node:assert/strict");
const { chromium } = require("../../artifacts/ui13-gate01/playwright/node_modules/playwright-core");
const width = Number(process.argv[2]), role = process.argv[3];
const replies = require("node:readline").createInterface({input: process.stdin})[Symbol.asyncIterator]();
async function checkOwnerPlanSwitch(page) {
    const root = "/ui13/organization/owner/branches";
    const branches = ["A", "B"].map((key, i) => {
        const id = "10000000-0000-4000-8000-00000000000" + (i + 1);
        const hallId = "20000000-0000-4000-8000-00000000000" + (i + 1);
        const detail = root + "/" + id;
        return {id, name:"Restaurant " + key, hallId, label:"Hall " + key, detail,
            halls:detail + "/restaurant-halls", plan:detail + "/halls/" + hallId + "/restaurant-plan"};
    });
    const [a,b] = branches;
    const responses = new Map([[root, branches.map(({id,name}) => ({id,name}))]]);
    for (const item of branches) {
        responses.set(item.detail, {name:item.name, isPublic:true});
        responses.set(item.halls, {halls:[{hallId:item.hallId,label:item.label}]});
        responses.set(item.plan, {hallLabel:item.label,latestRevision:1,publishedRevision:1,viewingRevision:1,
            floors:[{floorId:"30000000-0000-4000-8000-000000000001",label:"Ground",level:0,
                widthMm:item === a ? 5000 : 8000,heightMm:6000}],inventory:[],placements:[]});
    }
    const upperFloor = "30000000-0000-4000-8000-000000000002";
    responses.get(b.plan).floors.push({floorId:upperFloor,label:"Upper",level:1,widthMm:null,heightMm:null});
    // Handle only synthetic branch calls outside the serialized TestServer bridge.
    const calls = [];
    const branchRoutes = "https://localhost" + root + "**";
    await page.route(branchRoutes, route => {
        const req = route.request(), url = new URL(req.url()), path = url.pathname + url.search;
        calls.push([req.method(),path]);
        if (req.method() !== "GET" || !responses.has(path)) return route.abort();
        return route.fulfill({json:responses.get(path)});
    });
    await page.reload();
    const choose = async item => {
        await page.locator("#portal-branch-links").getByRole("button",{name:item.name,exact:true}).click();
        await page.getByText("پلان سالن‌های رستوران",{exact:true}).click();
        await page.locator('[data-halls-state="ready"] select').selectOption(item.hallId);
    };
    // Hold the decoded result so it can still reach the renderer after the request
    // is cancelled. A paused network route alone could be discarded by Chromium.
    await page.evaluate(path => {
        const original = window.fetch.bind(window);
        const gate = new Promise(resolve => { window.releasePlanA = resolve; });
        window.fetch = async (input, init) => {
            const response = await original(input, init);
            if (new URL(response.url).pathname === path) {
                const read = response.json.bind(response);
                response.json = async () => {
                    const data = await read();
                    window.planASignal = init.signal;
                    await gate;
                    return data;
                };
            }
            return response;
        };
    }, a.plan);
    await choose(a);
    await page.waitForFunction(() => !!window.planASignal);
    assert.equal(await page.evaluate(() => window.planASignal.aborted),false);
    await choose(b);
    const panel = page.locator("[data-owner-halls]");
    await panel.locator('[data-plan-state="ready"]').getByText(b.label,{exact:true}).waitFor();
    assert.equal(await page.evaluate(() => window.planASignal.aborted),true);
    await page.evaluate(() => {
        window.releasePlanA();
        return new Promise(resolve => requestAnimationFrame(() => resolve()));
    });
    assert.equal(await panel.count(),1);
    assert.deepEqual(await panel.locator("h3").allTextContents(),[b.label]);
    assert.equal(await panel.getByRole("combobox",{name:"انتخاب سالن"}).inputValue(),b.hallId);
    assert.equal(await panel.locator("[data-plan-map]").getAttribute("viewBox"),"0 0 8000 6000");
    assert.equal(await panel.locator("button,input,textarea,form").count(),0);

    // Exercise the native floor picker only after the delayed plan has settled.
    const floor = panel.getByRole("combobox",{name:"انتخاب طبقه",exact:true});
    const floorFocused = () => floor.evaluate(el => el === document.activeElement);
    await panel.getByRole("combobox",{name:"انتخاب سالن",exact:true}).focus();
    await page.keyboard.press("Tab");
    assert.equal(await floorFocused(),true);
    await page.keyboard.press("ArrowDown");
    assert.equal(await floor.inputValue(),upperFloor);
    assert.equal(await floorFocused(),true);
    assert.match(await panel.locator("[data-plan-floor]").textContent(),/ابعاد این طبقه هنوز ثبت نشده/);
    assert.equal(await panel.locator("[data-plan-map]").count(),0);
    await page.keyboard.press("ArrowUp");
    assert.equal(await floor.inputValue(),responses.get(b.plan).floors[0].floorId);
    assert.equal(await floorFocused(),true);
    assert.equal(await panel.locator("[data-plan-map]").getAttribute("viewBox"),"0 0 8000 6000");

    await page.unroute(branchRoutes);
    assert.deepEqual(calls,[root,a.detail,a.halls,a.plan,b.detail,b.halls,b.plan].map(path => ["GET",path]));
}

let queue = Promise.resolve();
(async () => {
    const browser = await chromium.launch({channel:"chrome",headless:true});
    try {
        const page = await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"});
        page.setDefaultTimeout(7000);
        const errors = [], posts = [];
        let reservationEmptyFixture=false;
        page.on("pageerror", e => errors.push(e.message));
        await page.route("**/*", route => {
            const req = route.request(), url = new URL(req.url());
            if (url.origin !== "https://localhost") return route.abort();
            const path = url.pathname + url.search;
            if (req.method() === "POST") {
                assert.equal(req.headers().origin, "https://localhost");
                posts.push(path);
            }
            return queue = queue.then(async () => {
                console.log(JSON.stringify({path, method:req.method(), body:req.postData()}));
                const res = JSON.parse((await replies.next()).value);
                const headers = res.csp ? {"Content-Security-Policy":res.csp} : {};
                let body=Buffer.from(res.body,"base64");
                if(reservationEmptyFixture && /^\/api\/discovery\/branch\//.test(url.pathname) && res.status===200){
                    const data=JSON.parse(body);
                    delete data.catalogOnly;
                    data.preview=true;
                    body=Buffer.from(JSON.stringify(data));
                }
                await route.fulfill({status:res.status, headers, contentType:res.type || "text/plain",body});
            });
        });
        if (["draft","published","withdrawn"].includes(role)) {
            await page.goto("https://localhost/");
            await page.waitForLoadState("networkidle");
            if (!await page.locator("#panel").evaluate(e=>e.open)) await page.locator("#panel > summary").click();
            const cards=page.locator("#results").getByText("Cafe B",{exact:true});
            assert.equal(await cards.count(),1);
            assert.equal(await page.locator("#results").getByText("Other City Cafe",{exact:true}).count(),0);
            assert.equal(await page.locator("#results").getByText("Cafe A",{exact:true}).count(),0);
            await cards.first().click();
            await page.locator("#branch-menu li").first().waitFor();
            const menu=await page.locator("#branch-menu").innerText();
            assert.equal(menu.includes("Tea06"),role==="published");
            assert.equal(await page.locator("#branch-app").innerText(),"در این صفحه فقط منو نمایش داده می‌شود");
            assert.equal(await page.locator("#branch-slots").isVisible(),false);
            assert.equal(await page.locator("#visit-day-field").isVisible(),false);
            assert.equal(await page.locator("#test-purchase").isVisible(),false);
            assert.equal(await page.locator("#purchase-guide").isVisible(),false);
            const out=process.env.UI13_STEP06_CAPTURE;
            if(out){
                await page.screenshot({path:require("node:path").join(out,role+"-"+width+".png"),fullPage:true});
                await page.locator("#branch-menu").screenshot({path:require("node:path").join(out,role+"-menu-"+width+".png")});
            }
            if(role==="published"){
                reservationEmptyFixture=true;
                await page.locator("#branch-back").click();
                await cards.first().click();
                await page.getByText("برای این تعداد نفر میز آزادی در بازهٔ انتخاب‌شده نیست.",{exact:true}).waitFor();
                assert.equal(await page.locator("#branch-app").innerText(),"انتخاب زمان به‌تنهایی رزرو را قطعی نمی‌کند.");
                assert.equal(await page.locator("#visit-day-field").isVisible(),true);
                assert.equal(await page.locator("#test-purchase").isVisible(),false);
                console.error("PASS booking-mode empty slots retains original message at "+width+"px");
            }
            await queue;
            return;
        }
        await page.goto("https://localhost/" + (role === "manager" ? "admin" : "owner") + "/login");
        await page.locator("#portal-account").waitFor();
        await page.waitForLoadState("networkidle");
        if (role === "manager") {
            assert.equal(await page.locator("#portal-branches").isVisible(), false);
            assert.equal(await page.locator("#owner-label").count(), 0);
            return;
        }
        const branch = page.locator("#portal-branch-links button");
        const script = path => page.waitForResponse(r => new URL(r.url()).pathname === path);
        const [ownerOps] = await Promise.all([script("/ui13-owner-operations.js"), branch.click()]);
        assert.equal(ownerOps.status(),200);
        assert.match((await ownerOps.allHeaders())["content-type"],/javascript/i);
        if (role === "owner-offer") {
            await page.getByText("ارسال تخفیف",{exact:true}).click();
            await page.getByText(/حداقل تخفیف ۱۰٪/).waitFor();
            const field = key => page.locator("#owner-offer-" + key);
            const future = new Date(Date.now()+172800000).toISOString().slice(0,10);
            for (const [key,value] of Object.entries({first:future,last:future,start:"11:00",end:"12:00",quota:"2",percent:"9.99"}))
                await field(key).fill(value);
            const send = page.getByRole("button",{name:"ثبت و ارسال برای بررسی مدیر"});
            await send.click();
            assert.equal(posts.length,0);
            await field("percent").fill("100");
            await send.click();
            await page.getByText("تخفیف ۱۰۰٪ ثبت شد و در انتظار بررسی مدیر است؛ هنوز منتشر نشده و تا آماده شدن رزرو رایگان قابل انتشار نیست.",{exact:true}).waitFor();
            assert.equal(posts.length,1);
            assert.match(posts[0],/[/]offers$/);
            assert.deepEqual(errors,[]);
            await queue;
            return;
        }
        const [planModule, cafeHalls] = await Promise.all([
            script("/ui13-owner-plan-readonly.js"),
            page.waitForResponse(r => /\/branches\/[^/]+\/restaurant-halls$/.test(new URL(r.url()).pathname)),
            page.getByText("پلان سالن‌های رستوران",{exact:true}).click()
        ]);
        assert.equal(planModule.status(),200);
        assert.match((await planModule.allHeaders())["content-type"],/javascript/i);
        assert.equal(cafeHalls.status(),404);
        // This fixture owns cafés, not a restaurant. A successful import reaches the
        // protected hall endpoint and handles its real 404 without displaying a plan.
        await page.locator("[data-owner-halls][data-halls-state=error]").waitFor();
        await page.getByText("پلان سالن‌های رستوران",{exact:true}).click();
        await checkOwnerPlanSwitch(page);
        if (role === "owner-imports") {
            assert.equal(posts.length,0);
            assert.deepEqual(errors,[]);
            await queue;
            return;
        }
        // Restore the signed-in café fixture and its native fetch before exercising writes.
        await page.reload();
        await branch.click();
        const label = page.locator("#owner-label");
        await page.getByText("افزودن میز",{exact:true}).click();
        const fill = async values => {
            for (const [key,value] of Object.entries(values)) await page.locator("#owner-"+key).fill(value);
        };
        await fill({label:"پنجره",seats:"۴",onlineSeats:"۵",minutes:"۶۰",minimumRial:"۰"});
        const save = page.getByRole("button",{name:"ثبت میز",exact:true});
        await save.click();
        assert(await page.locator("#owner-onlineSeats").evaluate(e=>e===document.activeElement));
        assert.equal(posts.length,0);
        await fill({onlineSeats:"۲"});
        await save.click();
        await page.getByText("میز «پنجره» ثبت شد.").waitFor();
        await page.getByText("افزودن آیتم منو",{exact:true}).click();
        await fill({category:"نوشیدنی",title:"قهوه",size:"کوچک",priceRial:"۶۵۰۰۰",preparation:"۴",stock:"۸"});
        const draft = page.getByRole("button",{name:"ذخیره پیش‌نویس"});
        await draft.press("Enter");
        await page.getByText("پیش‌نویس «قهوه» ذخیره شد و منتشر نشده است.").waitFor();
        assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
        assert.equal(await page.locator("#portal-branches input").evaluateAll(nodes=>nodes.every(n=>n.labels.length===1)),true);
        await page.screenshot({path:"artifacts/ui13-step06-owner-publish-344d128/owner-"+width+".png",fullPage:true});
        await fill({category:"نوشیدنی",title:"قهوه",size:"کوچک",priceRial:"65000",preparation:"4",stock:"8"});
        await draft.click();
        await page.getByText(/این نام در شعبه ثبت شده/).waitFor();
        assert.equal(posts.length,3);
        await page.getByText("مدیریت انتشار منو",{exact:true}).click();
        const publish = page.getByRole("button",{name:"انتشار قهوه",exact:true});
        await publish.waitFor();
        if (await branch.textContent() === "Cafe A") {
            assert(await publish.isDisabled());
            await page.getByText(/انتشار پس از تأیید/).waitFor();
        } else {
            await page.getByRole("button",{name:"انتشار Incomplete",exact:true}).click();
            await page.getByText(/قیمت معتبر آیتم/).waitFor();
            await publish.press("Enter");
            const stop = page.getByRole("button",{name:"توقف انتشار قهوه",exact:true});
            await stop.waitFor();
            await stop.click();
            await publish.waitFor();
            await publish.click();
            await stop.waitFor();
            await page.reload();
            await branch.click();
            await page.getByText("مدیریت انتشار منو",{exact:true}).click();
            await stop.waitFor();
        }
        assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
        await page.screenshot({path:"artifacts/ui13-step06-owner-publish-344d128/publication-"+width+".png",fullPage:true});
        const calendar = page.getByText("زمان‌های غیرفعال میز",{exact:true});
        await calendar.click();
        await page.locator("#block-seat").selectOption({label:"T1"});
        await page.locator("#block-day").selectOption({index:1});
        const block = page.getByRole("button",{name:"ثبت زمان غیرفعال"});
        await page.locator("#block-start").fill("12:05");
        await page.locator("#block-end").fill("12:05");
        const blockPostCount = () => posts.filter(path => path.endsWith("/table-blocks")).length;
        const beforeEqualTime = blockPostCount();
        await block.press("Enter");
        await page.getByText("پایان باید پس از شروع و در همان روز باشد.",{exact:true}).waitFor();
        assert(await page.locator("#block-end").evaluate(el => el === document.activeElement));
        assert.equal(blockPostCount(),beforeEqualTime);

        await page.locator("#block-end").fill("12:25");
        await block.click();
        await page.getByText(/این زمان با رزرو/).waitFor();
        await page.locator("#block-start").fill("14:00");
        await page.locator("#block-end").fill("15:00");
        await block.press("Enter");
        await page.getByText("زمان غیرفعال ثبت شد.").waitFor();
        await page.reload();
        await branch.click();
        await calendar.click();
        await page.getByText(/T1.*14:00.*15:00/).waitFor();
        assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
        await page.screenshot({path:"artifacts/ui13-step06-owner-publish-344d128/calendar-"+width+".png",fullPage:true});
        await branch.click();
        await page.locator("#owner-title").waitFor({state:"attached"});
        await page.locator("#portal-logout").click();
        await page.locator("#portal-form").waitFor();
        assert.equal(await label.count(),0);
        await page.waitForLoadState("networkidle");
        await queue;
        assert.deepEqual(errors,[]);
    } finally { await browser.close(); process.stdin.destroy(); }
})().catch(e=>{console.error(e.message); process.exitCode=1;});
