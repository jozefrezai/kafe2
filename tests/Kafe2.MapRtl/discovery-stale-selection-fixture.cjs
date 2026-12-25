"use strict";
// Exact discovery UI with synthetic server responses and schematic map only; no real backend or purchase.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),{chromium}=require('playwright-core');
const root=path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot'),origin='https://kafe2-customer-fixture.invalid';
const make=(value,name,latitude,longitude)=>({branchId:`00000000-0000-4000-8000-0000000000${value}`,offerId:`10000000-0000-4000-8000-0000000000${value}`,branchName:name,address:'نشانی '+name,latitude,longitude,venueType:1,discountBasisPoints:1500,distanceKilometers:1.2});
const a=make('11','کافه نخست',28.97,50.84),b=make('22','کافه دوم',28.96,50.85),old=make('33','نتیجه قدیمی',28.95,50.86);
const nowDay='2026-12-22',slot1='2026-12-22T13:00:00Z',slot2='2026-12-22T14:00:00Z',slot3='2026-12-23T12:00:00Z';
const model=(label,opts={})=>({preview:true,catalogOnly:false,date:nowDay,firstDate:nowDay,lastDate:'2026-12-28',slots:[{startsUtc:slot1,time:'16:30',tables:2,minimumRial:1000000},{startsUtc:slot2,time:'17:30',tables:1,minimumRial:1200000}],menu:[{variantId:'20000000-0000-4000-8000-000000000011',name:label,size:'بزرگ',priceRial:250000,inStock:true},{variantId:'20000000-0000-4000-8000-000000000022',name:'ناموجود',priceRial:10000,inStock:false}],...opts});
const pause=ms=>new Promise(r=>setTimeout(r,ms));
async function until(test,label){for(let i=0;i<100;i++){if(test())return;await pause(20)}assert.fail(label)}
(async()=>{const browser=await chromium.launch(process.env.CHROMIUM_PATH?{executablePath:process.env.CHROMIUM_PATH,headless:true}:{channel:'chrome',headless:true});try{for(const width of [390,1366]){
  const page=await browser.newPage({viewport:{width,height:844},serviceWorkers:'block'});page.setDefaultTimeout(5000);
  const held=new Map(),errors=[],details=[];let failDate=false;page.on('pageerror',e=>errors.push(e.message));
  async function hold(route,key,data){await new Promise(resolve=>held.set(key,resolve));return route.fulfill({json:data})}
  async function release(key){await until(()=>held.has(key),'not held: '+key);held.get(key)();held.delete(key);await page.waitForTimeout(100)}
  await page.route('**/*',async route=>{const r=route.request(),u=new URL(r.url()),p=u.pathname;
    if(u.origin!==origin||r.method()!=='GET'){errors.push('unexpected request '+r.method()+' '+u.origin+p);return route.abort()}
    if(p==='/')return route.fulfill({path:path.join(root,'index.html'),contentType:'text/html; charset=utf-8'});
    if(p==='/api/discovery'){
      const q=u.searchParams.get('q');if(q==='قدیمی')return hold(route,'old-search',{preview:true,offers:[old]});
      if(q==='تازه')return route.fulfill({json:{preview:true,offers:[a,b]}});
      if(q==='خالی')return route.fulfill({json:{preview:true,offers:[]}});
      return route.fulfill({json:{preview:true,offers:[a,b]}});
    }
    if(p.startsWith('/api/discovery/branch/')){
      const id=p.split('/').at(-1),party=u.searchParams.get('party'),date=u.searchParams.get('date');details.push({id,party,date,offer:u.searchParams.get('offerId')});
      if(id===a.branchId)return hold(route,'old-detail',model('منوی قدیمی'));
      if(id!==b.branchId){errors.push('unexpected branch');return route.abort()}
      if(party==='3'&&!date)return hold(route,'old-party',model('برای سه نفر'));
      if(party==='4'&&!date)return route.fulfill({json:model('منوی چهار نفره')});
      if(date==='2026-12-23'){if(failDate){failDate=false;return route.fulfill({status:503,body:'unavailable'})}return route.fulfill({json:model('منوی فردا',{date,slots:[{startsUtc:slot3,time:'15:30',tables:1,minimumRial:1000000}]})});}
      return route.fulfill({json:model('منوی تازه')});
    }
    if(p==='/api/discovery/preview/session')return route.fulfill({json:{signedIn:false}});
    if(p.startsWith('/api/discovery/preview/stars/'))return route.fulfill({json:{count:0}});
    if(p==='/street-map.js')return route.fulfill({contentType:'application/javascript',body:'window.KafeStreetMap={streets:async()=>{}};'});
    if(p==='/openfreemap.js'||p.startsWith('/vendor/maplibre'))return route.fulfill({contentType:p.endsWith('.css')?'text/css':'application/javascript',body:''});
    const file=path.resolve(root,'.'+p);if(file.startsWith(root+path.sep)&&fs.existsSync(file)&&fs.statSync(file).isFile())return route.fulfill({path:file});
    return route.fulfill({status:404});
  });
  await page.goto(origin+'/');const card=id=>page.locator(`#results li[data-id="${id}"] .venue-choice`),detailsBox=page.locator('#branch-details'),menu=page.locator('#branch-menu');
  await card(a.branchId).waitFor({state:'attached'});if(!await card(a.branchId).isVisible())await page.locator('#panel > summary').click();
  async function search(q){await page.locator('#query').fill(q);await page.locator('#filters button[type=submit]').click()}
  await search('قدیمی');await until(()=>held.has('old-search'),'old search absent');await search('تازه');await page.locator('#status').getByText('کارت یا نشان را انتخاب کنید.').waitFor();await release('old-search');
  assert.equal(await card(a.branchId).count(),1);assert.equal(await card(b.branchId).count(),1);assert.equal(await card(old.branchId).count(),0);
  // Deliberately leave first detail unresolved, return, then open a different cafe.
  await card(a.branchId).click();await until(()=>held.has('old-detail'),'old detail absent');await page.locator('#branch-back').click();assert.equal(await detailsBox.isVisible(),false);assert.equal(await card(a.branchId).evaluate(el=>el===document.activeElement),true);
  await card(b.branchId).click();await menu.getByText(/منوی تازه/).waitFor();await release('old-detail');assert.equal(await page.locator('#branch-title').innerText(),b.branchName);assert.equal(await menu.getByText(/منوی قدیمی/).count(),0);assert.equal(await page.locator('#results .active').count(),1);
  const route=new URL(await page.locator('#route a').getAttribute('href'));assert.equal(route.origin,'https://www.google.com');assert.equal(route.searchParams.get('destination'),'28.96,50.85');
  assert.equal(await page.locator('#visit-day option').count(),7);assert.equal(await page.locator('#visit-day').inputValue(),nowDay);assert.equal(await page.locator('#order-mode option').count(),2);
  await page.locator('.slot-chip').first().click();assert.equal(await page.locator('#slot-select').inputValue(),slot1);assert.equal(await page.locator('.slot-chip').first().getAttribute('aria-pressed'),'true');
  // Party changes invalidate existing slot/payment choice and reject delayed capacities.
  await page.locator('#party-plus').click();await until(()=>held.has('old-party'),'party=3 missing');await page.locator('#party-plus').click();await menu.getByText(/منوی چهار نفره/).waitFor();await release('old-party');assert.equal(await page.locator('#party').inputValue(),'4');assert.equal(await page.locator('#party-plus').isDisabled(),true);assert.equal(await page.locator('#slot-select').inputValue(),'');assert.equal(await menu.getByText(/برای سه نفر/).count(),0);
  // Date request errors remain unconfirmed; retry reads latest same offer/date/party.
  failDate=true;await page.locator('#visit-day').selectOption('2026-12-23');await page.locator('#branch-retry').waitFor();assert.equal(await page.locator('#test-purchase').isVisible(),false);await page.locator('#branch-retry').click();await menu.getByText(/منوی فردا/).waitFor();assert.equal(await page.locator('.slot-chip').count(),1);assert.equal(await page.locator('#visit-day').inputValue(),'2026-12-23');await page.locator('.slot-chip').click();assert.equal(await page.locator('#slot-select').inputValue(),slot3);
  assert.deepEqual(details.at(-1),{id:b.branchId,party:'4',date:'2026-12-23',offer:b.offerId});
  await page.locator('#branch-back').click();assert.equal(await detailsBox.isVisible(),false);assert.equal(await page.locator('#route').isVisible(),false);await search('خالی');await page.locator('#status').getByText('کافه‌ای با این جست‌وجو پیدا نشد.').waitFor();assert.equal(await page.locator('#results .venue-choice').count(),0);assert.deepEqual(errors,[]);
  console.log('PASS Step07',width,'stale search/branch/party receipts, focus return, fixed directions, date/party refresh, absent inventory, failed-detail retry; synthetic UI only');await page.close();
 }}finally{await browser.close()}})().catch(e=>{console.error(e.stack);process.exitCode=1});
