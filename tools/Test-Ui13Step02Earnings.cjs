"use strict";
const assert=require("node:assert/strict"), {test}=require("node:test");
const { chromium }=require(process.env.KAFE2_PLAYWRIGHT_CORE||"playwright-core");
const origin=process.argv[2]??"http://127.0.0.1:5200";
if(!/^http:\/\/127\.0\.0\.1:(519[2-7]|5200)$/.test(origin))
 throw Error("Run only against the dedicated local UI-13 synthetic browser fixture.");
const sample={introducedCount:2,approvedIntroducedCount:1,
  financial:{enabled:true,earnedRial:1250000,pendingRial:1250000,simulatedPaidRial:0,bankPaidRial:null},
  series:[{fromUtc:"2026-12-17T00:00:00Z",earnedRial:1250000}],
  settlements:[{branchName:"کافه شاهد آزمایش",earnedAtUtc:"2026-12-17T00:00:00Z",amountRial:1250000,status:"pending"}]};
const empty={...sample,financial:{...sample.financial,earnedRial:0,pendingRial:0},series:[],settlements:[]};

test("marketer earnings loading, empty, retry, chart and table", {timeout:80000},async()=>{
 const browser=await chromium.launch({channel:"chrome",headless:true});
 try {
  for(const width of [390,1366]){
   const context=await browser.newContext({viewport:{width,height:800},serviceWorkers:"block"});
   let next, release, sawRequest; const firstRequest=new Promise(resolve=>{sawRequest=resolve;});
   const requests=[];
   try {
    await context.route("**/*",route=>{
      const url=new URL(route.request().url());
      if(url.origin!==origin)return ["data:","blob:"].includes(url.protocol)?route.continue():route.abort();
      if(url.pathname!=="/api/discovery/ops/marketer-insights")return route.continue();
      requests.push(url.searchParams.get("days"));
      if(requests.length===1)return new Promise(resolve=>{release=()=>resolve(route.fulfill({json:empty}));sawRequest();});
      if(requests.length===2)return route.fulfill({status:503,body:"Unavailable"});
      return route.fulfill({json:sample});
    });
    const page=await context.newPage(), errors=[];
    page.on("pageerror",error=>errors.push(error.name));
    await page.goto(origin+"/ops.html",{waitUntil:"domcontentloaded"});
    await page.getByRole("button",{name:"ورود بازاریاب",exact:true}).click();
    await page.getByRole("heading",{name:"پنل بازاریاب",exact:true}).waitFor();
    await page.getByRole("button",{name:/^درآمد و تسویه/}).click();
    const dashboard=page.locator(".kafe-dashboard"), result=dashboard.locator(".dash-results");
    await dashboard.getByText("در حال خواندن گزارش…",{exact:true}).waitFor();
    assert.equal(await result.getAttribute("aria-busy"),"true");
    await firstRequest; assert.equal(typeof release,"function");
    release();release=null;
    await dashboard.getByText("در این بازه هنوز درآمدی ثبت نشده.",{exact:true}).waitFor();
    await dashboard.getByText("تراکنشی برای این بازه ثبت نشده.",{exact:true}).waitFor();
    assert.equal(await result.getAttribute("aria-busy"),"false");
    assert.equal(await dashboard.getByRole("table").count(),0);
    const range=dashboard.getByRole("combobox",{name:"بازهٔ زمانی درآمد"});
    await range.selectOption("7");
    next=dashboard.getByRole("button",{name:"تلاش دوباره",exact:true});
    await next.waitFor();
    await dashboard.getByText(/گزارش درآمد دریافت نشد/).waitFor();
    assert.equal(await result.getAttribute("aria-busy"),"false");
    await next.click();
    const table=dashboard.getByRole("table",{name:"ریز پورسانت بازاریاب"});
    await table.waitFor();
    assert.deepEqual(await table.getByRole("columnheader").allTextContents(),["شعبه","زمان ثبت","مبلغ","وضعیت"]);
    assert.equal(await table.getByRole("rowheader",{name:"کافه شاهد آزمایش"}).count(),1);
    assert.equal(await table.getByText("۱۲۵٬۰۰۰ تومان",{exact:true}).count(),1);
    await dashboard.locator(".dash-revenue-svg").waitFor();
    assert.equal(await dashboard.locator(".dash-chart-labels li").count(),1);
    assert.equal(await next.count(),0);
    assert.equal(await result.getAttribute("aria-busy"),"false");
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),"Page overflows horizontally");
    assert.deepEqual(requests,["30","7","7"]);
    assert.deepEqual(errors,[]);
    console.log("PASS loading, empty, retry, chart and table "+width+"px");
   } finally {if(release)release();await context.close();}
  }
 } finally {await browser.close();}
});
