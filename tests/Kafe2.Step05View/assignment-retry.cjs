// Run from the repository root with playwright-core on NODE_PATH and CHROMIUM_PATH set.
const assert = require("node:assert/strict");
const fs = require("node:fs");
const {chromium} = require("playwright-core");
const root = "src/Kafe2.Web/wwwroot";
const origin = "https://localhost";
const api = "/ui13/organization/marketer";
const empty = {pending:0, approved:0, rejected:0, needsChanges:0, suspended:0, unknown:0};

(async () => {
    const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH, headless:true,
        args:["--disable-background-networking", "--host-resolver-rules=MAP * ~NOTFOUND"]});
    try {
        const page = await browser.newPage({viewport:{width:390,height:844}, serviceWorkers:"block"});
        page.setDefaultTimeout(5000);
        const calls = [], errors = [];
        page.on("pageerror", e => errors.push(e.name));
        // Mirror Ui13OrganizationPortal.Map for an already signed-in synthetic marketer.
        const html = fs.readFileSync(root+"/ui13-organization.html","utf8")
            .replaceAll("{{role}}","بازاریاب").replaceAll("{{roleKey}}","marketer")
            .replace("</body>",'<script type="module" src="/ui13-marketer-operations.js"></script></body>');
        await page.route("**/*", route => {
            const req = route.request(), url = new URL(req.url()), path = url.pathname;
            if (url.origin !== origin || req.method() !== "GET") return route.abort();
            if (path === "/marketer/login") return route.fulfill({contentType:"text/html; charset=utf-8",body:html});
            if (/^\/(ui13-[a-z-]+\.js|discovery\.css|ops-panels\.css)$/.test(path))
                return route.fulfill({path:root+path});
            if (path === api+"/alternate-roles") return route.fulfill({json:[]});
            if (path === api+"/sessions") {
                const issuedUtc = "2026-01-01T00:00:00Z";
                return route.fulfill({json:{lastSuccessfulLoginUtc:issuedUtc,
                    sessions:[{issuedUtc,isCurrent:true,expiresUtc:"2026-01-02T00:00:00Z"}]}});
            }
            if (path !== api+"/operations") return route.abort();
            calls.push(url.search);
            // Only the second response is inconsistent: one assigned but two rejected.
            const rejected = calls.length === 1 ? 1 : 2;
            return route.fulfill({json:{days:Number(url.searchParams.get("days")),
                registrations:{introducedCount:1,currentlyApprovedCount:0,byCaseState:{...empty,pending:1}},
                currentAssignments:{assignedCount:calls.length === 3 ? 2 : 1,byCaseState:{...empty,rejected}}}});
        });
        await page.goto(origin+"/marketer/login");
        const panel = page.locator("#marketer-operations");
        const rejected = panel.locator('[data-case-scope="assigned"] [data-case-state="rejected"]');
        const retry = panel.getByRole("button",{name:"تلاش دوباره"});
        assert.equal(await rejected.innerText(),"۱");
        await panel.locator("select").selectOption("7");
        await panel.getByText("دریافت گزارش ممکن نشد.",{exact:true}).waitFor();
        assert.equal(await panel.locator("li, [data-case-scope]").count(),0);
        await retry.click();
        assert.equal(await rejected.innerText(),"۲");
        assert.equal(await panel.locator("li").count(),3);
        assert.equal(await retry.isVisible(),false);
        assert.deepEqual(calls,["?days=30","?days=7","?days=7"]);
        assert.deepEqual(errors,[]);
        console.log("PASS "+browser.version()+" marketer: inconsistent assignment clears old results, retry restores 7-day report");
    } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode=1; });
