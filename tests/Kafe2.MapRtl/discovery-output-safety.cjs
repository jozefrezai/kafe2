"use strict";
const assert=require("node:assert/strict"),fs=require("node:fs"),path=require("node:path");
const {chromium}=require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const root=path.resolve("src/Kafe2.Web/wwwroot"),origin="https://kafe2-discovery-fixture.invalid";
const payload='<img src="/__synthetic_xss" onerror="window.__kafeProbe=1">';
const offer={branchId:"00000000-0000-4000-8000-000000000001",offerId:"00000000-0000-4000-8000-000000000002",branchName:"کافه آزمایشی "+payload,address:"نشانی "+payload,latitude:28.97,longitude:50.84,venueType:1,discountBasisPoints:1500,distanceKilometers:1.2};
(async()=>{
 const browser=await chromium.launch(process.env.CHROMIUM_PATH?{executablePath:process.env.CHROMIUM_PATH,headless:true}:{channel:"chrome",headless:true});
 try{for(const width of [390,1366]){
  const page=await browser.newPage({viewport:{width,height:844},serviceWorkers:"block"}); page.setDefaultTimeout(5000);
  let probes=0,escaped=0; const errors=[];page.on("pageerror",e=>errors.push(e.message));
  await page.route("**/*",route=>{
    const r=route.request(),u=new URL(r.url()),p=u.pathname;
    if(p==="/__synthetic_xss"){probes++;return route.abort();}
    if(u.origin!==origin||r.method()!=="GET"){escaped++;return route.abort();}
    if(p==="/")return route.fulfill({contentType:"text/html; charset=utf-8",path:path.join(root,"index.html")});
    if(p==="/api/discovery")return route.fulfill({json:{preview:false,offers:[offer]}});
    if(p==="/api/discovery/branch/"+offer.branchId)return route.fulfill({json:{preview:false,catalogOnly:true,menu:[{variantId:"00000000-0000-4000-8000-000000000003",name:"قهوه "+payload,size:"اندازه "+payload,priceRial:250000,inStock:true}]}});
    if(p.includes("/stars/"))return route.fulfill({json:{count:0}});
    // Map engine intentionally stubbed; this tests the real discovery DOM and output, not map rendering.
    if(p==="/street-map.js")return route.fulfill({contentType:"application/javascript",body:"window.KafeStreetMap={streets:async()=>{}};"});
    if(p==="/openfreemap.js"||p.startsWith("/vendor/maplibre"))return route.fulfill({contentType:p.endsWith(".css")?"text/css":"application/javascript",body:""});
    const file=path.join(root,p.slice(1));return fs.existsSync(file)&&fs.statSync(file).isFile()?route.fulfill({path:file}):route.fulfill({status:404});
  });
  await page.goto(origin+"/");const card=page.locator("#results .venue-choice");await card.waitFor({state:"attached"});
  if(!await card.isVisible())await page.locator("#panel > summary").click();await card.waitFor();
  assert.ok((await card.innerText()).includes(payload));assert.equal(await page.locator("#results img").count(),0);
  await card.click();await page.locator("#branch-menu li").last().waitFor();
  assert.equal(await page.locator("#branch-title").innerText(),offer.branchName);assert.equal(await page.locator("#branch-address").innerText(),offer.address);
  assert.ok((await page.locator("#branch-menu").innerText()).includes("قهوه "+payload));
  assert.ok((await page.locator("#branch-menu").innerText()).includes("اندازه "+payload));
  assert.equal(await page.locator("#branch-details img[src='/__synthetic_xss']").count(),0);
  const link=page.locator("#route a");const directions=new URL(await link.getAttribute("href"));
  assert.equal(directions.origin,"https://www.google.com");assert.equal(directions.searchParams.get("destination"),"28.97,50.84");assert.match(await link.getAttribute("rel"),/noopener/);
  await page.waitForTimeout(100);assert.equal(probes,0);assert.equal(escaped,0);assert.equal(await page.evaluate(()=>window.__kafeProbe),undefined);assert.deepEqual(errors,[]);
  console.log("PASS",width,"untrusted cafe, address and menu values displayed literally; fixed directions host, no injected request or script (synthetic only)");await page.close();
 }}finally{await browser.close()}
})().catch(e=>{console.error(e.stack);process.exitCode=1;});
