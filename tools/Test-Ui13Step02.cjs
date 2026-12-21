"use strict";
const assert = require("node:assert/strict");
const origin = process.argv[2] ?? "";
if (!/^http:\/\/127\.0\.0\.1:(519[2-7]|5200)$/.test(origin)) {
  throw Error("Run only against the dedicated local UI-13 synthetic browser fixture.");
}

async function run() {
  const { chromium } = require(process.env.KAFE2_PLAYWRIGHT_CORE || "playwright-core");
  const browser = await chromium.launch({ channel: "chrome", headless: true });
  try {
    for (const width of [390, 1366]) {
      const context = await browser.newContext({
        viewport: { width, height: 900 }, colorScheme: "dark", reducedMotion: "reduce",
        serviceWorkers: "block"
      });
      try {
        await context.route("**/*", route => {
          const url = new URL(route.request().url());
          return url.origin === origin || url.protocol === "data:" || url.protocol === "blob:"
            ? route.continue() : route.abort();
        });
        const page = await context.newPage();
        const errors = [];
        page.on("pageerror", error => errors.push(error.message));
        await page.goto(origin, { waitUntil: "domcontentloaded" });
        await page.getByRole("link", { name: "حساب من", exact: true }).click();
        const panel = page.getByRole("region", { name: "حساب من" });
        const submit = panel.getByRole("button", { name: "ورود", exact: true });
        await submit.waitFor();
        const facts = await submit.evaluate(el => ({
          label: el.textContent.trim(),
          rtl: getComputedStyle(el).direction,
          face: getComputedStyle(el).fontFamily,
          height: el.getBoundingClientRect().height,
          transition: getComputedStyle(el).transitionDuration,
          action: getComputedStyle(el).backgroundColor,
          fits: document.documentElement.scrollWidth <= innerWidth
        }));
        assert.equal(facts.rtl, "rtl");
        assert.match(facts.face, /Vazirmatn/);
        assert.ok(facts.height >= 44 && facts.fits);
        assert.equal(facts.transition, "0s");
        assert.equal(facts.action, "rgb(9, 77, 146)");
        await page.keyboard.press("Tab");
        const close = panel.getByRole("button", { name: "بستن حساب" });
        assert.ok(await close.evaluate(el => el === document.activeElement && el.matches(":focus-visible")));
        await close.click();
        await panel.waitFor({ state: "hidden" });
        const theme = page.getByRole("button", { name: /ظاهر:/ });
        await theme.click();
        assert.equal(await page.locator("html").getAttribute("data-theme"), "light");
        const second = await context.newPage();
        await second.goto(origin, { waitUntil: "domcontentloaded" });
        assert.equal(await second.locator("html").getAttribute("data-theme"), "light");
        await theme.click();
        await second.waitForFunction(() => document.documentElement.dataset.theme === "dark");
        await page.reload({ waitUntil: "domcontentloaded" });
        assert.equal(await page.locator("html").getAttribute("data-theme"), "dark");
        await page.getByRole("button", { name: /ظاهر:/ }).click();
        assert.equal(await page.locator("html").getAttribute("data-theme"), "auto");
        const assertColor = async (target, dark) => {
          await target.waitForFunction(expected =>
            getComputedStyle(document.documentElement).getPropertyValue("--kafe-ocean-action").trim() === expected,
          dark ? "#094d92" : "#075ab1");
        };
        // Browser-scoped preference emulation; does not change Windows settings.
        // On this application the appearance preference belongs to the browser profile.
        const ops = await context.newPage();
        ops.on("pageerror", error => errors.push(error.message));
        await ops.goto(origin + "/ops.html", { waitUntil: "domcontentloaded" });
        await ops.waitForFunction(() => document.documentElement.dataset.theme === "auto");
        for (const target of [page, ops]) {
          await target.emulateMedia({ colorScheme: "light" });
          await assertColor(target, false);
          await target.emulateMedia({ colorScheme: "dark" });
          await assertColor(target, true);
          assert.equal(await target.locator("html").getAttribute("data-theme"), "auto");
        }
        await page.locator("#theme").click();
        await ops.waitForFunction(() => document.documentElement.dataset.theme === "light");
        for (const target of [page, ops]) {
          await assertColor(target, false); // explicit light while OS prefers dark
          await target.emulateMedia({ colorScheme: "light" });
          await target.emulateMedia({ colorScheme: "dark" });
          await assertColor(target, false);
        }
        await page.locator("#theme").click();
        await ops.waitForFunction(() => document.documentElement.dataset.theme === "dark");
        for (const target of [page, ops]) {
          await target.emulateMedia({ colorScheme: "light" });
          await assertColor(target, true); // explicit dark while OS prefers light
          await target.emulateMedia({ colorScheme: "dark" });
          await target.emulateMedia({ colorScheme: "light" });
          await assertColor(target, true);
        }
        console.log("PASS live system switch and explicit overrides on customer and operations at " + width + "px");
        assert.deepEqual(errors, []);
        console.log("PASS UI-13 02 customer appearance/keyboard/three-mode persistence at " + width + "px");
      } finally { await context.close(); }
    }
  } finally { await browser.close(); }
}

run().catch(error => { console.error(error.message); process.exitCode = 1; });
