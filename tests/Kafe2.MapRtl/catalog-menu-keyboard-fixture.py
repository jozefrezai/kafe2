# Normal public-catalog menu keyboard and lifecycle regression. All network requests intercepted.
import asyncio, json, os, sys
from pathlib import Path
from urllib.parse import urlparse
from playwright.async_api import async_playwright

ROOT = Path(__file__).resolve().parents[2] / 'src/Kafe2.Web/wwwroot'
ORIGIN = 'https://catalog-keyboard.invalid'
OFFERS = [dict(branchId=f'00000000-0000-4000-8000-{i+1:012x}', offerId=f'10000000-0000-4000-8000-{i+1:012x}', branchName=f'کافه آزمایشی {i+1}', address='محله نمونه', latitude=28.96+i*.0001, longitude=50.84, venueType=1, discountBasisPoints=1500, distanceKilometers=1.2) for i in range(2)]
MENU = [dict(variantId=f'20000000-0000-4000-8000-{i+1:012x}', name=f'قهوه {i+1}', size='معمولی', priceRial=250000, inStock=True) for i in range(40)]

async def run(browser, width, height):
    c = await browser.new_context(viewport={'width':width,'height':height}, service_workers='block')
    p = await c.new_page()
    errors, external, paths, checks = [], [], [], {}
    preview = False
    p.on('pageerror', lambda e: errors.append(str(e)))

    async def route(r):
        u = urlparse(r.request.url)
        if u.netloc != 'catalog-keyboard.invalid':
            external.append(u.netloc)
            return await r.abort()
        if r.request.method != 'GET':
            errors.append('unexpected method '+r.request.method)
            return await r.abort()
        path = u.path
        paths.append(path)
        if path == '/':
            return await r.fulfill(path=ROOT/'index.html', content_type='text/html; charset=utf-8')
        if path == '/api/discovery':
            return await r.fulfill(json=dict(preview=preview,catalogEnabled=True,offers=OFFERS))
        if path.startswith('/api/discovery/branch/'):
            idx = next(i for i,o in enumerate(OFFERS) if o['branchId']==path.split('/')[-1])
            data = dict(preview=preview,catalogOnly=not preview,branchName=OFFERS[idx]['branchName'],address='محله نمونه',slots=[],menu=MENU if idx==0 else [])
            if preview:
                data.update(date='2026-12-23',firstDate='2026-12-23',lastDate='2026-12-23')
            return await r.fulfill(json=data)
        if path == '/api/discovery/preview/session':
            return await r.fulfill(json=dict(signedIn=False))
        if path.startswith('/api/discovery/preview/stars/'):
            return await r.fulfill(json=dict(count=0))
        if path == '/street-map.js':
            return await r.fulfill(content_type='application/javascript', body='window.KafeStreetMap={streets:async()=>{}};')
        if path == '/openfreemap.js' or path.startswith('/vendor/maplibre'):
            return await r.fulfill(content_type='text/css' if path.endswith('.css') else 'application/javascript',body='')
        f = (ROOT/path.lstrip('/')).resolve()
        if f.is_relative_to(ROOT.resolve()) and f.is_file():
            return await r.fulfill(path=f)
        return await r.fulfill(status=404, body='not found')

    await p.route('**/*',route)
    await p.goto(ORIGIN)
    await p.locator('#results .venue-choice').nth(1).wait_for(state='attached')
    if width < 850:
        await p.locator('#panel > summary').click()
    menu = p.locator('#branch-menu')
    query = p.locator('#catalog-menu-query')

    async def select(i):
        await p.locator('#results .venue-choice').nth(i).evaluate('(e)=>e.click()')
    async def back():
        await p.locator('#branch-back').evaluate('(e)=>e.click()')
    async def authored():
        return await menu.get_attribute('tabindex') == '0' and bool(await menu.get_attribute('aria-label'))
    async def unarmed():
        return await menu.get_attribute('tabindex') is None and await menu.get_attribute('aria-label') is None

    await select(0)
    await query.wait_for(state='visible')
    await menu.locator('li').nth(40).wait_for(state='attached')
    checks['normal long catalogue scrollable']=await menu.evaluate('(e)=>e.scrollHeight > e.clientHeight + 100')
    checks['explicit named focus stop']=await authored()
    checks['query associated to result list']=await query.get_attribute('aria-controls')=='branch-menu'
    initial_requests=len(paths)
    await query.focus()
    await p.keyboard.press('Tab')
    checks['tab from query reaches menu']=await menu.evaluate('(e)=>document.activeElement===e')
    checks['visible inset keyboard focus ring']=await menu.evaluate('(e)=>{const s=getComputedStyle(e);return document.activeElement===e && s.outlineStyle!=="none" && parseFloat(s.outlineWidth)>=2 && parseFloat(s.outlineOffset)<0}')
    await p.keyboard.press('End')
    await p.wait_for_timeout(400)
    checks['keyboard End scrolls inner menu']=await menu.evaluate('(e)=>e.scrollTop > 100')
    await p.keyboard.press('Home')
    await p.wait_for_timeout(400)
    checks['keyboard Home returns inner menu']=await menu.evaluate('(e)=>e.scrollTop<=1')
    await query.focus()
    await query.fill('هیچ قلمی')
    checks['no-match list not authored focus stop']=await unarmed()
    await query.fill('')
    checks['clear restores authored target']=await authored()
    checks['no added requests by keyboard and filtering']=len(paths)==initial_requests
    checks['no x overflow']=await p.evaluate('document.documentElement.scrollWidth<=innerWidth+1')
    await back()
    checks['back clears focus semantics']=await unarmed()
    await select(1)
    await menu.get_by_text('هنوز منو ثبت نشده',exact=False).wait_for()
    checks['empty menu has no extra focus target']=await unarmed() and not await query.is_visible()
    await back()
    preview=True
    await p.locator('#query').fill('نمایش آزمایشی')
    await p.locator('#filters').evaluate('(e)=>e.requestSubmit()')
    await p.wait_for_function("!document.querySelector('#preview').hidden")
    await select(0)
    await menu.locator('li').nth(40).wait_for(state='attached')
    checks['preview list keeps previous focus attributes']=await unarmed() and not await query.is_visible()
    checks['only intercepted GET and no browser errors']=not errors and not external
    await c.close()
    return dict(width=width,height=height,checks=checks,errors=errors,external=external)

async def main():
    engine=sys.argv[1] if len(sys.argv)>1 else 'chromium'
    assert engine in ('chromium','webkit')
    async with async_playwright() as pw:
        exe=os.environ.get('KAFE2_CHROMIUM_PATH')
        b=await (pw.webkit.launch(headless=True) if engine=='webkit' else pw.chromium.launch(headless=True,**({'executable_path':exe} if exe else {})))
        print('actual engine',engine,b.version,flush=True)
        results=[await run(b,w,h) for w,h in [(390,844),(1366,768)]]
        await b.close()
    print(json.dumps(results,ensure_ascii=False,indent=2),flush=True)
    assert all(all(r['checks'].values()) for r in results)
if __name__ == '__main__':
    asyncio.run(main())
