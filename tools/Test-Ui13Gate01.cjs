"use strict";
const assert = require("node:assert/strict");
const origin = process.argv[2] ?? "";
if (!/^http:\/\/127\.0\.0\.1:(519[2-7]|5200)$/.test(origin))
  throw Error("Run only against the dedicated local UI-13 synthetic browser fixture.");

async function run() {
  const pkg = process.env.KAFE2_PLAYWRIGHT_CORE || "playwright-core";
  const { chromium } = require(pkg);
  const browser = await chromium.launch({ channel: "chrome", headless: true });
  const context = await browser.newContext({ viewport: { width: 1366, height: 768 } });
  // This is a local acceptance witness, not a live check of external map providers.
  await context.route("**/*", route => {
    const url = new URL(route.request().url());
    return url.origin === origin || url.protocol === "data:" || url.protocol === "blob:"
      ? route.continue() : route.abort();
  });
  const page = await context.newPage();
  const errors = [];
  page.on("pageerror", e => errors.push(e.name));
  const visible = locator => locator.waitFor({ state: "visible", timeout: 10000 });
  const link = name => page.getByRole("link", { name, exact: true });
  const button = name => page.getByRole("button", { name, exact: true });
  const heading = name => page.getByRole("heading", { name, exact: true });
  try {
    await page.goto(origin, { waitUntil: "domcontentloaded" });
    assert.match(await page.title(), /کافه‌یاب/);
    const cafe = page.getByRole("button", { name: /^کافه ماهور .*٪$/ });
    await cafe.click();
    await visible(heading("کافه ماهور"));
    await visible(heading("انتخاب سانس"));
    await visible(page.getByRole("link", { name: /مسیریابی در گوگل‌مپ/ }));
    await link("پنل مدیریت").click();
    assert.equal(new URL(page.url()).pathname, "/ops.html");
    for (const [action, title, child] of [
      ["ورود بازاریاب", "پنل بازاریاب", "کارهای بازاریابی"],
      ["ورود کافه‌دار", "پنل کافه‌دار", "مدیریت کافه"],
      ["ورود مدیر", "پنل مدیر", "مرکز مدیریت"]
    ]) {
      await visible(heading("یک نقش را انتخاب کنید"));
      await button(action).click();
      await visible(heading(title));
      await visible(heading(child));
      await button("خروج").click();
    }
    await link("بازگشت به نقشه").click();
    await link("حساب من").click();
    await button("ورود").click();
    const status = page.getByRole("status").filter({ hasText: "کد ورود:" });
    await visible(status);
    const code = (await status.innerText()).match(/\b\d{6}\b/)?.[0];
    assert.ok(code, "Synthetic challenge must render on the local fixture only.");
    await page.getByRole("textbox", { name: "کد ورود" }).fill(code);
    await button("تأیید کد").click();
    await visible(button("خروج"));
    await button("خروج").click();
    assert.deepEqual(errors, [], "Unexpected application script error in local four-role navigation");
    console.log("PASS UI-13 01: one packaged site and synthetic database, cafe selection with slots, customer OTP, marketer/owner/manager entry and logout from existing UI.");
  } finally { await context.close(); await browser.close(); }
}

run().catch(e => { console.error(e.message); process.exitCode = 1; });
