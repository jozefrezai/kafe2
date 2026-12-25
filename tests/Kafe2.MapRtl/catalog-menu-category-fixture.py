# Actual browser fixture for ordinary menu category navigation. All requests intercepted; no SQL.
import asyncio,json,os,sys
from pathlib import Path
from urllib.parse import urlparse
from playwright.async_api import async_playwright
ROOT=Path(__file__).resolve().parents[2]/'src/Kafe2.Web/wwwroot'
ORIGIN='https://catalog-category.invalid'
OFFERS=[dict(branchId=f'00000000-0000-4000-8000-{i+1:012x}',offerId=f'10000000-0000-4000-8000-{i+1:012x}',branchName=f'کافه آزمایشی {i+1}',address='محله نمونه',latitude=28.96+i*.0001,longitude=50.84,venueType=1,discountBasisPoints=1500,distanceKilometers=1.2) for i in range(3)]
def product(i,name,category=None,legacy=False):
    obj=dict(variantId=f'20000000-0000-4000-8000-{i+1:012x}',name=name,size='معمولی',priceRial=250000,inStock=True)
    if not legacy:obj['categoryName']=category
    return obj
MARKUP='<img onerror=alert(1)>'
LONG='دسته'+'ک'*116
MENU=[product(i,f'نوشیدنی {i+1}','گرم' if i%2==0 else 'سرد') for i in range(40)]
MENU[0]=product(0,'كاپوچينو گرم','گرم')
MENU[1]=product(1,'کاپوچینو سرد','سرد')
MENU[2]=product(2,'لفظی',MARKUP)
MENU[3]=product(3,'طولانی',LONG)
MENU[4]=product(4,'فاصله','  گرم  ')
MENU[5]=product(5,'نامعتبر','خراب\u202e')
MENU[6]=product(6,'قدیمی',legacy=True)
MENU[7]=product(7,'تهی',None)
LEGACY=[product(40,'قدیمی یک',legacy=True),product(41,'قدیمی دو',legacy=True)]
SINGLE=[product(42,'خوراک','غذا'),product(43,'بدون دسته',legacy=True)]

async def run(browser,width,height):
    ctx=await browser.new_context(viewport={'width':width,'height':height},color_scheme='light' if width<850 else 'dark',service_workers='block')
    page=await ctx.new_page()
    paths=[];errors=[];external=[];checks={}
    preview=False;failed=False;hold=False;held=asyncio.Event();release=asyncio.Event()
    page.on('pageerror',lambda e:errors.append(str(e)))
    async def route(r):
        nonlocal failed
        u=urlparse(r.request.url);path=u.path
        if u.netloc!='catalog-category.invalid':external.append(u.netloc);return await r.abort()
        if r.request.method!='GET':errors.append('unexpected method '+r.request.method);return await r.abort()
        paths.append(path)
        if path=='/':return await r.fulfill(path=ROOT/'index.html',content_type='text/html; charset=utf-8')
        if path=='/api/discovery':return await r.fulfill(json={'preview':preview,'catalogEnabled':True,'offers':OFFERS})
        if path.startswith('/api/discovery/branch/'):
            idx=next(i for i,o in enumerate(OFFERS) if o['branchId']==path.split('/')[-1])
            if idx==0 and hold:held.set();await release.wait()
            if idx==2 and not failed:failed=True;return await r.fulfill(status=503,body='unavailable')
            data=dict(preview=preview,catalogOnly=not preview,branchName=OFFERS[idx]['branchName'],address='محله نمونه',slots=[],menu=[MENU,LEGACY,SINGLE][idx])
            if preview:data.update(date='2026-12-23',firstDate='2026-12-23',lastDate='2026-12-23')
            return await r.fulfill(json=data)
        if path=='/api/discovery/preview/session':return await r.fulfill(json={'signedIn':False})
        if path.startswith('/api/discovery/preview/stars/'):return await r.fulfill(json={'count':0})
        if path=='/street-map.js':return await r.fulfill(content_type='application/javascript',body='window.KafeStreetMap={streets:async()=>{}};')
        if path=='/openfreemap.js' or path.startswith('/vendor/maplibre'):return await r.fulfill(content_type='text/css' if path.endswith('.css') else 'application/javascript',body='')
        f=(ROOT/path.lstrip('/')).resolve()
        if f.is_relative_to(ROOT.resolve()) and f.is_file():return await r.fulfill(path=f)
        return await r.fulfill(status=404,body='not found')
    await page.route('**/*',route)
    await page.goto(ORIGIN)
    await page.locator('#results .venue-choice').nth(2).wait_for(state='attached')
    if width<850:await page.locator('#panel > summary').click()
    group=page.locator('#catalog-menu-categories')
    buttons=group.locator('button')
    menu=page.locator('#branch-menu')
    rows=menu.locator('li:not(:first-child):not([hidden])')
    query=page.locator('#catalog-menu-query')
    async def select(i):await page.locator('#results .venue-choice').nth(i).evaluate('(e)=>e.click()')
    async def back():await page.locator('#branch-back').evaluate('(e)=>e.click()')
    async def names():return await buttons.evaluate_all('(es)=>es.map(e=>e.textContent)')
    async def active():return await group.locator('button[aria-pressed=true]').evaluate_all('(es)=>es.map(e=>e.textContent)')
    async def textrows():return await rows.evaluate_all('(es)=>es.map(e=>e.textContent)')
    async def pressed(name):await buttons.filter(has_text=name).first.click()
    await select(0)
    await query.wait_for(state='visible')
    await menu.locator('li').nth(40).wait_for(state='attached')
    # Missing group on exact V51 means actual baseline fails here; old behavior remains tested separately.
    await group.wait_for(state='visible',timeout=5000)
    checks['exact deduped category names in first-seen order']=await names()==['همه اقلام','گرم','سرد',MARKUP,LONG,'  گرم  ']
    checks['literal markup not inserted as HTML']=await group.locator('img').count()==0
    checks['all incl legacy invalid empty category rows']=await rows.count()==40
    checks['All is sole selected control initially']=await active()==['همه اقلام']
    checks['native touch-size visible controls']=await group.evaluate('(e)=>[...e.querySelectorAll("button")].every(b=>b.getBoundingClientRect().height>=44)')
    checks['long labels do not overflow chip']=await group.evaluate('(e)=>[...e.querySelectorAll("button")].every(b=>b.scrollWidth<=b.clientWidth+1)')
    n=len(paths)
    await buttons.first.focus()
    await page.keyboard.press('Tab')
    checks['keyboard category focus follows first-seen order']=await buttons.nth(1).evaluate('(e)=>document.activeElement===e')
    await page.keyboard.press('Space')
    checks['keyboard Space selects category']=await active()==['گرم']
    warm=await textrows()
    expects=[x['name'] for x in MENU if x.get('categoryName')=='گرم']
    checks['category preserves exact original row order']=all(t.startswith(name+' ·') for t,name in zip(warm,expects)) and len(warm)==len(expects)
    await query.fill('كاپوچينو')
    checks['combined old normalized name search and category']=await rows.count()==1 and 'گرم' in await rows.first.inner_text()
    await buttons.nth(2).click()
    checks['changing category retains query']=await query.input_value()=='كاپوچينو' and await rows.count()==1 and 'سرد' in await rows.first.inner_text()
    await query.fill('یافت نمی‌شود')
    checks['zero results keeps category strip and disarms menu focus']=await rows.count()==0 and await group.is_visible() and await menu.get_attribute('tabindex') is None
    await query.fill('')
    checks['clear restores keyboard target and selected category']=await active()==['سرد'] and await menu.get_attribute('tabindex')=='0'
    await buttons.first.click()
    checks['All restores same order and all items']=await rows.count()==40 and all(t.startswith(x['name']+' ·') for t,x in zip(await textrows(),MENU))
    await query.focus()
    await page.keyboard.press('Tab')
    checks['V51 Tab query reaches scroll list']=await menu.evaluate('(e)=>document.activeElement===e')
    top=await group.evaluate('(e)=>e.getBoundingClientRect().top')
    await menu.evaluate('(e)=>e.scrollTop=e.scrollHeight')
    top2=await group.evaluate('(e)=>e.getBoundingClientRect().top')
    checks['category strip stays fixed while reading inner menu']=await menu.evaluate('(e)=>e.scrollTop>100') and abs(top-top2)<=1
    await buttons.nth(1).click()
    checks['category navigation resets inner scroll to start']=await menu.evaluate('(e)=>e.scrollTop<=1')
    checks['no extra requests during navigation']=len(paths)==n
    checks['no x overflow']=await page.evaluate('document.documentElement.scrollWidth<=innerWidth+1')
    await back()
    checks['back clears choices and current menu']=not await group.is_visible() and await buttons.count()==0 and await menu.locator('li').count()==0
    await select(1)
    await query.wait_for(state='visible')
    checks['legacy 5-field retains menu and hides unknown categories']=not await group.is_visible() and await buttons.count()==0 and await rows.count()==2
    await back()
    hold=True;await select(0);await asyncio.wait_for(held.wait(),5)
    await page.locator('svg .pin').nth(1).evaluate('(e)=>e.dispatchEvent(new MouseEvent("click",{bubbles:true}))')
    await menu.get_by_text('قدیمی یک',exact=False).wait_for()
    release.set();await page.wait_for_timeout(100)
    checks['stale old category response cannot restore strip']=not await group.is_visible() and await buttons.count()==0 and await rows.count()==2
    await back();hold=False
    await select(2);await page.locator('#branch-retry').wait_for(state='visible')
    checks['error clears category and menu']=not await group.is_visible() and await buttons.count()==0 and await menu.locator('li').count()==0
    await page.locator('#branch-retry').evaluate('(e)=>e.click()')
    await group.wait_for(state='visible')
    checks['retry single truthful category plus All']=await names()==['همه اقلام','غذا'] and await rows.count()==2 and await active()==['همه اقلام']
    await buttons.nth(1).click()
    checks['single category filters unclassified only outside All']=await rows.count()==1 and 'خوراک' in await rows.first.inner_text()
    await back()
    preview=True
    await page.locator('#query').fill('پیش نمایش')
    await page.locator('#filters').evaluate('(e)=>e.requestSubmit()')
    await page.wait_for_function("!document.querySelector('#preview').hidden")
    await select(0);await menu.locator('li').nth(40).wait_for(state='attached')
    checks['preview unchanged even when response contains category field']=not await group.is_visible() and await buttons.count()==0 and not await query.is_visible() and await rows.count()==40
    checks['only intercepted GET and no page errors']=not errors and not external
    await ctx.close()
    return dict(width=width,height=height,checks=checks,errors=errors,external=external)

async def main():
    engine=sys.argv[1] if len(sys.argv)>1 else 'chromium';assert engine in ('chromium','webkit')
    async with async_playwright() as pw:
        exe=os.environ.get('KAFE2_CHROMIUM_PATH')
        browser=await (pw.webkit.launch(headless=True) if engine=='webkit' else pw.chromium.launch(headless=True,**({'executable_path':exe} if exe else {})))
        print('actual engine',engine,browser.version,flush=True)
        results=[await run(browser,w,h) for w,h in [(390,844),(1366,768)]]
        await browser.close()
    print(json.dumps(results,ensure_ascii=False,indent=2),flush=True)
    assert all(all(r['checks'].values()) for r in results)
if __name__=='__main__':asyncio.run(main())
