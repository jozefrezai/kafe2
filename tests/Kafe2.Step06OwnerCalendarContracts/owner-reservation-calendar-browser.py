"""Actual source owner operations mount + calendar module with intercepted synthetic HTTP. No SQL/auth/provider."""
import asyncio, json, os, sys
from pathlib import Path
from urllib.parse import urlsplit, parse_qs
from datetime import datetime, timedelta, timezone
from playwright.async_api import async_playwright
ROOT=Path(__file__).resolve().parents[2]/'src/Kafe2.Web/wwwroot'
ORIGIN='https://owner-calendar.invalid';API='/ui13/organization/owner'
B='11111111-1111-4111-8111-111111111111';R='22222222-2222-4222-8222-222222222222';R2='33333333-3333-4333-8333-333333333333'
EP=API+'/branches/'+B
SESSION={'lastSuccessfulLoginUtc':'2026-12-24T00:00:00Z','sessions':[{'isCurrent':True,'issuedUtc':'2026-12-24T00:00:00Z','expiresUtc':'2026-12-24T08:00:00Z'}]}
ROW={'id':R,'currentSeatLabel':None,'party':2,'startsUtc':'2026-12-24T12:00:00Z','visitEndsUtc':'2026-12-24T13:00:00Z','state':'confirmed'}
ROW2={**ROW,'id':R2,'currentSeatLabel':'<b>میز</b>','startsUtc':'2026-12-25T20:15:00Z','visitEndsUtc':'2026-12-25T21:00:00Z','state':'arrived'}
def midnight(day):
    return (datetime.fromisoformat(day).replace(tzinfo=timezone.utc)-timedelta(hours=3,minutes=30)).isoformat().replace('+00:00','Z')
TODAY={'branchId':B,'localDay':'2026-12-24','timeZone':'Asia/Tehran','fromUtc':midnight('2026-12-24'),'untilUtc':midnight('2026-12-25'),'items':[ROW],'truncated':False}
def report(view='week',anchor='2026-12-24',a='2026-12-19',b='2026-12-26',c='2026-12-24',d='2026-12-26',rows=(ROW,ROW2),truncated=False):
    return {'branchId':B,'view':view,'anchorLocalDate':anchor,'todayLocalDate':'2026-12-24','timeZone':'Asia/Tehran','requestedFromLocal':a,'requestedUntilLocal':b,'readableFromLocal':c,'readableUntilLocal':d,'fromUtc':midnight(c),'untilUtc':midnight(d),'items':list(rows),'truncated':truncated}
def shell(flag):
    attr=' data-owner-reservation-calendar="true"' if flag else ''
    return f'''<!doctype html><html lang="fa" dir="rtl"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><link rel="stylesheet" href="/discovery.css"><link rel="stylesheet" href="/ops-panels.css"></head><body class="ops-page" data-role="owner" data-owner-today-reservations="true"{attr}><main class="ops" id="portal-account"><div id="info">شعبه آزمایشی</div><button id="portal-logout">خروج</button><button id="portal-revoke">لغو</button></main><script type="module">import {{mount}} from '/ui13-owner-operations.js';mount(document.querySelector('#info'),'{B}',()=>{{throw Error('Unexpected write');}});document.body.dataset.fixtureMounted='true';</script></body></html>'''
async def suite(browser,width):
    checks={}; errors=[]; external=[]
    for flag in (False,True):
        c=await browser.new_context(viewport={'width':width,'height':844},service_workers='block',color_scheme='dark' if width==1366 else 'light')
        paths=[];assets=[];value=report();code=200
        p=await c.new_page(); p.set_default_timeout(6000)
        p.on('pageerror',lambda e:errors.append(str(e)))
        async def route(r):
            u=urlsplit(r.request.url)
            if f'{u.scheme}://{u.netloc}'!=ORIGIN or r.request.method!='GET':
                external.append(u.netloc);return await r.abort()
            if u.path=='/':return await r.fulfill(status=200,body=shell(flag),content_type='text/html; charset=utf-8')
            if u.path.startswith(API+'/'):
                paths.append(u.path+('?' + u.query if u.query else ''))
                if u.path==API+'/sessions':return await r.fulfill(status=200,json=SESSION)
                if u.path==EP+'/today-reservations':return await r.fulfill(status=200,json=TODAY)
                if u.path==EP+'/reservation-calendar':
                    q=parse_qs(u.query)
                    if q!={'view':[value['view']],'date':[value['anchorLocalDate']]}:
                        errors.append('unexpected calendar wire selection');return await r.fulfill(status=400,body='')
                    return await r.fulfill(status=code,json=value)
                errors.append('unexpected owner API');return await r.fulfill(status=404,body='')
            f=(ROOT/u.path.lstrip('/')).resolve()
            if f.is_relative_to(ROOT.resolve()) and f.is_file():
                assets.append(u.path);return await r.fulfill(path=f)
            return await r.fulfill(status=404,body='')
        await p.route('**/*',route)
        await p.goto(ORIGIN)
        await p.wait_for_function("document.body.dataset.fixtureMounted==='true'")
        await p.locator('[data-owner-today-reservations-view]').wait_for(state='attached')
        detail=p.locator('[data-owner-reservation-calendar-view]')
        if not flag:
            checks['absent flag has no calendar import, UI or request; existing today still mounts']=await detail.count()==0 and '/ui13-owner-reservation-calendar.js' not in assets and not paths
            await c.close();continue
        await detail.wait_for(state='attached')
        await detail.locator('summary').click()
        refresh=detail.get_by_role('button',name='خواندن یا تازه‌سازی تقویم')
        select=detail.locator('select')
        status=detail.get_by_role('status')
        listbox=detail.locator('.owner-calendar-days')
        days=listbox.locator(':scope > li')
        outside=days.filter(has=p.locator('p',has_text='خارج از بازهٔ قابل نمایش'))
        week=detail.get_by_role('button',name='هفتگی',exact=True);month=detail.get_by_role('button',name='ماهانه',exact=True);day=detail.get_by_role('button',name='روزانه',exact=True)
        checks['no new API before explicit load']=not paths and await week.get_attribute('aria-pressed')=='true' and await select.is_disabled()
        await refresh.click();await days.nth(6).wait_for()
        checks['exact first before-today-calendar-after sequence']=paths==[API+'/sessions',EP+'/today-reservations',EP+'/reservation-calendar?view=week&date=2026-12-24',API+'/sessions']
        checks['bounded Persian select with exact nominal wire values']=await select.locator('option').count()==32 and await select.input_value()=='2026-12-24' and await select.locator('option').last.get_attribute('value')=='2027-01-24' and '۱۴۰۵' in await select.locator('option').first.inner_text()
        checks['week has 7 day cards, 5 clipped past dates and 2 proven-row cells']=await days.count()==7 and await outside.count()==5 and await days.locator('[data-owner-calendar-state]').count()==2
        checks['literal seat markup and cross-midnight end preserved']=await days.locator('b').count()==0 and '<b>میز</b>' in await days.nth(6).inner_text() and await days.nth(6).locator('time').last.get_attribute('datetime')==ROW2['visitEndsUtc']
        checks['desktop calendar grid, mobile stacked cards']=await listbox.evaluate("(e)=>getComputedStyle(e).gridTemplateColumns.split(' ').length")== (7 if width==1366 else 1)
        checks['no horizontal viewport overflow']=await p.evaluate('document.documentElement.scrollWidth<=innerWidth+1')
        await month.focus();await p.keyboard.press('Space')
        checks['keyboard view switch clears old cards without read and selects new mode']=await days.count()==0 and len(paths)==4 and await month.get_attribute('aria-pressed')=='true'
        value=report('month','2026-12-24','2026-12-22','2027-01-21','2026-12-24','2027-01-21')
        await refresh.click();await days.nth(29).wait_for()
        checks['Persian month actual 30 days and clipped past']=await days.count()==30 and await outside.count()==2 and len(paths)==7
        await select.select_option('2027-01-24')
        checks['date change clears old cards without extra request']=await days.count()==0 and len(paths)==7
        value=report('month','2027-01-24','2027-01-21','2027-02-20','2027-01-21','2027-01-25',())
        await refresh.click();await days.nth(29).wait_for()
        checks['last selectable anchor clips future 26 days']=await outside.count()==26 and len(paths)==10
        await day.click();value=report('day','2027-01-24','2027-01-24','2027-01-25','2027-01-24','2027-01-25',(),True)
        await refresh.click();await days.first.wait_for()
        checks['truncated zero rows never reports complete empty day']=await days.count()==1 and 'کامل نیست' in await status.inner_text() and 'کامل بررسی نشده' in await days.first.inner_text() and 'گزارش نشده' not in await days.first.inner_text()
        code=503;await refresh.click()
        await p.wait_for_function("document.querySelector('[data-owner-reservation-calendar-view] [role=status]').textContent.includes('در دسترس نیست')")
        checks['503 clears rows/date authority and is not zero']=await days.count()==0 and await select.is_disabled() and await select.locator('option').count()==0
        code=200;value=report('day','2026-12-24','2026-12-24','2026-12-25','2026-12-24','2026-12-25',[ROW])
        await refresh.click();await days.first.wait_for()
        checks['503 recovery obtains fresh branch today again']=paths[-4:]==[API+'/sessions',EP+'/today-reservations',EP+'/reservation-calendar?view=day&date=2026-12-24',API+'/sessions']
        await p.locator('#portal-logout').click()
        checks['logout capture clears both rows and date and blocks read']=await days.count()==0 and await select.is_disabled() and await refresh.is_disabled()
        await c.close()
    checks['no unexpected site requests or script errors']=not errors and not external
    return {'width':width,'checks':checks,'errors':errors,'external':external}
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
