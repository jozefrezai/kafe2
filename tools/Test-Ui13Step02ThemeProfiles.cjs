"use strict";
const assert = require("node:assert/strict");
const origin = process.argv[2] ?? "";
if (!/^http:\/\/127\.0\.0\.1:(519[2-7]|5200)$/.test(origin))
  throw Error("Run only against the dedicated local UI-13 synthetic browser fixture.");
const { chromium } = require(process.env.KAFE2_PLAYWRIGHT_CORE || "playwright-core");
(async () => {
  const browser = await chromium.launch({ channel: "chrome", headless: true });
  const contexts = [];
  let phase = "browser context";
  try {
    async function prepare() {
      const ctx = await browser.newContext({ viewport: {width:390,height:900}, colorScheme:"light",serviceWorkers:"block" });
      contexts.push(ctx);
      await ctx.route("**/*",route=>{
        const url=new URL(route.request().url());
        return url.origin===origin||["data:","blob:"].includes(url.protocol)?route.continue():route.abort();
      });
      const page=await ctx.newPage();
      await page.goto(origin,{waitUntil:"domcontentloaded"});
      await page.waitForFunction(()=>document.documentElement.dataset.theme==="auto");
      return page;
    }
    const a=await prepare(), b=await prepare();
    const mode=page=>page.locator("html").getAttribute("data-theme");
    const btn=(page,name)=>page.getByRole("button",{name,exact:true});
    const link=(page,name)=>page.getByRole("link",{name,exact:true});
    const toggle=page=>page.getByRole("button",{name:/ظاهر:/}).click();
    await toggle(a); await toggle(a);
    await toggle(b);
    assert.equal(await mode(a),"dark"); assert.equal(await mode(b),"light");
    async function login(page,account) {
      await link(page,"حساب من").click();
      await page.locator("#account-choice").selectOption(account);
      await btn(page,"ورود").click();
      const challenge=page.getByRole("status").filter({hasText:"کد ورود:"});
      await challenge.waitFor({timeout:10000});
      const code=(await challenge.innerText()).match(/\b\d{6}\b/)?.[0];
      assert.ok(code,"Local synthetic challenge absent");
      await page.getByRole("textbox",{name:"کد ورود"}).fill(code);
      await btn(page,"تأیید کد").click();
      await btn(page,"خروج").waitFor({timeout:10000});
    }
    phase="first fixture customer retains browser dark mode";
    await login(a,"1");
    assert.equal(await mode(a),"dark");
    await btn(a,"خروج").click(); await btn(a,"ورود").waitFor({timeout:10000});
    assert.equal(await mode(a),"dark");
    console.log("PASS first synthetic customer sign-in and logout retain dark");
    phase="second fixture customer retains browser dark mode";
    if(await btn(a,"بستن حساب").isVisible()) await btn(a,"بستن حساب").click();
    await login(a,"2");
    assert.equal(await mode(a),"dark");
    await btn(a,"خروج").click(); await btn(a,"ورود").waitFor({timeout:10000});
    assert.equal(await mode(a),"dark");
    console.log("PASS different synthetic customer sign-in and logout do not overwrite preference");
    phase="independent profile remains light on reload";
    await b.reload({waitUntil:"domcontentloaded"});
    await b.waitForFunction(()=>document.documentElement.dataset.theme==="light");
    assert.equal(await mode(a),"dark");
    console.log("PASS separate browser profile keeps independent choice");
  } catch (e) {
    // Do not print Playwright action traces around the one-time-code field.
    console.error("FAILED: "+phase+" ("+e.name+")");
    process.exitCode=1;
  } finally {for(const ctx of contexts) await ctx.close(); await browser.close();}
})();