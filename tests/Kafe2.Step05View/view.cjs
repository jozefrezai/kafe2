// Synthetic page and intercepted requests. Successful bodies recorded by Run.ps1.
const path=require('node:path'), assert=require('node:assert/strict');
const {chromium}=require(path.resolve('artifacts/ui13-gate01/playwright/node_modules/playwright-core'));
const dir='artifacts/ui13-panels-prep-codex/view05', root='src/Kafe2.Web/wwwroot';
(async()=>{
 const browser=await chromium.launch({channel:'chrome',headless:true,args:['--disable-background-networking','--no-proxy-server','--host-resolver-rules=MAP * ~NOTFOUND']});
 try {
 console.log('Chrome',browser.version(),'synthetic replay');
 const page=await browser.newPage({viewport:{width:360,height:780},serviceWorkers:'block'});
 page.setDefaultTimeout(3500);
 let mode='hold', release, calls=0, passed=0;
 const pass=name=>console.log('PASS',++passed,name);
 await page.route('**/*',async r=>{
    const u=new URL(r.request().url());
    if(u.origin!=='https://localhost') return r.abort();
    if(u.pathname==='/') return r.fulfill({contentType:'text/html; charset=utf-8',body:`<!doctype html><html dir="rtl" lang="fa"><meta name="viewport" content="width=device-width"><link rel="stylesheet" href="/discovery.css"><link rel="stylesheet" href="/ops-panels.css"><body class="ops-page" data-role="marketer"><main class="ops"><div class="role-auth"><section id="portal-account"></section></div></main><script type="module">import {mountMarketerOperations as mount} from '/ui13-marketer-operations.js';window.mount=mount;window.dispose=mount(document.querySelector('section'))</script>`});
    if(['/discovery.css','/ops-panels.css','/ui13-marketer-operations.js'].includes(u.pathname))return r.fulfill({path:root+u.pathname});
    if(!/^\/ui13\/organization\/marketer\/operations\?days=(7|30|90)$/.test(u.pathname+u.search)||r.request().method()!=='GET')return r.abort();
    calls++;
    const m=mode;
    if(m==='hold')await new Promise(resolve=>release=resolve);
    if(typeof m==='number')return r.fulfill({status:m});
    if(m==='bad')return r.fulfill({json:{days:30}});
    return r.fulfill({path:dir+'/synthetic-'+(['other','empty'].includes(m)?m:u.searchParams.get('days'))+'.json'}).catch(()=>{});
 });
 await page.goto('https://localhost/');
 const select=page.locator('select'), rows=page.locator('li'), retry=page.locator('button');
 const counts=async expected=>{
    await rows.first().waitFor();
    assert.deepEqual((await rows.allTextContents()).map(t=>t.split(': ').pop()),expected.map(n=>n.toLocaleString('fa-IR')));
 };
 await page.getByText('در حال دریافت',{exact:false}).waitFor();
 assert.equal(await select.inputValue(),'30');assert.equal(await rows.count(),0);pass('loading');
 while(!release)await page.waitForTimeout(10);
 mode='ok';release();await counts([2,1,1]);pass('30');
 await page.getByText(/درآمد و تسویه.*در دسترس نیست/).waitFor();
 assert(await page.evaluate(()=>document.querySelector('section section').dir==='rtl' && document.documentElement.scrollWidth<=360));pass('RTL mobile and unavailable');
 await page.screenshot({path:dir+'/synthetic.png'});
 for(const [day,values] of [['7',[1,1,1]],['90',[3,2,1]]]){
    await select.selectOption(day);await counts(values);pass(day);
 }
 mode='empty';await select.selectOption('30');await counts([0,0,0]);await page.getByText(/معرفی نکرده/).waitFor();pass('empty');
 mode='other';await select.selectOption('7');await counts([2,0,0]);pass('second marketer');
 mode=503;await select.selectOption('30');await retry.waitFor();assert.equal(await rows.count(),0);
 mode='ok';await retry.click();await counts([2,1,1]);pass('503 retry');
 for(const code of [401,403,'bad']){
    mode=code;await select.dispatchEvent('change');
    await (code==='bad'?retry:page.getByText(/دسترسی ندارید/)).waitFor();
    assert.equal(await rows.count(),0);pass(code);
 }
 const before=calls;
 await select.evaluate(s=>{s.add(new Option('14','14'));s.value='14';s.dispatchEvent(new Event('change'))});
 await page.getByText(/بازهٔ معتبر/).waitFor();assert.equal(calls,before);pass('invalid selection');
 mode='hold';release=null;await select.selectOption('7');
 for(let i=0;!release&&i<100;i++)await page.waitForTimeout(10);
 assert(release);mode='ok';await select.selectOption('90');await counts([3,2,1]);release();await page.waitForTimeout(100);await counts([3,2,1]);pass('stale response');
 await page.evaluate(()=>{dispose();document.body.dataset.role='manager';mount(document.querySelector('section'))});
 assert.equal(await select.count(),0);pass('dispose and role guard');
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
