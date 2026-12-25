"""Actual unified-entry source UI in intercepted secure/insecure synthetic browser. No live authentication."""
import asyncio,json,os,sys
from pathlib import Path
from urllib.parse import urlsplit
from playwright.async_api import async_playwright
ROOT=Path(__file__).resolve().parents[2]/'src/Kafe2.Web/wwwroot'
HOST='entry-reveal.invalid';ENDPOINT='/ui13/organization/signin'
TEMPLATE=(ROOT/'ui13-enter.html').read_text()
async def run(browser,width):
    checks={};errors=[];external=[]
    for ready,protocol in [(False,'https'),(True,'http'),(True,'https')]:
        c=await browser.new_context(viewport={'width':width,'height':844},service_workers='block',color_scheme='light' if width<850 else 'dark')
        p=await c.new_page();p.set_default_timeout(6000)
        requests=[];held=asyncio.Event();release=asyncio.Event();phase='failure'
        p.on('pageerror',lambda e:errors.append(str(e)))
        async def route(r):
            u=urlsplit(r.request.url)
            if u.netloc!=HOST or u.scheme!=protocol:
                external.append(u.netloc);return await r.abort()
            if u.path==ENDPOINT and r.request.method=='POST':
                requests.append({'path':u.path,'body':json.loads(r.request.post_data or '{}')})
                if phase=='failure':
                    held.set();await release.wait();return await r.fulfill(status=401,json={})
                return await r.fulfill(status=200,json={'role':'owner'})
            if r.request.method!='GET':
                errors.append('unexpected write');return await r.abort()
            if u.path=='/enter':
                return await r.fulfill(status=200,body=TEMPLATE.replace('data-ready="false"','data-ready="true"') if ready else TEMPLATE,content_type='text/html; charset=utf-8')
            if u.path=='/owner/login':
                return await r.fulfill(status=200,body='<html lang="fa" dir="rtl"><p>نقش آزمایشی مقصد</p></html>',content_type='text/html; charset=utf-8')
            f=(ROOT/u.path.lstrip('/')).resolve()
            if f.is_relative_to(ROOT.resolve()) and f.is_file():return await r.fulfill(path=f)
            return await r.fulfill(status=404,body='')
        await p.route('**/*',route)
        await p.goto(f'{protocol}://{HOST}/enter')
        form=p.locator('form');password=p.locator('#password');reveal=p.locator('#password-reveal');submit=form.locator('button[type=submit]')
        if not ready or protocol!='https':
            checks['non-ready form stays hidden' if not ready else 'insecure form stays hidden']=not await form.is_visible() and not await reveal.is_visible() and await password.get_attribute('type')=='password' and not requests
            await c.close();continue
        await form.wait_for(state='visible')
        checks['secure form starts masked with native labelled non-submit button']=await password.get_attribute('type')=='password' and await reveal.get_attribute('type')=='button' and await reveal.get_attribute('aria-controls')=='password' and await reveal.get_attribute('aria-pressed')=='false'
        await p.locator('#login').fill('synthetic-ui-user')
        await password.fill('synthetic-only-password')
        await reveal.focus();await p.keyboard.press('Space')
        checks['keyboard reveal exposes only input type and maintains same value without POST']=await password.get_attribute('type')=='text' and await password.input_value()=='synthetic-only-password' and await reveal.get_attribute('aria-pressed')=='true' and 'پنهان کردن رمز' in await reveal.inner_text() and not requests
        await p.keyboard.press('Space')
        checks['keyboard hide restores mask and aria without changing value']=await password.get_attribute('type')=='password' and await password.input_value()=='synthetic-only-password' and await reveal.get_attribute('aria-pressed')=='false'
        await reveal.click()
        checks['small/mobile and desktop layout no x overflow']=await p.evaluate('document.documentElement.scrollWidth<=innerWidth+1') and (await reveal.bounding_box())['height']>=44
        await submit.click() # empty required authenticator input triggers actual native invalid event.
        checks['native invalid event remasks immediately, keeps value and sends no POST']=await password.get_attribute('type')=='password' and await password.input_value()=='synthetic-only-password' and not requests
        await reveal.click()
        await p.evaluate("window.dispatchEvent(new Event('blur'))")
        checks['window loss remasks without secret change or POST']=await password.get_attribute('type')=='password' and await password.input_value()=='synthetic-only-password' and not requests
        await reveal.click()
        await p.evaluate("window.dispatchEvent(new Event('pagehide'))")
        checks['pagehide remasks without secret change or POST']=await password.get_attribute('type')=='password' and await password.input_value()=='synthetic-only-password' and not requests
        await p.locator('#code').fill('۱۲٣٤۵۶');await p.locator('#remember').check()
        await reveal.click();await submit.click();await asyncio.wait_for(held.wait(),5)
        checks['valid submit remasks, wipes factor inputs and disables both controls while pending']=await password.get_attribute('type')=='password' and await password.input_value()=='' and await p.locator('#code').input_value()=='' and await reveal.is_disabled() and await submit.is_disabled()
        await form.evaluate("(e)=>e.dispatchEvent(new Event('submit',{bubbles:true,cancelable:true}))")
        checks['duplicate pending submit sends no new POST']=len(requests)==1
        expected={'login':'synthetic-ui-user','password':'synthetic-only-password','code':'123456','rememberBrowser':True}
        checks['original credential shape unchanged']=requests==[{'path':ENDPOINT,'body':expected}]
        release.set();await p.wait_for_function("document.querySelector('form').getAttribute('aria-busy')==='false'")
        checks['401 restores masked empty controls with same generic fallback']=await password.get_attribute('type')=='password' and await password.input_value()=='' and not await reveal.is_disabled() and not await submit.is_disabled() and await p.locator('#role-entrances').evaluate('(e)=>e.open')
        checks['reveal persists no secrets or new storage preference']=await p.evaluate('localStorage.length===0&&sessionStorage.length===0')
        phase='success'
        await password.fill('synthetic-only-password');await p.locator('#code').fill('۱۲٣٤۵۶');await reveal.click();await submit.click()
        await p.wait_for_url(f'https://{HOST}/owner/login')
        checks['validated fixed role-only redirect after reveal remains unchanged']=len(requests)==2 and requests[-1]=={'path':ENDPOINT,'body':expected}
        await c.close()
    checks['no unexpected network or page errors']=not errors and not external
    return dict(width=width,checks=checks,errors=errors,external=external)
async def main():
    engine=sys.argv[1] if len(sys.argv)>1 else 'chromium';assert engine in ('chromium','webkit')
    async with async_playwright() as pw:
        exe=os.environ.get('KAFE2_CHROMIUM_PATH')
        b=await (pw.webkit.launch(headless=True) if engine=='webkit' else pw.chromium.launch(headless=True,**({'executable_path':exe} if exe else {})))
        print('actual engine',engine,b.version,flush=True)
        results=[await run(b,w) for w in (390,1366)]
        await b.close()
    print(json.dumps(results,ensure_ascii=False,indent=2),flush=True)
    assert all(all(r['checks'].values()) for r in results)
if __name__=='__main__':asyncio.run(main())
