const assert=require("node:assert/strict");
const {chromium}=require("playwright-core");
const root="src/Kafe2.Web/wwwroot";
(async()=>{
    const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH,headless:true});
    try {
        const page=await browser.newPage({viewport:{width:390,height:844},serviceWorkers:"block"});
        page.setDefaultTimeout(4000);
        const errors=[];
        page.on("pageerror",e=>errors.push(e.name));
        await page.route("**/*",route=>{
            const req=route.request(), {origin,pathname:p}=new URL(req.url());
            if(origin!=="https://localhost"||req.method()!=="GET")return route.abort();
            if(p==="/api/discovery/ops/dashboard")return route.fulfill({json:{role:"Marketer",branches:[],offers:[],growthEnabled:false}});
            if(p==="/maps/bushehr-streets.json")return route.fulfill({json:{nodes:[],minor:[],major:[]}});
            if(/^\/[a-z-]+\.(html|css|js)$/.test(p))return route.fulfill({path:root+p});
            return route.abort();
        });
        await page.goto("https://localhost/ops.html?panel=marketer");
        await page.locator('[data-view="register"]').click();
        await page.locator("#branch-location-manual summary").click();
        const edges=[
            ["east","28.971","50.898","ArrowRight","ArrowLeft","28.971000","50.897900"],
            ["west","28.971","50.800","ArrowLeft","ArrowRight","28.971000","50.800100"],
            ["north","29.011","50.8372","ArrowUp","ArrowDown","29.010900","50.837200"],
            ["south","28.877","50.8372","ArrowDown","ArrowUp","28.877100","50.837200"]
        ];
        for(const [name,lat,lon,outward,inward,expectedLat,expectedLon] of edges){
            await page.fill("#branch-lat",lat);
            await page.fill("#branch-lon",lon);
            await page.click("#branch-location-open");
            const map=page.locator(".branch-location-fallback");
            const dot=map.locator(".picked");
            assert.equal(await dot.getAttribute("visibility"),"visible");
            await map.press(outward);
            assert.equal(await dot.getAttribute("visibility"),"visible",name+" edge must keep marker on map");
            await map.press(inward);
            await page.click("#branch-location-apply");
            assert.equal(await page.inputValue("#branch-lon"),expectedLon);
            assert.equal(await page.inputValue("#branch-lat"),expectedLat);
            console.log("PASS offline map "+name+" edge");
        }
        assert.deepEqual(errors,[]);
        console.log("PASS",browser.version(),"offline marketer registration map all four edges");
    } finally {await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
