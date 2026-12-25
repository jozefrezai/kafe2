"""Actual owner operations mount and card/list/timeline styling, fully intercepted synthetic GET only."""
import asyncio,json,os,sys
from pathlib import Path
from urllib.parse import urlsplit
from playwright.async_api import async_playwright
ROOT=Path(__file__).resolve().parents[2]/'src/Kafe2.Web/wwwroot'
ORIGIN='https://owner-card.invalid';API='/ui13/organization/owner'
B='11111111-1111-4111-8111-111111111111';R='22222222-2222-4222-8222-222222222222';R2='33333333-3333-4333-8333-333333333333'
EP=API+'/branches/'+B+'/today-reservations';SESSIONS=API+'/sessions'
SESSION={'lastSuccessfulLoginUtc':'2026-12-24T00:00:00Z','sessions':[{'isCurrent':True,'issuedUtc':'2026-12-24T00:00:00Z','expiresUtc':'2026-12-24T08:00:00Z'}]}
ROW={'id':R,'currentSeatLabel':None,'party':2,'startsUtc':'2026-12-24T12:00:00Z','visitEndsUtc':'2026-12-24T13:00:00Z','state':'confirmed'}
ROW2={**ROW,'id':R2,'currentSeatLabel':'<b>میز</b>','startsUtc':'2026-12-24T20:15:00Z','visitEndsUtc':'2026-12-24T21:00:00Z','state':'arrived'}
def data(items=(ROW,ROW2),truncated=True):
    return {'branchId':B,'localDay':'2026-12-24','timeZone':'Asia/Tehran','fromUtc':'2026-12-23T20:30:00Z','untilUtc':'2026-12-24T20:30:00Z','items':list(items),'truncated':truncated}
HTML=f'''<!doctype html><html lang="fa" dir="rtl"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><link rel="stylesheet" href="/discovery.css"><link rel="stylesheet" href="/ops-panels.css"></head><body class="ops-page" data-role="owner" data-owner-today-reservations="true" data-owner-reservation-calendar="true"><main class="ops" id="portal-account"><div id="info">شعبه آزمایشی</div><button id="portal-logout">خروج</button><button id="portal-revoke">لغو</button></main><script type="module">import {{mount}} from '/ui13-owner-operations.js';mount(document.querySelector('#info'),'{B}',()=>{{throw Error('Unexpected write');}});document.body.dataset.fixtureMounted='true';</script></body></html>'''
async def suite(browser,width):
    c=await browser.new_context(viewport={'width':width,'height':844},service_workers='block',color_scheme='light' if width<850 else 'dark')
    p=await c.new_page();p.set_default_timeout(6000)
    paths=[];errors=[];external=[];checks={};response=data();code=200
    p.on('pageerror',lambda e:errors.append(str(e)))
    async def route(r):
        u=urlsplit(r.request.url)
        if f'{u.scheme}://{u.netloc}'!=ORIGIN or r.request.method!='GET':
            external.append(u.netloc);return await r.abort()
        if u.path=='/':return await r.fulfill(status=200,body=HTML,content_type='text/html; charset=utf-8')
        if u.path.startswith(API+'/'):
            paths.append(u.path+('?' + u.query if u.query else ''))
            if u.path==SESSIONS:return await r.fulfill(status=200,json=SESSION)
            if u.path==EP:return await r.fulfill(status=code,json=response)
            errors.append('unexpected owner API');return await r.fulfill(status=404,body='')
        f=(ROOT/u.path.lstrip('/')).resolve()
        if f.is_relative_to(ROOT.resolve()) and f.is_file():return await r.fulfill(path=f)
        return await r.fulfill(status=404,body='')
    await p.route('**/*',route);await p.goto(ORIGIN)
    await p.wait_for_function("document.body.dataset.fixtureMounted==='true'")
    detail=p.locator('[data-owner-today-reservations-view]');await detail.wait_for(state='attached')
    calendar=p.locator('[data-owner-reservation-calendar-view]');await calendar.wait_for(state='attached')
    await detail.locator('summary').click()
    load=detail.get_by_role('button',name='نمایش یا تازه‌سازی رزروهای امروز')
    listmode=detail.get_by_role('button',name='فهرست',exact=True);card=detail.get_by_role('button',name='کارت',exact=True);timeline=detail.get_by_role('button',name='خط زمان',exact=True)
    modes=detail.get_by_role('group',name='نمای رزروهای امروز')
    lst=detail.locator('ul');rows=lst.locator(':scope > li');status=detail.get_by_role('status')
    checks['three real buttons, list default, separate calendar mounted without GET']=await modes.get_by_role('button').count()==3 and await listmode.get_attribute('aria-pressed')=='true' and not paths
    await load.click();await rows.nth(1).wait_for()
    checks['only exact current today read with before-after proof']=paths==[SESSIONS,EP,SESSIONS]
    initial=await lst.inner_text();warning=await status.inner_text()
    await lst.evaluate('(e)=>{window.fixtureList=e;window.fixtureRows=[...e.children]}')
    await card.focus();await p.keyboard.press('Space')
    checks['native keyboard selects card with single pressed state']=await card.get_attribute('aria-pressed')=='true' and await listmode.get_attribute('aria-pressed')=='false' and await timeline.get_attribute('aria-pressed')=='false'
    checks['same single exact list and row objects']=await lst.count()==1 and await lst.evaluate('(e)=>e===window.fixtureList&&e.children.length===window.fixtureRows.length&&[...e.children].every((n,i)=>n===window.fixtureRows[i])')
    checks['same ordered row text, IDs, starts and ends, no added request']=await lst.inner_text()==initial and len(paths)==3 and await rows.nth(1).locator('time').last.get_attribute('datetime')==ROW2['visitEndsUtc'] and R in await rows.nth(0).inner_text() and R2 in await rows.nth(1).inner_text()
    checks['literal markup and distinct explicit state markers']=await rows.locator('b').count()==0 and '<b>میز</b>' in await rows.nth(1).inner_text() and await rows.nth(0).get_attribute('data-owner-today-state')=='confirmed' and await rows.nth(1).get_attribute('data-owner-today-state')=='arrived' and await rows.nth(0).evaluate('(e)=>getComputedStyle(e).borderInlineStartColor')!=await rows.nth(1).evaluate('(e)=>getComputedStyle(e).borderInlineStartColor')
    geometry=await rows.evaluate_all('(es)=>es.map(e=>{const b=e.getBoundingClientRect();return {x:b.x,y:b.y,w:b.width,h:b.height}})')
    checks['responsive card grid mobile stack and desktop columns']=await lst.evaluate('(e)=>getComputedStyle(e).display')=='grid' and ((abs(geometry[0]['x']-geometry[1]['x'])<=1 and geometry[1]['y']>geometry[0]['y']) if width<850 else (abs(geometry[0]['y']-geometry[1]['y'])<=1 and abs(geometry[0]['x']-geometry[1]['x'])>1))
    checks['bounded card text no viewport overflow']=await p.evaluate('document.documentElement.scrollWidth<=innerWidth+1') and all(a['x']>=-1 and a['x']+a['w']<=width+1 for a in geometry)
    await timeline.click()
    checks['timeline still has same objects, text, state and marker']=await lst.get_attribute('data-owner-today-view')=='timeline' and await lst.inner_text()==initial and await lst.evaluate('(e)=>e===window.fixtureList&&[...e.children].every((n,i)=>n===window.fixtureRows[i])') and await rows.nth(0).evaluate("(e)=>getComputedStyle(e,'::before').backgroundColor")!=await rows.nth(1).evaluate("(e)=>getComputedStyle(e,'::before').backgroundColor")
    await listmode.click();await card.click()
    checks['switch list-card keeps original warning and no GET']=await status.inner_text()==warning and '۲۵ مورد اول' in warning and len(paths)==3
    code=503;await load.click();await p.wait_for_function("document.querySelector('[data-owner-today-reservations-view] [role=status]').textContent.includes('در دسترس نیستند')")
    checks['503 card clears prior rows without claiming empty']=await rows.count()==0 and 'ثبت نشده' not in await status.inner_text() and await lst.get_attribute('data-owner-today-view')=='card'
    code=200;response=data((),False);await load.click();await p.wait_for_function("document.querySelector('[data-owner-today-reservations-view] [role=status]').textContent.includes('ثبت نشده')")
    checks['actual valid empty remains truthful in card']=await rows.count()==0 and await card.get_attribute('aria-pressed')=='true'
    response=data();await load.click();await rows.nth(1).wait_for()
    n=len(paths);await p.locator('#portal-logout').click()
    checks['logout capture clears same card and blocks refresh']=await rows.count()==0 and await load.is_disabled() and len(paths)==n
    await listmode.click();await timeline.click();await card.click()
    checks['blocked mode changes cannot restore rows or send GET']=await rows.count()==0 and len(paths)==n
    await p.locator('#info').evaluate("(e)=>e.textContent='شعبه دیگر'");await detail.wait_for(state='detached')
    checks['existing branch disposal removes panel and leaves no card data']=await detail.count()==0 and len(paths)==n
    checks['no private/live data, unexpected requests or script errors']=not errors and not external
    await c.close()
    return dict(width=width,checks=checks,errors=errors,external=external)
async def main():
    engine=sys.argv[1] if len(sys.argv)>1 else 'chromium';assert engine in ('chromium','webkit')
    async with async_playwright() as pw:
        exe=os.environ.get('KAFE2_CHROMIUM_PATH')
        b=await (pw.webkit.launch(headless=True) if engine=='webkit' else pw.chromium.launch(headless=True,**({'executable_path':exe} if exe else {})))
        print('actual engine',engine,b.version,flush=True)
        results=[await suite(b,w) for w in (390,1366)]
        await b.close()
    print(json.dumps(results,ensure_ascii=False,indent=2),flush=True)
    assert all(all(r['checks'].values()) for r in results)
if __name__=='__main__':asyncio.run(main())
