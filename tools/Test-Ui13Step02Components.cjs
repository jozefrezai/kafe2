"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const before = "http://127.0.0.1:5195", after = "http://127.0.0.1:5197";
const folder = path.resolve("artifacts/ui13-step02-component-evidence");
const { chromium } = require(process.env.KAFE2_PLAYWRIGHT_CORE || "playwright-core");
const { test } = require("node:test");
test("UI-13 Step 02: existing marketer form and map dialog, before and after", {timeout: 110000}, async () => {
  fs.mkdirSync(folder,{recursive:true});
  const browser = await chromium.launch({channel:"chrome",headless:true});
  try {
    for (const [label,origin] of [["before",before],["after",after]]) {
      for (const width of [390,1366]) {
        const context=await browser.newContext({viewport:{width,height:800},serviceWorkers:"block",reducedMotion:"reduce"});
        try {
          await context.route("**/*",route=>{
            const url=new URL(route.request().url());
            return url.origin===origin||["data:","blob:"].includes(url.protocol)?route.continue():route.abort();
          });
          const page=await context.newPage();
          const errors=[];
          page.on("pageerror",error=>errors.push(error.name));
          await page.goto(origin+"/ops.html",{waitUntil:"domcontentloaded"});
          await page.getByRole("button",{name:"ورود بازاریاب",exact:true}).click();
          await page.getByRole("heading",{name:"پنل بازاریاب",exact:true}).waitFor();
          const nav=page.getByRole("button",{name:/^ثبت کافه/});
          await nav.click();
          const form=page.locator("#branch-register"), input=form.getByLabel("نام شعبه");
          await input.waitFor();
          await page.evaluate(()=>document.fonts.ready);
          if(label==="after"){
            const stats=await input.evaluate(el=>({min:el.getBoundingClientRect().height,rtl:getComputedStyle(el).direction,
              border:getComputedStyle(el).borderTopWidth,fit:document.documentElement.scrollWidth<=innerWidth}));
            assert.ok(stats.min>=44&&stats.fit,JSON.stringify(stats));
            assert.equal(stats.rtl,"rtl");
            assert.equal(stats.border,"1px");
            await input.press("Shift+Tab");
            await page.keyboard.press("Tab");
            assert.ok(await input.evaluate(el=>el.matches(":focus-visible")));
            const submit = form.getByRole("button",{name:"ثبت پروندهٔ شعبه"});
            assert.ok(await submit.evaluate(el=>el.getBoundingClientRect().height <= 58),"Unexpected vertical wrapping of submit label");
            await input.evaluate(el=>el.blur());
          }
          await form.screenshot({path:path.join(folder,label+"-branch-"+width+".png")});
          const open=form.getByRole("button",{name:"انتخاب موقعیت روی نقشه"});
          await open.click();
          const dialog=page.getByRole("dialog",{name:"موقعیت کافه روی نقشه"});
          await dialog.waitFor();
          if(label==="after"){
            const inBounds=await dialog.evaluate(el=>{const box=el.getBoundingClientRect();return box.left>=0&&box.right<=innerWidth;});
            assert.ok(inBounds);
          }
          await dialog.screenshot({path:path.join(folder,label+"-location-"+width+".png")});
          await page.keyboard.press("Escape");
          await dialog.waitFor({state:"hidden"});
          assert.deepEqual(errors,[]);
          console.log("PASS "+label+" RTL marketer form and map dialog "+width+"px");
        } finally {await context.close();}
      }
    }
  } finally {await browser.close();}
});
