// Standalone legacy registration test. All requests intercepted, no SQL or provider.
const assert = require("node:assert/strict");
const {chromium} = require("playwright-core");
(async () => {
    const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH,headless:true});
    try {
        const page = await browser.newPage({viewport:{width:390,height:844},serviceWorkers:"block"});
        page.setDefaultTimeout(5000);
        const posts = [], errors = [];
        page.on("pageerror", e => errors.push(e.name));
        await page.route("**/*", route => {
            const req = route.request(), {origin,pathname} = new URL(req.url());
            if (origin !== "https://localhost") return route.abort();
            if (req.method() === "POST") {
                posts.push(pathname);
                if (pathname !== "/api/discovery/ops/register-branch") return route.abort();
                return route.fulfill({status:403,json:{}});
            }
            if (req.method() !== "GET") return route.abort();
            if (pathname === "/api/discovery/ops/dashboard")
                return route.fulfill({json:{role:"Marketer",branches:[],offers:[],growthEnabled:false}});
            if (/^\/[a-z-]+\.(html|css|js)$/.test(pathname))
                return route.fulfill({path:"src/Kafe2.Web/wwwroot"+pathname});
            return route.abort();
        });
        await page.goto("https://localhost/ops.html?panel=marketer");
        await page.click('[data-view="register"]');
        await page.fill("#branch-name","کافه آزمایشی");
        await page.fill("#branch-address","نشانی ساختگی");
        await page.click("#branch-location-manual summary");
        await page.fill("#branch-lat","28.971123");
        await page.fill("#branch-lon","50.837456");
        const saved = page.locator("#branch-location-saved");
        const caption = await saved.innerText();
        assert.match(caption,/28\.971123.*50\.837456/);
        const response = page.waitForResponse("https://localhost/api/discovery/ops/register-branch");
        await page.click('#branch-register button[type="submit"]');
        const reply = await response;
        assert.equal(reply.status(),403);
        const body = reply.request().postDataJSON();
        assert.deepEqual([body.latitude,body.longitude],[28.971123,50.837456]);
        await page.locator("#ops-status").getByText("این اقدام در دسترس این نقش نیست.",{exact:true}).waitFor();
        assert.deepEqual(posts,["/api/discovery/ops/register-branch"]);
        assert.equal(await page.inputValue("#branch-lat"),"28.971123");
        assert.equal(await page.inputValue("#branch-lon"),"50.837456");
        assert.equal(await saved.innerText(),caption);
        assert.deepEqual(errors,[]);
        console.log("PASS",browser.version(),"marketer registration retains coordinates after 403");
    } finally {await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
