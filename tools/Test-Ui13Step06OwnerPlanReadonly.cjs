"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const http = require("node:http");
const path = require("node:path");
const { chromium } = require(process.env.KAFE2_PLAYWRIGHT_CORE || "playwright-core");
const source = fs.readFileSync(path.resolve(__dirname, "../src/Kafe2.Web/wwwroot/ui13-owner-plan-readonly.js"));
const branch = "10000000-0000-4000-8000-000000000001";
const halls = {
  plan:"20000000-0000-4000-8000-000000000001", empty:"20000000-0000-4000-8000-000000000002",
  unavailable:"20000000-0000-4000-8000-000000000003", corrupt:"20000000-0000-4000-8000-000000000004"
};
const floor = "30000000-0000-4000-8000-000000000001", floor2 = "30000000-0000-4000-8000-000000000002";
const seat = "40000000-0000-4000-8000-000000000001";
const hallLabel = "سالن <img onerror=alert(1)> مرکزی";
const payload = { hallLabel, latestRevision:3,publishedRevision:2,viewingRevision:3,
  floors:[
    {floorId:floor,label:"همکف",level:0,widthMm:8000,heightMm:6000},
    {floorId:floor2,label:"بالا",level:1,widthMm:null,heightMm:null}
  ],
  inventory:[{seatId:seat,label:"میز <script> نمونه",capacity:4,widthMm:1400,depthMm:800}],
  placements:[{floorId:floor,seatId:seat,xMm:2400,yMm:2200,rotationDegrees:45}]
};
const hallPath = id => "/ui13/organization/owner/branches/" + branch + "/halls/" + id + "/restaurant-plan";
const handled = [];
let release;
let lastRequest;
let mode = "ready";
let listMode = "ready";
const listPath = "/ui13/organization/owner/branches/" + branch + "/restaurant-halls";
const fixturePage = '<!doctype html><html lang="fa" dir="rtl"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>آزمون پلان مالک</title><body><main id="target"></main><script type="module" src="/fixture-main.js"></script></body></html>';
const startup = 'import { mountOwnerRestaurantPlan, mountOwnerRestaurantHallPicker } from "/module.js"; import { scenarios, branch } from "/fixture-ids.js"; window.loadHalls=(invalid=false)=>{mountOwnerRestaurantHallPicker(document.getElementById("target"), {branchId:invalid?"../invalid":branch});}; window.loadPlan=(key)=>{mountOwnerRestaurantPlan(document.getElementById("target"), {branchId: key==="invalid"?"../invalid":branch, hallId:scenarios[key]});};';
function write(res,status,type,body) { res.writeHead(status,{"Content-Type":type,"Cache-Control":"no-store"});res.end(body); }
const server = http.createServer(async (req,res) => {
  const clean = new URL(req.url,"http://127.0.0.1").pathname;
  if (clean === "/") {
    res.setHeader("Content-Security-Policy","default-src 'self'; script-src 'self'; style-src 'self'; object-src 'none'; base-uri 'none'");
    return write(res,200,"text/html; charset=utf-8",fixturePage);
  }
  if (clean === "/module.js") return write(res,200,"text/javascript; charset=utf-8",source);
  if (clean === "/fixture-main.js") return write(res,200,"text/javascript; charset=utf-8",startup);
  if (clean === "/fixture-ids.js") return write(res,200,"text/javascript; charset=utf-8",
    "export const branch="+JSON.stringify(branch)+",scenarios="+JSON.stringify(halls)+";");
  if (clean === "/favicon.ico") return write(res,404,"text/plain","");
  handled.push({method:req.method,target:req.url,accept:req.headers.accept});
  if (req.method !== "GET") return write(res,405,"text/plain","");
  if (clean === listPath) {
    const valid = [{hallId:halls.plan,label:hallLabel},{hallId:halls.empty,label:"سالن دوم"}];
    if (listMode === "expired") return write(res,401,"application/json","{}");
    if (listMode === "missing") return write(res,404,"application/json","{}");
    const rows = listMode === "empty" ? [] : listMode === "duplicate" ? [valid[0], {...valid[0],hallId:valid[0].hallId.toUpperCase()}] : valid;
    return write(res,200,"application/json",JSON.stringify({halls:rows}));
  }
  if (clean === hallPath(halls.plan)) {
    if(mode==="delay") await new Promise(resolve=>{release=resolve;lastRequest?.();});
    return write(res,200,"application/json",JSON.stringify(mode==="published" ? {...payload,viewingRevision:2} : payload));
  }
  if (clean === hallPath(halls.empty)) return write(res,200,"application/json",
    JSON.stringify({hallLabel:"سالن تازه",latestRevision:0,publishedRevision:null,viewingRevision:null,floors:[],inventory:[],placements:[]}));
  if (clean === hallPath(halls.corrupt)) return write(res,200,"application/json",
    JSON.stringify({...payload,placements:[{...payload.placements[0],xMm:0}]}));
  return write(res,404,"application/json",JSON.stringify({error:"fixture-private-error-must-not-render"}));
});
const text = (p,selector)=>p.locator(selector).textContent();
const viewports=[{width:390,height:844},{width:1366,height:900}];
(async()=>{
  await new Promise((resolve,reject)=>{server.once("error",reject);server.listen(0,"127.0.0.1",resolve)});
  const origin="http://127.0.0.1:"+server.address().port;
  const browser=await chromium.launch({channel:"chrome",headless:true,args:["--disable-background-networking","--disable-sync"]});
  try {
    for(const viewport of viewports){
      const ctx=await browser.newContext({viewport,serviceWorkers:"block"});
      await ctx.route("**/*",route=>new URL(route.request().url()).origin===origin?route.continue():route.abort());
      const p=await ctx.newPage();p.setDefaultTimeout(7500);
      p.on("dialog", d=>{d.dismiss();});
      const init=()=>p.waitForFunction(()=>typeof window.loadPlan==="function");
      const choose=key=>p.evaluate(k=>window.loadPlan(k),key);
      const hasState=state=>p.locator('[data-owner-plan][data-plan-state="'+state+'"]').waitFor();
      const visual=async()=>{
        const metrics=await p.evaluate(()=>({full:document.documentElement.scrollWidth,w:innerWidth,
          svg:document.querySelector("[data-plan-map]")?.getBoundingClientRect().width??0}));
        assert(metrics.full<=metrics.w+1);assert(metrics.svg<=metrics.w+1);
      };
      await p.goto(origin+"/");await init();
      const baseline=handled.length;
      mode="delay";const intercepted=new Promise(resolve=>{lastRequest=resolve;});
      await choose("plan");await intercepted;
      assert.equal(await p.locator("[data-owner-plan]").getAttribute("aria-busy"),"true");
      assert.match(await text(p,"[role=status]"),/در حال دریافت/);release();mode="ready";
      await hasState("ready");
      const frame=p.locator("[data-owner-plan]");
      assert.equal(await frame.locator("[data-plan-revision]").getAttribute("data-plan-revision"),"draft");
      assert.match(await frame.locator("[data-plan-revision]").textContent(),/پیش‌نویس.*۳/);
      assert.equal(await frame.getAttribute("lang"),"fa");assert.equal(await frame.getAttribute("dir"),"rtl");
      assert.equal(await p.locator("h3").textContent(),hallLabel);
      assert.equal(await frame.locator("img,script").count(),0);
      assert.equal(await p.locator('[data-plan-map]').getAttribute("viewBox"),"0 0 8000 6000");
      assert.equal(await p.locator('[data-plan-seat]').getAttribute("transform"),"translate(2400 2200) rotate(45)");
      assert.equal(await p.locator('[data-plan-seat] rect').getAttribute("width"),"1400");
      assert.match(await text(p,"[data-plan-floor] ul"),/میز <script> نمونه، ۴ نفر/);
      assert.match(await text(p,"[data-owner-plan]"),/نسخهٔ منتشرشده: ۲/);
      assert.equal(await frame.locator("button,input,textarea").count(),0);
      await visual();
      const root=process.env.KAFE2_STEP06_PLAN_EVIDENCE;
      if(root) await p.screenshot({path:path.join(root,"owner-plan-"+viewport.width+".png"),fullPage:true});
      await p.getByRole("combobox",{name:"انتخاب طبقه"}).selectOption(floor2);
      assert.match(await text(p,"[data-plan-floor]"),/ابعاد این طبقه هنوز ثبت نشده/);await visual();
      mode="published"; await choose("plan"); await hasState("ready");
      assert.equal(await frame.locator("[data-plan-revision]").getAttribute("data-plan-revision"),"published");
      assert.match(await frame.locator("[data-plan-revision]").textContent(),/نسخهٔ منتشرشده.*۲/);
      mode="ready";
      await choose("empty");await hasState("ready");
      assert.equal(await frame.locator("[data-plan-revision]").getAttribute("data-plan-revision"),"empty");
      assert.match(await text(p,"[data-owner-plan]"),/هنوز طبقه‌ای ثبت نشده/);
      await visual();
      await choose("unavailable");await hasState("error");
      assert.equal(await text(p,"[role=status]"),"پلان سالن در دسترس نیست.");
      assert(!((await frame.textContent()).includes("fixture-private-error")));
      await choose("corrupt");await hasState("error");assert.equal(await p.locator('[data-plan-seat]').count(),0);
      await choose("invalid");await hasState("error");
      assert.deepEqual(handled.slice(baseline),["plan","plan","empty","unavailable","corrupt"].map(key=>({
        method:"GET",target:hallPath(halls[key]),accept:"application/json"
      })));
      console.log("PASS "+viewport.width+"px: loading, RTL, restaurant plan geometry, floor selection, no overflow, literal labels, safe empty/error and invalid-ID guard; 5 fixture GETs; draft/published/empty version labels verified");
      const start = handled.length;
      const pickerRoot = p.locator("[data-owner-halls]");
      const picker = pickerRoot.getByRole("combobox",{name:"انتخاب سالن"});
      const mountList = async (testMode, state, invalid=false) => {
        listMode=testMode;
        await p.evaluate(invalid=>window.loadHalls(invalid), invalid);
        await p.locator('[data-halls-state="'+ state +'"]').waitFor();
        assert.equal(await pickerRoot.getAttribute("aria-busy"), "false");
      };
      await mountList("ready","ready");
      assert.deepEqual(handled.slice(start).map(x=>x.target), [listPath]);
      assert.equal(await picker.locator("option").nth(1).textContent(),hallLabel);
      assert.equal(await pickerRoot.locator("img,script").count(),0);
      await picker.selectOption(halls.plan); await hasState("ready");
      assert.equal(await p.locator("[data-plan-map]").count(),1);
      await visual();
      if(root) await p.screenshot({path:path.join(root,"owner-hall-picker-"+viewport.width+".png"),fullPage:true});
      await picker.selectOption(halls.empty); await hasState("ready");
      assert.equal(await p.locator("[data-plan-map]").count(),0);
      mode="delay"; const late = new Promise(resolve=>{lastRequest=resolve;});
      await picker.selectOption(halls.plan); await late;
      await picker.selectOption(""); release(); mode="ready";
      assert.equal(await p.locator("[data-owner-plan]").count(),0);
      await mountList("empty","empty");
      assert.match(await pickerRoot.textContent(),/هنوز سالنی/);
      await mountList("expired","unauthorized");
      assert.match(await pickerRoot.textContent(),/دوباره وارد/);
      await mountList("missing","error");
      await mountList("duplicate","error");
      await mountList("ready","error",true);
      assert.deepEqual(handled.slice(start).map(x=>[x.method,x.target]),[
        listPath,hallPath(halls.plan),hallPath(halls.empty),hallPath(halls.plan),
        listPath,listPath,listPath,listPath
      ].map(target=>["GET",target]));
      console.log("PASS "+viewport.width+"px: branch hall picker, explicit selection, stale response cancelled, empty/expired/missing/duplicate and invalid branch; 8 fixture GETs only");
      await ctx.close();
    }
  } finally { release?.();await browser.close(); }
})().catch(err=>{console.error(err);process.exitCode=1;})
 .finally(()=>{release?.();server.close();});
