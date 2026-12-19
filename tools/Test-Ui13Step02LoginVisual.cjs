"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const before = process.argv[2], after = process.argv[3];
const allowed = /^http:\/\/127\.0\.0\.1:(519[2-7]|5200)$/;
if (!allowed.test(before) || !allowed.test(after) || before === after) throw Error("Use two isolated local fixtures.");
const output = path.join(__dirname, "..", "artifacts", "ui13-step02-login-evidence");
const { chromium } = require(process.env.KAFE2_PLAYWRIGHT_CORE || "playwright-core");
(async () => {
  fs.mkdirSync(output, { recursive: true });
  const browser = await chromium.launch({ channel: "chrome", headless: true });
  try {
    for (const width of [390, 1366]) {
      for (const [phase, origin] of [["before", before], ["after", after]]) {
        const ctx = await browser.newContext({ viewport: {width, height: 900}, colorScheme: "light", reducedMotion: "reduce", serviceWorkers: "block" });
        try {
          await ctx.route("**/*", route => {
            const url = new URL(route.request().url());
            return url.origin === origin || ["blob:", "data:"].includes(url.protocol) ? route.continue() : route.abort();
          });
          const page = await ctx.newPage();
          const errors = [];
          page.on("pageerror", e => errors.push(e.message));
          await page.goto(origin, {waitUntil:"domcontentloaded"});
          await page.getByRole("link", {name:"حساب من", exact:true}).click();
          const panel = page.getByRole("region", {name:"حساب من"});
          const submit = panel.getByRole("button", {name:"ورود", exact:true});
          await submit.waitFor();
          await page.evaluate(() => document.fonts.ready);
          const details = await submit.evaluate(el => {
            const s = getComputedStyle(el);
            return {rtl:s.direction,font:s.fontFamily,height:el.getBoundingClientRect().height,background:s.backgroundColor,motion:s.transitionDuration,fits:document.documentElement.scrollWidth <= innerWidth};
          });
          assert.equal(details.rtl, "rtl");
          if (phase === "after") {
            assert.match(details.font,/Vazirmatn/);
            assert.ok(details.fits && details.height >= 44);
            assert.equal(details.background,"rgb(7, 90, 177)");
            assert.equal(details.motion,"0s");
            await page.keyboard.press("Tab");
            const close = panel.getByRole("button",{name:"بستن حساب"});
            assert.ok(await close.evaluate(el => document.activeElement === el && el.matches(":focus-visible")));
            await page.keyboard.press("Enter");
            await panel.waitFor({state:"hidden"});
            await page.getByRole("link",{name:"حساب من",exact:true}).click();
            await panel.waitFor();
          } else {
            assert.notEqual(details.background,"rgb(7, 90, 177)","baseline must not contain candidate login style");
          }
          assert.deepEqual(errors,[]);
          await panel.screenshot({path:path.join(output,`${width}-${phase}-login.png`),animations:"disabled",timeout:10000});
          console.log("PASS login screenshot",width,phase,JSON.stringify(details));
        } finally {await ctx.close();}
      }
    }
  } finally {await browser.close();}
})().catch(err => {console.error(err.message); process.exitCode = 1;});