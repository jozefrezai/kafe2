"use strict";
const assert=require("node:assert/strict"),path=require("node:path");
const { chromium }=require("playwright-core");
const dates={
 "2026-12-10":"۱۴۰۵/۰۹/۱۹", "2026-12-11":"۱۴۰۵/۰۹/۲۰",
 "2026-12-19":"۱۴۰۵/۰۹/۲۸","2026-12-20":"۱۴۰۵/۰۹/۲۹","2026-12-21":"۱۴۰۵/۰۹/۳۰",
 "2024-03-19":"۱۴۰۲/۱۲/۲۹","2024-03-20":"۱۴۰۳/۰۱/۰۱",
 "2025-03-20":"۱۴۰۳/۱۲/۳۰","2025-03-21":"۱۴۰۴/۰۱/۰۱",
 "1900-01-01":"۱۲۷۸/۱۰/۱۱","9998-12-31":"۹۳۷۷/۱۰/۱۱"
};
const lines=require("node:readline").createInterface({input:process.stdin}); const input=lines[Symbol.asyncIterator]();
const origin="https://localhost",output=process.argv[2];
if(!output)throw Error("Evidence directory is required");
(async()=>{
 const options=JSON.parse((await input.next()).value);
 const browser=await chromium.launch({channel:process.env.UI13_REPORT_BROWSER_CHANNEL||"chrome",headless:true});
 try {
  const page=await browser.newPage({viewport:{width:390,height:900},serviceWorkers:"block"});
  page.setDefaultTimeout(7500);
  let queue=Promise.resolve(),pauseFinance=null,pauseReport=null,reportRequests=0;
  const errors=[],financeDownloads=[];
  page.on("pageerror",e=>errors.push(e.message));
  await page.context().route("**/*",route=>{
   const req=route.request(), url=new URL(req.url());
   if(url.origin!==origin) return route.abort();
   if(url.pathname==="/ui13/organization/manager/reports")reportRequests++;
   if(req.method()!=="GET") assert.equal(req.headers().origin,origin);
   return queue=queue.then(async()=>{
    console.log(JSON.stringify({path:url.pathname+url.search,method:req.method(),body:req.postData(),ifMatch:req.headers()["if-match"]}));
    const r=JSON.parse((await input.next()).value);
    const headers=r.csp?{"Content-Security-Policy":r.csp}:{};
    if(r.attachment)headers["Content-Disposition"]=r.attachment;
    if(url.pathname==="/ui13/organization/manager/reports/finance"&&["xlsx","settlement-xlsx","invoice-xlsx"].includes(url.searchParams.get("format"))){
      financeDownloads.push({url:url.href,status:r.status,type:r.type,attachment:r.attachment});
    }
    if(url.pathname==="/ui13/organization/manager/reports"&&url.searchParams.get("format")==="xlsx"){
      financeDownloads.push({url:url.href,status:r.status,type:r.type,attachment:r.attachment});
    }
    if(r.etag)headers.ETag=r.etag;
    if(pauseFinance&&url.pathname==="/ui13/organization/manager/reports/finance"&&!url.searchParams.has("format")){
     const pause=pauseFinance;pauseFinance=null;pause.arrived();await pause.held;
    }
    if(pauseReport&&url.pathname===pauseReport.pathname){
     const pause=pauseReport;pauseReport=null;pause.arrive();await pause.held;
    }
    await route.fulfill({status:r.status,headers,contentType:r.type||"text/plain",body:Buffer.from(r.body,"base64")});
   });
  });
  await page.goto(origin+"/admin/login");
  await page.setViewportSize({width:1366,height:900});
  const [signinStory,signinAuth]=await Promise.all([page.locator(".role-story").boundingBox(),page.locator(".role-auth").boundingBox()]);
  assert.ok(signinStory&&signinAuth&&Math.abs(signinStory.y-signinAuth.y)<4&&signinStory.x>=signinAuth.x+signinAuth.width-2,
    "signed-out desktop branding still has its original two-column layout");
  await page.setViewportSize({width:390,height:900});
  const open=page.locator("#manager-report-open"), account=page.locator("#portal-account");
  assert.equal(await open.isVisible(),false);
  await page.locator("#portal-login").fill(options.login);
  await page.locator("#portal-password").fill(options.password);
  await page.locator("#portal-code").fill(options.code);
  await page.locator("#portal-submit").click();
  await account.waitFor();
  await open.waitFor();
  await open.click();
  const rows=page.locator("#manager-report-rows li"), status=page.locator("#manager-report-status");
  await page.locator("#manager-report-title").waitFor();
  const layout=page.locator("#manager-report-layout"),widgets=page.locator("#manager-report-widgets");
  assert.equal(await layout.isVisible(),false);
  const exportLink=page.locator("#manager-report-xlsx"),printLink=page.locator("#manager-report-print");
  assert.equal(await exportLink.isVisible(),false);
  const fromInput=page.locator("#manager-report-from"),throughInput=page.locator("#manager-report-through");
  assert.match(await fromInput.inputValue(),/^[۰-۹]{4}\/[۰-۹]{2}\/[۰-۹]{2}$/u);
  assert.equal(await fromInput.inputValue(),await throughInput.inputValue());
  async function filter(start,end,expectedStatus,startText=dates[start],endText=dates[end]){
   await fromInput.fill(startText);
   await throughInput.fill(endText);
   const request=page.waitForResponse(r=>new URL(r.url()).pathname==="/ui13/organization/manager/reports");
   await page.locator("#manager-report-apply").click();
   const r=await request;
   assert.equal(r.status(),expectedStatus);
   const p=new URL(r.url()).searchParams;
   assert.equal(p.get("from"),start);assert.equal(p.get("through"),end);
   await page.waitForFunction(()=>!document.querySelector("#manager-report-apply").disabled);
   return r;
  }
  async function rejectDraft(from,through,target,message){
   await fromInput.fill(from);await throughInput.fill(through);
   const before=reportRequests;
   await page.locator("#manager-report-apply").click();
   assert.match(await status.innerText(),message);
   assert.equal(await target.getAttribute("aria-invalid"),"true");
   assert.equal(reportRequests,before);
   assert.equal(await exportLink.getAttribute("href"),null);
  }
  for(const [a,b,x,y] of [
   ["2024-03-19","2024-03-20","١٤٠٢/١٢/٢٩","1403/1/1"],
   ["2025-03-20","2025-03-21","۱۴۰۳۱۲۳۰","14040101"],
   ["1900-01-01","1900-01-01"],
   ["9998-12-31","9998-12-31"]
  ]){
   await filter(a,b,200,x,y);
   assert.equal(await fromInput.inputValue(),dates[a]);assert.equal(await throughInput.inputValue(),dates[b]);
  }
  for(const bad of ["۱۴۰۲/۱۲/۳۰","۱۴۰۳/۰۷/۳۱","۱۲۷۸/۱۰/۱۰","۹۳۷۷/۱۰/۱۲","2026-12-19",""])
   await rejectDraft(bad,dates["2026-12-19"],fromInput,/تاریخ شمسی معتبر/u);
  await rejectDraft("۱۴۰۳/۱۲/۰۱","۱۴۰۴/۰۱/۰۲",throughInput,/۳۱ روز/u);
  console.error("PASS Persian date conversion: exact ISO requests, leap and nonleap Nowruz, digit sets, Gregorian bounds, and invalid drafts send nothing");
  async function checkExportActions(xlsx,print,width,label){
   assert.equal(await xlsx.locator("..").getAttribute("class"),"manager-export-actions");
   assert.equal(await print.locator("..").getAttribute("class"),"manager-export-actions");
   const [first,second]=await Promise.all([xlsx.boundingBox(),print.boundingBox()]);
   assert.ok(first&&second&&first.height>=44&&second.height>=44,"44px export link targets");
   const gap=second.y-(first.y+first.height);
   const inlineGap=Math.max(first.x,second.x)-Math.min(first.x+first.width,second.x+second.width);
   assert.ok(width<=520?gap>=4:Math.max(gap,inlineGap)>=4,"distinct touch targets");
   assert.ok([first,second].every(r=>r.x>=0&&r.x+r.width<=width),"export links are within the viewport");
   await xlsx.focus();
   await page.keyboard.press("Tab");
   assert.equal(await print.evaluate(a=>document.activeElement===a&&a.matches(":focus-visible")&&getComputedStyle(a).outlineStyle!=="none"),true);
   console.error("PASS export touch targets and keyboard focus "+label+" "+options.scope+" at "+width+"px");
  }
  async function checkReportSpace(){
   const report=page.locator("#manager-report-panel"), auth=page.locator(".role-auth"), story=page.locator(".role-story");
   for(const width of [768,1024,1366]){
    await page.setViewportSize({width,height:900});
    const [r,a,s]=await Promise.all([report.boundingBox(),auth.boundingBox(),story.boundingBox()]);
    assert.ok(r&&a&&s);
    assert.ok(r.width>=width*.72&&r.x>=0&&r.x+r.width<=width,"manager reports should use at least 72% of desktop viewport");
    assert.ok(s.height<240&&a.y>=s.y+s.height-1,"branding stays in a short banner above the authenticated report");
    assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
    console.error("PASS wide authenticated manager report "+options.scope+" at "+width+"px");
   }
   await page.setViewportSize({width:390,height:900});
  }
  await checkReportSpace();
  for(const width of [390,1366]){
   await page.setViewportSize({width,height:900});
   const r=await filter("2026-12-19","2026-12-19",200), model=await r.json();
   const regional=options.scope==="B";
   assert.deepEqual(model.branches.map(x=>x.name),regional?["Report branch B","Report branch B second"]:["Report branch A"]);
   assert.deepEqual(model.branches.map(x=>[x.bookingRecords,x.arrived,x.cancelled,x.noShow]),regional?[[1,0,0,0],[2,1,1,0]]:[[3,1,1,1]]);
   assert.equal(await rows.count(),regional?2:1);
   assert.equal(model.previousFrom,"2026-12-18");
   assert.equal(model.previousThrough,"2026-12-18");
   assert.equal(await exportLink.isVisible(),true);
   const link=new URL(await exportLink.getAttribute("href"),origin);
   assert.equal(link.pathname,"/ui13/organization/manager/reports");
   assert.deepEqual(Object.fromEntries(link.searchParams),{from:"2026-12-19",through:"2026-12-19",format:"xlsx"});
   const file=await page.evaluate(async url=>{
    const f=await fetch(url,{cache:"no-store"});
    return [f.status,f.headers.get("content-type"),[...new Uint8Array(await f.arrayBuffer()).slice(0,4)]];
   },link.href);
   assert.deepEqual(file,[200,"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",[80,75,3,4]]);
   const bookingDownloadReady=page.waitForEvent("download");
   await exportLink.click();
   const bookingDownload=await bookingDownloadReady;
   const bookingAttachment=financeDownloads.findLast(w=>w.url===link.href);
   assert.ok(bookingAttachment);
   assert.equal(bookingAttachment.status,200);
   assert.equal(bookingAttachment.type,"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
   assert.match(bookingAttachment.attachment||"",/^attachment;.*filename="?branch-booking-report\.xlsx"?/i);
   assert.equal(bookingDownload.suggestedFilename(),"branch-booking-report.xlsx");
   assert.equal(await bookingDownload.failure(),null);
   assert.deepEqual([...require("node:fs").readFileSync(await bookingDownload.path()).slice(0,4)],[80,75,3,4]);
   console.error("PASS booking workbook click and suggested filename "+options.scope+" at "+width+"px");
   await checkExportActions(exportLink,printLink,width,"booking");
   const printUrl=new URL(await printLink.getAttribute("href"),origin);
   assert.deepEqual(Object.fromEntries(printUrl.searchParams),{from:"2026-12-19",through:"2026-12-19",format:"print"});
   const popupReady=page.waitForEvent("popup");
   await printLink.click();
   const popup=await popupReady;
   try{
    await popup.waitForLoadState();
    assert.equal(popup.url(),printUrl.href);
    assert.deepEqual(await popup.locator("tbody tr").evaluateAll(rows=>rows.map(row=>[...row.cells].map(c=>c.textContent))),
     model.branches.map(b=>[b.name,...["bookingRecords","previousBookingRecords","arrived","cancelled","noShow",
      "held","confirmed","expired","transferred"].map(k=>String(b[k]))]));
    assert.equal(await popup.evaluate(()=>document.documentElement.dir),"rtl");
    await popup.emulateMedia({media:"print"});
    assert.equal(await popup.locator(".screen").isVisible(),false);
    const pdf=await popup.pdf({path:path.join(output,"manager-report-print-"+options.scope+"-"+width+".pdf"),preferCSSPageSize:true});
    assert.equal(pdf.subarray(0,5).toString(),"%PDF-");
    assert.ok(pdf.length>512&&pdf.subarray(-32).toString().includes("%%EOF"));
   }finally{await popup.close();}
   console.error("PASS scoped printable booking counts and Chrome PDF "+options.scope+" at "+width+"px");
   const through=page.locator("#manager-report-through");
   await through.fill(dates["2026-12-20"]);
   assert.equal(await exportLink.isVisible(),false);
   assert.equal(await exportLink.getAttribute("href"),null);
   assert.equal(await printLink.isVisible(),false);
   assert.equal(await printLink.getAttribute("href"),null);
   await through.fill(dates["2026-12-19"]);
   assert.equal(await rows.count(),0);
   await filter("2026-12-19","2026-12-19",200);
   const earlier=rows.locator(".manager-booking-period");
   assert.equal(await earlier.count(),model.branches.length);
   for(const [index,row] of model.branches.entries()){
     const line=await earlier.nth(index).innerText();
     const nf=new Intl.NumberFormat("fa-IR");
     assert.ok(line.includes(nf.format(row.previousBookingRecords)+" رزرو"));
     assert.ok(line.includes(row.bookingRecords===row.previousBookingRecords?"بدون تغییر":(row.bookingRecords>row.previousBookingRecords?"افزایش ":"کاهش ")+nf.format(Math.abs(row.bookingRecords-row.previousBookingRecords))));
   }
   const next=await filter("2026-12-20","2026-12-20",200);
   assert.deepEqual((await next.json()).branches.map(x=>x.previousBookingRecords),regional?[1,2]:[3]);
   assert.ok((await earlier.first().innerText()).includes("کاهش"));
   await filter("2026-12-19","2026-12-19",200);
   console.error("PASS prior-window period and positive/negative deltas "+options.scope+" at "+width+"px");
   const labels=rows.locator(".manager-booking-more");
   assert.equal(await labels.count(),model.branches.length);
   for(const [index,row] of model.branches.entries()){
     assert.equal(row.bookingRecords,["held","confirmed","arrived","cancelled","noShow","expired","transferred"].reduce((sum,k)=>sum+row[k],0));
     const nums=(await labels.nth(index).innerText()).match(/[۰-۹]+/gu);
     assert.deepEqual(nums,["held","confirmed","expired","transferred"].map(k=>new Intl.NumberFormat("fa-IR").format(row[k])));
   }
   console.error("PASS booking status breakdown scope "+options.scope+" at "+width+"px");
   const comparison=page.locator("#manager-report-comparison"), bars=rows.locator("meter");
   assert.equal(await comparison.isVisible(),regional);
   assert.deepEqual(await bars.evaluateAll(all=>all.map(x=>[x.value,x.max,x.getAttribute("aria-hidden")])),regional?[[1,2,"true"],[2,2,"true"]]:[]);
   assert.deepEqual((await rows.first().locator("p").first().innerText()).match(/[۰-۹]+/gu),regional?["۱","۰","۰","۰"]:["۳","۱","۱","۱"]);
   assert.equal(model.profitStatus,"notCalculated");
   assert.match(await status.innerText(),/سود.*محاسبه/);
   assert.equal(model.branches.some(x=>["grossRial","netRial","profit"].some(k=>k in x)),false);
   assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
   const finance=page.locator("#manager-report-finance");
   const financeValue=page.locator("#manager-report-finance-value");
   const financeXlsx=page.locator("#manager-report-finance-xlsx");
   assert.equal(await finance.isVisible(),options.scope==="B");
   assert.equal(await financeXlsx.isVisible(),regional);
   if(regional){
    const href=new URL(await financeXlsx.getAttribute("href"),origin);
    assert.deepEqual(Object.fromEntries(href.searchParams),{from:"2026-12-19",through:"2026-12-19",format:"xlsx"});
    const downloadReady=page.waitForEvent("download");
    await financeXlsx.click();
    const download=await downloadReady;
    const delivered=financeDownloads.find(witness=>witness.url===href.href);
    assert.ok(delivered,"download went through the authenticated app bridge");
    assert.equal(delivered.status,200);
    assert.equal(delivered.type,"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    assert.match(delivered.attachment||"",/^attachment;.*filename="?platform-net-revenue\.xlsx"?/i);
    assert.equal(download.suggestedFilename(),"platform-net-revenue.xlsx");
    assert.equal(await download.failure(),null);
    const bytes=require("node:fs").readFileSync(await download.path());
    assert.deepEqual([...bytes.slice(0,4)],[80,75,3,4]);
   }else assert.equal(await financeXlsx.getAttribute("href"),null);
   const financePrint=page.locator("#manager-report-finance-print");
   assert.equal(await financePrint.isVisible(),regional);
   if(regional){
    await checkExportActions(financeXlsx,financePrint,width,"revenue");
    async function checkRevenuePrint(from,through,branch,expected,scopeText,save){
     const href=new URL(await financePrint.getAttribute("href"),origin);
     assert.equal(href.pathname,"/ui13/organization/manager/reports/finance");
     assert.deepEqual(Object.fromEntries(href.searchParams),{from,through,...(branch?{branchId:branch}:{}),format:"print"});
     const opened=page.waitForEvent("popup");await financePrint.click();
     const preview=await opened;
     try{
      await preview.waitForLoadState();assert.equal(preview.url(),href.href);
      assert.equal(await preview.evaluate(()=>document.documentElement.dir),"rtl");
      assert.deepEqual(await preview.locator("tbody tr td:nth-child(2)").allTextContents(),expected);
      const text=await preview.locator("body").innerText();
      assert.match(text,/سود نیست/u);assert.ok(text.includes(scopeText));
      assert.doesNotMatch(text,/fixture-private|@sample/u);
      await preview.emulateMedia({media:"print"});
      assert.equal(await preview.locator(".screen").isVisible(),false);
      if(save){
       const pdf=await preview.pdf({path:path.join(output,"manager-revenue-print-"+width+".pdf"),preferCSSPageSize:true});
       assert.equal(pdf.subarray(0,5).toString(),"%PDF-");
       assert.ok(pdf.length>512&&pdf.subarray(-32).toString().includes("%%EOF"));
      }
     }finally{await preview.close();}
    }
    await checkRevenuePrint("2026-12-19","2026-12-19","",["8000.0"],"تمام شعب مجاز مالی",true);
    const badScope=await page.evaluate(async ()=>(await fetch("/ui13/organization/manager/reports/finance?from=2026-12-19&through=2026-12-19&branchId=ffffffff-ffff-ffff-ffff-ffffffffffff&format=print")).status);
    assert.equal(badScope,400);
    await page.locator("#manager-report-branch").selectOption(model.branches[0].id);
    assert.equal(await financePrint.getAttribute("href"),null);
    await filter("2026-12-20","2026-12-21",200);
    await checkRevenuePrint("2026-12-20","2026-12-21",model.branches[0].id,["-2000.0","0.0"],model.branches[0].name,false);
    await page.locator("#manager-report-branch").selectOption("");
    assert.equal(await financePrint.getAttribute("href"),null);
    await filter("2026-12-19","2026-12-19",200);
   }else{
    assert.equal(await financePrint.getAttribute("href"),null);
    const denial=await page.evaluate(async ()=>(await fetch("/ui13/organization/manager/reports/finance?from=2026-12-19&through=2026-12-19&format=print")).status);
    assert.equal(denial,403);
   }
   console.error("PASS manager net-revenue printable popup and Chrome PDF "+options.scope+" at "+width+"px");
   const sales=page.locator("#manager-checkout-sales");
   assert.equal(await sales.isVisible(),regional);
   if(regional){
    await sales.locator("summary").click();
    assert.match(await sales.locator("#manager-checkout-sales-total").innerText(),/۱٬۳۴۰٫۱ تومان از ۳ تراکنش/u);
    assert.match(await sales.locator("#manager-checkout-sales-peak").innerText(),/بوشهر: ۰؛ ۲ تراکنش/u);
    assert.equal(await sales.locator("#manager-checkout-sales-days li").count(),1);
    const previous=sales.locator("#manager-checkout-sales-previous");
    assert.match(await previous.innerText(),/فروش ناخالص.*دورهٔ قبل.*۲۵۰٫۱ تومان؛ اختلاف این دوره: \+۱٬۰۹۰ تومان/u);
    assert.doesNotMatch(await previous.innerText(),/درصد|درآمد|سود/u);
    const ranks=sales.locator("#manager-checkout-sales-branches li");
    assert.deepEqual(await ranks.locator("bdi").allTextContents(),["Report branch B","Report branch B second"]);
    assert.match(await ranks.nth(0).innerText(),/۱٬۲۴۰٫۱ تومان در ۲ تراکنش/u);
    assert.match(await ranks.nth(1).innerText(),/۱۰۰ تومان در ۱ تراکنش/u);
    assert.equal(await sales.locator("time").getAttribute("datetime"),"2026-12-19");
    assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
   }
   if(!regional)assert.equal(await page.locator("#manager-checkout-sales-previous").isVisible(),false);
   console.error("PASS gross checkout exact prior-window amount and permission "+options.scope+" at "+width+"px");
   console.error("PASS gross checkout amount, peak hour, Iran date and scope "+options.scope+" at "+width+"px");
   const attempts=page.locator(".manager-gateway-attempt-summary");
   assert.equal(await attempts.count(),regional?1:0);
   if(regional){
    assert.match(await attempts.innerText(),/درگاه.*نه تعداد سفارش/u);
    const digits=new Intl.NumberFormat("fa-IR");
    assert.deepEqual((await attempts.innerText()).match(/\p{Decimal_Number}+/gu), [2,0,0,1,0,1,0].map(x=>digits.format(x)));
   }
   console.error("PASS gateway display and restricted scope "+options.scope+" at "+width+"px");
   const activity=page.locator("#manager-report-activity");
   assert.equal(await activity.isVisible(),true);
   assert.deepEqual(await activity.locator("bdi").allTextContents(),regional?["Report branch B second","Report branch B","Report branch B","Report branch B","Report branch B","Report branch B","Report branch B"]:["Report branch A"]);
   assert.deepEqual(await activity.locator("time").evaluateAll(nodes=>nodes.map(el=>Date.parse(el.dateTime))),
       regional?[Date.parse("2026-12-19T15:30:00Z"),Date.parse("2026-12-19T07:30:00Z"),Date.parse("2026-12-19T03:30:00Z"),Date.parse("2026-12-19T02:30:00Z"),Date.parse("2026-12-19T01:30:00Z"),Date.parse("2026-12-18T20:31:00Z"),Date.parse("2026-12-18T20:30:00Z")]:[Date.parse("2026-12-18T20:30:00Z")]);
   assert.ok((await activity.innerText()).includes(regional?"تعلیق شعبه":"رد پروندهٔ شعبه"));
   assert.equal(await activity.locator("li").filter({hasText:"ثبت شعبه توسط بازاریاب"}).count(),regional?1:0);
   for(const [label,hour] of [["توقف پیشنهاد تخفیف","03"],["رد پیشنهاد تخفیف","01"],["تأیید موقعیت شعبه","02"],["تأیید بازگشت وجه عدم مراجعه","07"]]){
    const matches=activity.locator("li").filter({hasText:label});
    assert.equal(await matches.count(),regional?1:0);
    if(regional){
     assert.equal(await matches.locator("bdi").innerText(),"Report branch B");
     assert.equal(Date.parse(await matches.locator("time").getAttribute("datetime")),Date.parse("2026-12-19T"+hour+":30:00Z"));
    }
   }
   assert.ok(!(await activity.innerText()).includes("fixture-private"));
   assert.doesNotMatch(await activity.innerText(),/fixture-hidden|fixture-secret|رد بازگشت وجه عدم مراجعه/u);
   console.error("PASS scoped latest branch decision list, time and privacy "+options.scope+" at "+width+"px");
   const marketers=page.locator("#manager-report-marketers"), marketerRows=marketers.locator("li");
   assert.equal(await marketers.isVisible(),true);
   assert.deepEqual(model.marketerComparison.items.map(x=>[x.ordinal,x.introduced,x.assigned]),regional?[[1,1,1],[2,0,1]]:[]);
   assert.equal(await marketerRows.count(),regional?2:0);
   assert.match(await marketers.innerText(),/واگذاری‌ها وضعیت فعلی/u);
   if(regional){
    assert.match(await marketerRows.nth(0).innerText(),/بازاریاب ۱؛ معرفی در بازه: ۱ · واگذاری فعلی: ۱/u);
    assert.match(await marketerRows.nth(1).innerText(),/بازاریاب ۲؛ معرفی در بازه: ۰ · واگذاری فعلی: ۱/u);
   }else assert.match(await marketers.innerText(),/معرفی در بازه یا واگذاری فعلی یافت نشد/u);
   assert.doesNotMatch(await marketers.innerText(),/fixture-hidden|@sample/u);
   console.error("PASS marketer comparison anonymous and permission scoped "+options.scope+" at "+width+"px");
   const growth=page.locator("#manager-report-growth"),growthRows=growth.locator("li");
   assert.equal(await growth.isVisible(),regional);
   if(regional){
    assert.equal(await growthRows.count(),1);
    assert.equal(await growthRows.first().locator("time").getAttribute("datetime"),"2026-12-19");
    assert.match(await growthRows.first().innerText(),/۲ حساب ثبت‌شده/u);
    assert.match(await growth.innerText(),/کامل بودن سوابق تاریخی معلوم نیست/u);
    assert.match(await growth.innerText(),/به شهر یا شعبه منتسب نیست/u);
    assert.match(await growth.locator("#manager-report-growth-status").innerText(),/دورهٔ قبل.*۱ حساب ثبت‌شده/u);
   }else assert.equal(await growthRows.count(),0);
   const growthExport=growth.locator("#manager-report-growth-xlsx");
   assert.equal(await growthExport.isVisible(),regional);
   if(regional){
    const href=new URL(await growthExport.getAttribute("href"),page.url());
    assert.match(href.pathname,/\/reports\/customer-growth$/u);
    assert.deepEqual(Object.fromEntries(href.searchParams),{from:"2026-12-19",through:"2026-12-19",format:"xlsx"});
    const ready=page.waitForEvent("download");
    await growthExport.click();
    assert.equal((await ready).suggestedFilename(),"customer-growth.xlsx");
   }else assert.equal(await growthExport.getAttribute("href"),null);
   const growthPrint=growth.locator("#manager-report-growth-print");
   assert.equal(await growthPrint.isVisible(),regional);
   if(regional){
    const xlsxUrl=new URL(await growthExport.getAttribute("href"),page.url());
    const printUrl=new URL(await growthPrint.getAttribute("href"),page.url());
    xlsxUrl.searchParams.set("format","print");
    assert.equal(printUrl.href,xlsxUrl.href);
    const opened=page.waitForEvent("popup");await growthPrint.click();
    const preview=await opened;
    try{
     await preview.waitForLoadState();assert.equal(preview.url(),printUrl.href);
     assert.equal(await preview.evaluate(()=>document.documentElement.dir),"rtl");
     assert.equal(await preview.locator("tbody tr").count(),await growthRows.count());
     const pdf=await preview.pdf({path:path.join(output,"manager-growth-print-"+options.scope+"-"+width+".pdf"),preferCSSPageSize:true});
     assert.equal(pdf.subarray(0,5).toString(),"%PDF-");
    }finally{await preview.close();}
   }else assert.equal(await growthPrint.getAttribute("href"),null);
   console.error("PASS customer growth XLSX and print PDF: same range and no out-of-scope link "+options.scope+" at "+width+"px");
   console.error("PASS global-only growth visibility and recorded counts "+options.scope+" at "+width+"px");
   const orderRows=page.locator(".manager-registered-orders-summary");
   assert.equal(await orderRows.count(),regional?1:0);
   if(regional){
    assert.match(await orderRows.innerText(),/سفارش‌های ثبت‌شده.*وضعیت فعلی رزرو مرتبط/u);
    const digits=new Intl.NumberFormat("fa-IR");
    assert.deepEqual((await orderRows.innerText()).match(/\p{Decimal_Number}+/gu), [2,0,1,1,0,0,0,0].map(x=>digits.format(x)));
   }
   console.error("PASS purchase cohort and restricted scope "+options.scope+" at "+width+"px");
   const invoiceSummary=page.locator(".manager-latest-invoice-summary");
   assert.equal(await invoiceSummary.count(),regional?1:0);
   if(regional){
    const digits=new Intl.NumberFormat("fa-IR");
    const content=await invoiceSummary.innerText();
    assert.match(content,/آخرین فاکتور سفارش‌های ثبت‌شده.*نه وضعیت پرداخت/u);
    assert.deepEqual(content.match(/\p{Decimal_Number}+/gu), [2,1,0,1,0,0].map(x=>digits.format(x)));
   }
   console.error("PASS latest invoice status summary, one per purchase and restricted visibility "+options.scope+" at "+width+"px");
   const invoiceXlsx=page.locator("#manager-invoice-xlsx"),invoicePrint=page.locator("#manager-invoice-print");
   for(const a of [invoiceXlsx,invoicePrint]) assert.equal(await a.isVisible(),regional);
   if(regional){
    await checkExportActions(invoiceXlsx,invoicePrint,width,"invoice");
    const href=new URL(await invoiceXlsx.getAttribute("href"),origin);
    assert.deepEqual(Object.fromEntries(href.searchParams),{from:"2026-12-19",through:"2026-12-19",format:"invoice-xlsx"});
    const downloadReady=page.waitForEvent("download");
    await invoiceXlsx.click();
    const download=await downloadReady;
    assert.equal(download.suggestedFilename(),"latest-invoice-counts.xlsx");
    assert.equal(await download.failure(),null);
    const delivered=financeDownloads.findLast(w=>w.url===href.href);
    assert.equal(delivered.status,200);
    assert.equal(delivered.type,"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    assert.match(delivered.attachment||"",/^attachment;.*filename="?latest-invoice-counts\.xlsx"?/i);
    assert.deepEqual([...require("node:fs").readFileSync(await download.path()).slice(0,4)],[80,75,3,4]);
    const opened=page.waitForEvent("popup");await invoicePrint.click();const preview=await opened;
    try{
     await preview.waitForLoadState();
     const url=new URL(preview.url());
     assert.deepEqual(Object.fromEntries(url.searchParams),{from:"2026-12-19",through:"2026-12-19",format:"invoice-print"});
     assert.deepEqual(await preview.locator("tbody td").allTextContents(),["2","1","0","1","0","0"]);
     assert.match(await preview.locator("body").innerText(),/این گزارش وضعیت پرداخت نیست/u);
     assert.equal(await preview.evaluate(()=>document.documentElement.dir),"rtl");
     await preview.emulateMedia({media:"print"});
     const pdf=await preview.pdf({path:path.join(output,"manager-invoice-print-"+width+".pdf"),preferCSSPageSize:true});
     assert.equal(pdf.subarray(0,5).toString(),"%PDF-");
    }finally{await preview.close();}
    await through.fill(dates["2026-12-20"]);
    for(const a of [invoiceXlsx,invoicePrint]){
     assert.equal(await a.getAttribute("href"),null);assert.equal(await a.isVisible(),false);
    }
    await filter("2026-12-19","2026-12-19",200);
    await invoiceXlsx.waitFor();
   }else{
    for(const a of [invoiceXlsx,invoicePrint])assert.equal(await a.getAttribute("href"),null);
   }
   console.error("PASS latest invoice export scope, real attachment and static print "+options.scope+" at "+width+"px");
   const settlementPrint=page.locator("#manager-settlement-print");
   const settlementXlsx=page.locator("#manager-settlement-xlsx");
   assert.equal(await settlementXlsx.isVisible(),regional);
   if(regional){
    const href=new URL(await settlementXlsx.getAttribute("href"),origin);
    assert.equal(href.pathname,"/ui13/organization/manager/reports/finance");
    assert.deepEqual(Object.fromEntries(href.searchParams),{from:"2026-12-19",through:"2026-12-19",format:"settlement-xlsx"});
    const ready=page.waitForEvent("download");
    await settlementXlsx.click();
    assert.equal((await ready).suggestedFilename(),"settlement-counts.xlsx");
    const delivered=financeDownloads.find(witness=>witness.url===href.href);
    assert.ok(delivered,"settlement download went through the authenticated app bridge");
    assert.equal(delivered.status,200);
    assert.equal(delivered.type,"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    assert.match(delivered.attachment||"",/^attachment;.*filename="?settlement-counts\.xlsx"?/i);
   }else assert.equal(await settlementXlsx.getAttribute("href"),null);
   assert.equal(await settlementPrint.isVisible(),regional);
   if(regional){
    async function checkSettlementPopup(from,through,branch,expected,scope,save){
     if(!branch&&from==="2026-12-19") await checkExportActions(settlementXlsx,settlementPrint,width,"settlement");
     const href=new URL(await settlementPrint.getAttribute("href"),origin);
     assert.equal(href.pathname,"/ui13/organization/manager/reports/finance");
     assert.deepEqual(Object.fromEntries(href.searchParams),{from,through,...(branch?{branchId:branch}:{}),format:"settlement-print"});
     const opened=page.waitForEvent("popup");await settlementPrint.click();const preview=await opened;
     try{
      await preview.waitForLoadState();assert.equal(preview.url(),href.href);
      assert.equal(await preview.evaluate(()=>document.documentElement.dir),"rtl");
      assert.deepEqual(await preview.locator("tbody td").allTextContents(),expected);
      const text=await preview.locator("body").innerText();
      assert.match(text,/تاریخ واجد شرایط شدن/u);assert.ok(text.includes(scope));
      assert.doesNotMatch(text,/fixture-private|@sample/u);
      await preview.emulateMedia({media:"print"});assert.equal(await preview.locator(".screen").isVisible(),false);
      if(save){
       const pdf=await preview.pdf({path:path.join(output,"manager-settlement-print-"+width+".pdf"),preferCSSPageSize:true});
       assert.equal(pdf.subarray(0,5).toString(),"%PDF-");
       assert.ok(pdf.length>512&&pdf.subarray(-32).toString().includes("%%EOF"));
      }
     }finally{await preview.close();}
    }
    await checkSettlementPopup("2026-12-19","2026-12-19","",["1","1","0","0","0","0"],"تمام شعب مجاز مالی",true);
    await page.locator("#manager-report-branch").selectOption(model.branches[1].id);
    assert.equal(await settlementPrint.getAttribute("href"),null);
    assert.equal(await settlementXlsx.getAttribute("href"),null);
    await filter("2026-12-19","2026-12-19",200);
    assert.deepEqual(Object.fromEntries(new URL(await settlementXlsx.getAttribute("href"),origin).searchParams),
      {from:"2026-12-19",through:"2026-12-19",branchId:model.branches[1].id,format:"settlement-xlsx"});
    await checkSettlementPopup("2026-12-19","2026-12-19",model.branches[1].id,["0","0","0","0","0","0"],model.branches[1].name,false);
    await page.locator("#manager-report-branch").selectOption("");
    assert.equal(await settlementPrint.getAttribute("href"),null);
    await filter("2026-12-19","2026-12-19",200);
   }else assert.equal(await settlementPrint.getAttribute("href"),null);
   console.error("PASS settlement-count XLSX download and stale href clearing "+options.scope+" at "+width+"px");
   console.error("PASS settlement-count printable popup with exact filter, no money or details "+options.scope+" at "+width+"px");
   const settlement=page.locator(".manager-settlement-summary");
   assert.equal(await settlement.count(),options.scope==="B"?1:0);
   if(options.scope==="B"){
    assert.match(await settlement.innerText(),/وضعیت فعلی تسویه‌های واجد شرایط در این بازه/);
    assert.deepEqual((await settlement.innerText()).match(/[۰-۹]+/gu),["۱","۱","۰","۰","۰","۰"]);
    assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
    assert.equal(await financeValue.textContent(),"۸٬۰۰۰ تومان");
    assert.match(await page.locator("#manager-report-finance-status").innerText(),/سود نیست/);
    const trend=page.locator("#manager-finance-trend"),timeline=trend.locator("li");
    assert.equal(await trend.isVisible(),false);
    await filter("2026-12-19","2026-12-21",200);
    assert.deepEqual(await timeline.locator("time").evaluateAll(all=>all.map(x=>x.dateTime)),
      ["2026-12-19","2026-12-20","2026-12-21"]);
    assert.deepEqual(await timeline.locator("bdi").allTextContents(),["۸٬۰۰۰ تومان","−۲٬۰۰۰ تومان","۰ تومان"]);
    assert.equal(await financeValue.textContent(),"۶٬۰۰۰ تومان");
    assert.deepEqual(await timeline.locator("meter").evaluateAll(all=>all.map(x=>[x.value,x.classList.contains("finance-negative")])),
      [[1000,false],[250,true],[0,false]]);
    assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
    await page.locator("html[data-brand-palette=ocean]").waitFor({state:"attached"});
    for(const scheme of ["light","dark"]){
      await page.emulateMedia({colorScheme:scheme});
      const tint=scheme==="light"?"rgb(7, 89, 133)":"rgb(125, 211, 252)";
      const renderedColors=async meters=>meters.evaluateAll(items=>items.map(m=>{
        const style=getComputedStyle(m);
        return [style.accentColor,style.getPropertyValue("--manager-report-bar").trim().toLowerCase()];
      }));
      const hex=scheme==="light"?"#075985":"#7dd3fc";
      assert.deepEqual(await renderedColors(bars),[[tint,hex],[tint,hex]]);
      assert.deepEqual(await renderedColors(timeline.locator("meter")),[[tint,hex],["rgb(193, 119, 65)","#c17741"],[tint,hex]]);
      console.error("PASS report chart palette, negative distinction and values "+width+" "+scheme);
      await page.screenshot({path:path.join(output,"trend-"+width+"-"+scheme+".png"),fullPage:true});
    }
    await filter("2026-12-19","2026-12-19",200);
    assert.equal(await trend.isVisible(),false);
    assert.equal(await timeline.count(),0);
    await filter("2026-12-20","2026-12-20",200);
    assert.equal(await financeValue.textContent(),"−۲٬۰۰۰ تومان");
    await filter("2026-12-10","2026-12-10",200);
    assert.equal(await financeValue.textContent(),"−۰٫۵ تومان");
    await filter("2026-12-10","2026-12-11",200);
    assert.deepEqual(await timeline.locator("time").evaluateAll(all=>all.map(x=>x.dateTime)),
      ["2026-12-10","2026-12-11"]);
    assert.deepEqual(await timeline.locator("bdi").allTextContents(),["−۰٫۵ تومان","۰ تومان"]);
    assert.equal(await financeValue.textContent(),"−۰٫۵ تومان");
    await filter("2026-12-20","2026-12-20",200);
    assert.equal(await financeValue.textContent(),"−۲٬۰۰۰ تومان");
    console.error("PASS fractional negative toman in the manager KPI "+width+"px");
   }else { assert.equal(await financeValue.textContent(),""); assert.equal(await page.locator("#manager-finance-trend li").count(),0); }

   await layout.waitFor();
   await layout.locator("summary").click();
   assert.equal(await layout.locator('[data-layout-key="finance"]').count(),regional?4:0);
   assert.equal(await layout.locator('[data-layout-key="growth"]').count(),regional?4:0);
   const activityToggle=layout.locator('[data-layout-key="activity"][data-layout-action="hide"]');
   await activityToggle.focus();
   await page.keyboard.press("Space");
   assert.equal(await activityToggle.getAttribute("aria-pressed"),"true");
   assert.equal(await activityToggle.evaluate(button=>button===document.activeElement),true);
   assert.equal(await activity.isVisible(),false);
   await filter("2026-12-19","2026-12-19",200);
   assert.equal(await activityToggle.getAttribute("aria-pressed"),"true");
   assert.equal(await activity.isVisible(),false);
   await activityToggle.click();
   assert.equal(await activity.isVisible(),true);
   const size=layout.locator('[data-layout-key="activity"][data-layout-action="size"]');
   await size.click();
   assert.equal(await size.getAttribute("aria-pressed"),"true");
   assert.equal(await activity.evaluate(x=>getComputedStyle(x).gridColumnStart),width===390?"span 2":"span 1");
   assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
   const last=await widgets.locator("section").evaluateAll(items=>[...items].filter(x=>x.parentElement.id==="manager-report-widgets"&&!x.hidden).at(-1)?.id);
   if(last!=="manager-report-activity"){
    await layout.locator('[data-layout-key="activity"][data-layout-action="down"]').click();
    assert.notEqual(await widgets.locator(":scope > section").first().getAttribute("id"),"manager-report-activity");
   }
   const save=layout.locator("#manager-report-layout-save");
   await page.waitForFunction(()=>!document.querySelector("#manager-report-layout-save").disabled);
   const layoutPath="/ui13/organization/manager/reports/layout";
   // Store an explicitly hidden activity; earlier layout checks left it visible.
   await activityToggle.click();
   assert.equal(await activityToggle.getAttribute("aria-pressed"),"true","draft hidden before saving");
   const saved=page.waitForResponse(r=>new URL(r.url()).pathname===layoutPath&&r.request().method()==="PUT");
   await save.click();
   assert.equal((await saved).status(),204);
   await layout.getByText("چیدمان در حساب شما ذخیره شد.",{exact:true}).waitFor();
   assert.equal(await size.getAttribute("aria-pressed"),"true");
   assert.equal(await activityToggle.getAttribute("aria-pressed"),"true");
   page.once("dialog", dialog=>dialog.accept());
   const reset=page.waitForResponse(r=>new URL(r.url()).pathname===layoutPath&&r.request().method()==="DELETE");
   await layout.locator("#manager-report-layout-reset").click();
   assert.equal((await reset).status(),204);
   await layout.getByText("چیدمان حساب بازنشانی شد.",{exact:true}).waitFor();
   assert.equal(await size.getAttribute("aria-pressed"),"false");
   assert.equal(await activityToggle.getAttribute("aria-pressed"),"false");
   assert.equal(await widgets.locator(":scope > section").first().getAttribute("id"),"manager-report-activity");
   await layout.locator("summary").click();
   console.error("PASS scoped session layout: order, size, hide, filter persistence, keyboard and reset "+options.scope+" at "+width+"px");
   await page.screenshot({path:path.join(output, "report-"+options.scope+"-"+width+".png"),fullPage:true});
   const branch=page.locator("#manager-report-branch");
   assert.equal(await branch.isEnabled(),true);
   assert.equal(await branch.locator("option").count(),regional?3:2);
   assert.equal(await branch.locator("option").nth(1).textContent(),"Report branch "+options.scope);
   const branchControls=rows.locator("button.manager-branch-drilldown");
   assert.equal(await branchControls.count(),regional?2:0);
   if(regional){
    await filter("2026-12-19","2026-12-21",200);
    await page.waitForFunction(()=>!document.querySelector("#manager-report-apply").disabled);
    const target=branchControls.nth(1);
    const name=await branch.locator("option").nth(2).textContent();
    assert.equal(await target.getAttribute("aria-label"),"جزئیات گزارش: "+name);
    assert.ok(await target.evaluate(x=>x.getBoundingClientRect().height>=44));
    const received=page.waitForResponse(r=>new URL(r.url()).pathname==="/ui13/organization/manager/reports");
    if(width===390)await target.locator("meter").click();
    else {await target.focus();await page.keyboard.press("Enter");}
    const result=await received;
    assert.equal(result.status(),200);
    const scopedParams={from:"2026-12-19",through:"2026-12-21",branchId:model.branches[1].id};
    assert.deepEqual(Object.fromEntries(new URL(result.url()).searchParams),scopedParams);
    assert.deepEqual((await result.json()).branches.map(x=>x.id),[model.branches[1].id]);
    await page.waitForFunction(()=>!document.querySelector("#manager-report-apply").disabled);
    assert.equal(await page.evaluate(()=>document.activeElement.id),"manager-report-title");
    assert.equal(await branch.inputValue(),model.branches[1].id);
    assert.equal(await fromInput.inputValue(),dates[scopedParams.from]);
    assert.equal(await throughInput.inputValue(),dates[scopedParams.through]);
    for(const [format,selector] of [["xlsx","#manager-report-xlsx"],["print","#manager-report-print"]]){
     assert.deepEqual(Object.fromEntries(new URL(await page.locator(selector).getAttribute("href"),origin).searchParams),{...scopedParams,format});
    }
    assert.equal(await branchControls.count(),0);
    await branch.selectOption("");
    await filter("2026-12-19","2026-12-19",200);
    await page.waitForFunction(()=>!document.querySelector("#manager-report-apply").disabled);
    assert.equal(await branchControls.count(),2);
    console.error("PASS chart drill-down: authorized branch, period, exports and recovery at "+width+"px");
   }
   await branch.selectOption(model.branches[0].id);
   assert.equal(await financeXlsx.isVisible(),false);
   assert.equal(await financeXlsx.getAttribute("href"),null);
   assert.equal(await growth.isVisible(),false); assert.equal(await growthRows.count(),0);
   const scoped=await filter("2026-12-19","2026-12-19",200);
   assert.equal(new URL(scoped.url()).searchParams.get("branchId"),model.branches[0].id);
   assert.deepEqual((await scoped.json()).branches,[model.branches[0]]); assert.equal(await bars.count(),0); assert.equal(await comparison.isVisible(),false);
   assert.equal(await marketerRows.count(),regional?1:0);
   if(regional){
    await financeXlsx.waitFor();
    assert.equal(new URL(await financeXlsx.getAttribute("href"),origin).searchParams.get("branchId"),model.branches[0].id);
   }
   const dayControls=page.locator("#manager-finance-trend button.manager-finance-day-filter");
   const dayBack=page.locator("#manager-finance-day-back");
   await filter("2026-12-19","2026-12-21",200);
   assert.equal(await dayBack.isVisible(),false);
   assert.equal(await dayControls.count(),regional?3:0);
   const dealerGrant=activity.locator("li").filter({hasText:"ثبت درخواست واگذاری بازاریاب"});
   const dealerRevoke=activity.locator("li").filter({hasText:"ثبت درخواست لغو واگذاری بازاریاب"});
   if(regional){
    await dealerGrant.waitFor();await dealerRevoke.waitFor();
    assert.equal(await dealerGrant.count(),1);assert.equal(await dealerRevoke.count(),1);
    for(const entry of [dealerGrant,dealerRevoke]){
     assert.equal(await entry.locator("bdi").innerText(),"Report branch B");
     assert.doesNotMatch(await entry.innerText(),/Offers\.Draft|Commission\.Configure/u);
    }
    assert.equal(Date.parse(await dealerGrant.locator("time").getAttribute("datetime")),Date.parse("2026-12-20T20:30:00Z"));
    console.error("PASS delegation report: exact current scope, duplicate suppression and redaction at "+width+"px");
   }else{
    assert.equal(await dealerGrant.count(),0);assert.equal(await dealerRevoke.count(),0);
   }
   const invoiceActivity=activity.locator("li").filter({hasText:"اصلاح فاکتور"});
   if(regional){
    await invoiceActivity.waitFor();
    assert.equal(await invoiceActivity.locator("bdi").innerText(),"Report branch B");
    assert.equal(Date.parse(await invoiceActivity.locator("time").getAttribute("datetime")),Date.parse("2026-12-20T20:30:00Z"));
    assert.doesNotMatch(await invoiceActivity.innerText(),/fixture-secret|777000/u);
   }else assert.equal(await invoiceActivity.count(),0);
   if(regional){
    async function applyDayByKey(control,key,from,through){
     const result=page.waitForResponse(r=>new URL(r.url()).pathname==="/ui13/organization/manager/reports/finance");
     await control.focus();await page.keyboard.press(key);
     const r=await result;
     assert.equal(r.status(),200);
     assert.deepEqual(Object.fromEntries(new URL(r.url()).searchParams),{from,through,branchId:model.branches[0].id});
     await page.waitForFunction(()=>!document.querySelector("#manager-report-apply").disabled);
     assert.equal(await branch.inputValue(),model.branches[0].id);
     assert.equal(await fromInput.inputValue(),dates[from]);assert.equal(await throughInput.inputValue(),dates[through]);
     assert.deepEqual(Object.fromEntries(new URL(await financeXlsx.getAttribute("href"),origin).searchParams),
       {from,through,branchId:model.branches[0].id,format:"xlsx"});
    }
    assert.match(await dayControls.nth(1).getAttribute("aria-label"),/فیلتر کل گزارش به/u);
    assert.ok(await dayControls.nth(1).evaluate(x=>x.getBoundingClientRect().height>=44));
    await applyDayByKey(dayControls.nth(1),"Enter","2026-12-20","2026-12-20");
    assert.equal(await dayControls.count(),0);assert.equal(await dayBack.isVisible(),true);
    assert.equal(await page.evaluate(()=>document.activeElement.id),"manager-report-title");
    assert.equal(await financeValue.textContent(),"−۲٬۰۰۰ تومان");
    await applyDayByKey(dayBack,"Space","2026-12-19","2026-12-21");
    assert.equal(await dayControls.count(),3);assert.equal(await dayBack.isVisible(),false);
    await applyDayByKey(dayControls.nth(2),"Space","2026-12-21","2026-12-21");
    assert.equal(await financeValue.textContent(),"۰ تومان");
    await branch.selectOption("");
    assert.equal(await dayBack.isVisible(),false);assert.equal(await dayControls.count(),0);
    // Pause delivery of one legitimate financial response, then invalidate its UI scope before it resolves.
    await branch.selectOption(model.branches[0].id);
    let resolveArrival,release;
    const arrived=new Promise(resolve=>{resolveArrival=resolve;});
    const held=new Promise(resolve=>{release=resolve;});
    pauseFinance={arrived:resolveArrival,held};
    const request=filter("2026-12-19","2026-12-21",200);
    try{
     await Promise.race([arrived,request.then(()=>{throw Error("Finance response was not held");})]);
     await branch.selectOption("");
     assert.equal(await financeXlsx.getAttribute("href"),null);
    }finally{release();}
    await request;
    assert.equal(await dayBack.isVisible(),false);assert.equal(await dayControls.count(),0);
    assert.equal(await financeXlsx.isVisible(),false);assert.equal(await financeXlsx.getAttribute("href"),null);
   }
   console.error("PASS finance chart applies single day keyboard, exact branch/XLSX, return, zero and stale reset "+options.scope+" at "+width+"px");
   console.error("PASS manager net-revenue workbook download and no stale scope "+options.scope+" at "+width+"px");
   await branch.selectOption("");
   // Hold valid base JSON, edit draft while network is pending, then prove only an explicit apply may paint.
   async function pauseNextReport(pathname,act){
    let arrive,release;
    const arrived=new Promise(resolve=>{arrive=resolve;});
    const held=new Promise(resolve=>{release=resolve;});
    pauseReport={pathname,arrive,held};
    const request=filter("2026-12-19","2026-12-21",200);
    try{
     await Promise.race([arrived,request.then(()=>{throw Error("Expected report was not held");})]);
     await act();
    }finally{release();}
    await request;
   }
   function dependentCount(){return page.locator("#manager-report-rows li,#manager-report-activity-rows li,#manager-report-marketers-rows li,#manager-report-growth-rows li,#manager-finance-trend-rows li").count();}
   await pauseNextReport("/ui13/organization/manager/reports",async()=>{
    await branch.selectOption(model.branches[0].id);
    await page.locator("#manager-report-through").fill(dates["2026-12-20"]);
   });
   assert.equal(await branch.inputValue(),model.branches[0].id);
   assert.equal(await page.locator("#manager-report-through").inputValue(),dates["2026-12-20"]);
   assert.equal(await dependentCount(),0);assert.equal(await exportLink.getAttribute("href"),null);
   assert.equal(await financeXlsx.getAttribute("href"),null);
   assert.match(await status.innerText(),/فیلترها تغییر کرده‌اند/u);
   const fromEdited=await filter("2026-12-19","2026-12-20",200);
   assert.equal(new URL(fromEdited.url()).searchParams.get("branchId"),model.branches[0].id);
   assert.equal(await rows.count(),1);
   await branch.selectOption("");
   if(regional){
    await pauseNextReport("/ui13/organization/manager/reports/customer-growth",async()=>{
     await page.locator("#manager-report-through").fill(dates["2026-12-20"]);
     // Return to the same values without re-applying: old progress is still stale, not current again.
     await page.locator("#manager-report-through").fill(dates["2026-12-21"]);
    });
    assert.equal(await page.locator("#manager-report-through").inputValue(),dates["2026-12-21"]);
    assert.equal(await dependentCount(),0);assert.equal(await growth.isVisible(),false);
    assert.equal(await financeXlsx.getAttribute("href"),null);
    assert.match(await status.innerText(),/فیلترها تغییر کرده‌اند/u);
   }
   console.error("PASS draft edit survives held base report, stale grow/export cleared, explicit apply only "+options.scope+" at "+width+"px");
   const empty=await filter("2026-12-21","2026-12-21",200);
   assert.equal(await growthRows.count(),0); if(regional)assert.match(await growth.innerText(),/رویداد ثبت حساب در دست نیست/u);
   assert.equal((await empty.json()).branches[0].bookingRecords,0);
   assert.equal(await bars.count(),0); assert.equal(await comparison.isVisible(),false); assert.deepEqual((await rows.first().locator("p").first().innerText()).match(/[۰-۹]+/gu),["۰","۰","۰","۰"]);
   if(options.scope==="B")assert.equal(await financeValue.textContent(),"۰ تومان");

   await rejectDraft(dates["2026-12-20"],dates["2026-12-19"],throughInput,/تاریخ پایان/u);
   assert.equal(await marketers.isVisible(),false); assert.equal(await marketerRows.count(),0);
   assert.equal(await growth.isVisible(),false); assert.equal(await growthRows.count(),0);
   assert.equal(await activity.isVisible(),false); assert.equal(await activity.locator("li").count(),0);
   assert.equal(await orderRows.count(),0);
   assert.equal(await rows.count(),0); assert.equal(await comparison.isVisible(),false); assert.equal(await finance.isVisible(),false); assert.equal(await sales.isVisible(),false); assert.equal(await financeValue.textContent(),"");
   assert.match(await status.innerText(),/تاریخ پایان/u);
   console.error("PASS settlement summary and restricted scope "+options.scope+" at "+width+"px");
   console.error("PASS normal manager scope "+options.scope+" at "+width+"px: daily trend/permissions, chart range, branch scope and reset, finance amount/authorization, counters, profit unavailable, date bounds, zero rows/counters, responsive");
  }
  await page.locator("#portal-logout").click();
  await account.waitFor({state:"hidden"});
  assert.equal(await open.isVisible(),false);
  assert.equal(await fromInput.inputValue(),"");assert.equal(await throughInput.inputValue(),"");
  assert.equal(await throughInput.getAttribute("aria-invalid"),null);
  assert.equal(await layout.isVisible(),false);
  assert.equal(await layout.locator("[data-layout-key]").count(),0);
  assert.equal(await page.locator("#manager-report-branch option").count(),1); assert.deepEqual(errors,[]);
  await queue;
 } finally {await browser.close();lines.close();process.stdin.pause();}
})().catch(err=>{console.error(err.stack||err.message);process.exitCode=1;});

