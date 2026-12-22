const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { chromium } = require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const preview = path.resolve(__dirname, "../../deploy/preview");
const html = fs.readFileSync(path.join(preview, "index.html"),"utf8");
const files = {
  "/": [html, "text/html"],
  "/hosted-preview.css": [fs.readFileSync(path.join(preview,"hosted-preview.css"),"utf8"),"text/css"],
  "/hosted-preview.js": [fs.readFileSync(path.join(preview,"hosted-preview.js"),"utf8"),"text/javascript"]
};
(async () => {
  const browser = await chromium.launch(process.env.CHROMIUM_PATH ? {executablePath:process.env.CHROMIUM_PATH,headless:true} : {channel:"chrome",headless:true});
  try {
    for (const width of [390,1366]) {
      const page = await browser.newPage({viewport:{width,height:820}});
      const read=[]; const errors=[];
      page.on("pageerror",error=>errors.push(error.message));
      await page.route("**/*",route=>{
        const url=new URL(route.request().url());
        if (url.origin!=="http://preview.invalid" || !files[url.pathname]) {
          if (!["/cafe-icon.svg","/typography.css"].includes(url.pathname) && !url.pathname.startsWith("/vendor/")) read.push(route.request().method());
          return route.fulfill({status:404,body:""});
        }
        const [body,contentType]=files[url.pathname];
        return route.fulfill({body,contentType:contentType+"; charset=utf-8"});
      });
      await page.goto("http://preview.invalid/");
      const button=page.locator("section.map #signin");
      assert.equal(await button.innerText(),"ورود آزمایشی");
      assert.equal(await page.locator("#signin").count(),1);
      const box=await button.boundingBox();
      const map=await page.locator("section.map").boundingBox();
      const home=await page.locator("#map-home").boundingBox();
      assert.ok(box && map && home && box.height>=44 && box.y-map.y<=20 && home.x+home.width<=box.x);
      assert.equal(await button.evaluate(e=>{const r=e.getBoundingClientRect();return document.elementFromPoint(r.x+r.width/2,r.y+r.height/2)===e;}),true);
      await button.focus();
      assert.equal(await button.evaluate(e=>e.matches(":focus-visible")),true);
      await button.press("Enter");
      assert.equal(await button.innerText(),"خروج از حساب نمونه");
      assert.match(await page.locator("#account-status").innerText(),/وارد حساب نمایشی/);
      await page.reload();
      assert.equal(await button.innerText(),"خروج از حساب نمونه");
      await button.press("Space");
      assert.equal(await button.innerText(),"ورود آزمایشی");
      assert.equal(await page.locator('input[type="password"]').count(),0);
      assert.deepEqual(read,[]);
      assert.deepEqual(errors,[]);
      await page.close();
      console.log("PASS hosted anonymous map entry and tab-only login at "+width+"px");
    }
  } finally { await browser.close(); }
})().catch(err=>{console.error(err.message);process.exitCode=1;});
