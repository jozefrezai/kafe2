# Permanent synthetic normal-catalog menu regression. Standard Playwright; no external traffic or SQL.
import asyncio,json,sys,os,tempfile
from pathlib import Path
from urllib.parse import urlparse,parse_qs
from playwright.async_api import async_playwright
BASE=Path(__file__).resolve().parents[2]/'src/Kafe2.Web/wwwroot'
D=Path(os.environ.get('KAFE2_BROWSER_ARTIFACTS') or tempfile.mkdtemp(prefix='kafe2-catalog-menu-'));D.mkdir(parents=True,exist_ok=True)
BROWSER=os.environ.get('KAFE2_CHROMIUM_PATH'); ORIGIN='https://catalog-menu.invalid'
OFFERS=[dict(branchId=f'00000000-0000-4000-8000-{i+1:012x}',offerId=f'10000000-0000-4000-8000-{i+1:012x}',branchName=f'کافه آزمایشی {i+1}',address=f'محله نمونه {i+1}',latitude=28.96+i*.0001,longitude=50.84+i*.0001,venueType=1,discountBasisPoints=1500,distanceKilometers=1.2) for i in range(3)]
MENU=[dict(variantId=f'20000000-0000-4000-8000-{i+1:012x}',name=f'نوشیدنی {i+1}',size='معمولی',priceRial=250000,inStock=True) for i in range(40)]
MENU[0].update(name='كاپوچينو',size='بزرگ',inStock=False);MENU[1].update(name='کاپوچینو',size='کوچک');MENU[2].update(name='<img src=x onerror=alert(1)>',size='بزرگ');MENU[3].update(name='قهوه\u200cسرد',size='معمولی')
async def run(browser,engine,width,height,theme):
 c=await browser.new_context(viewport={'width':width,'height':height},color_scheme=theme,service_workers='block');p=await c.new_page();errs=[];external=[];requests=[];checks=[];hold=False;held=asyncio.Event();release=asyncio.Event();failed=False;preview=False;abnormal="";p.on('pageerror',lambda e:errs.append(str(e)))
 def ck(x,label):assert x,label;checks.append(label)
 async def route(r):
  nonlocal failed,preview,hold,abnormal
  u=urlparse(r.request.url); path=u.path;requests.append(path)
  if u.netloc!='catalog-menu.invalid':external.append(u.netloc);return await r.abort()
  if r.request.method!='GET':errs.append('unexpected method '+r.request.method);return await r.abort()
  if path=='/':return await r.fulfill(path=BASE/'index.html',content_type='text/html; charset=utf-8')
  if path=='/api/discovery':
   q=parse_qs(u.query).get('q',[''])[0];preview=q=='پیش نمایش';abnormal=q if q in ('زیاد','خراب') else '';return await r.fulfill(json={'preview':preview,'catalogEnabled':True,'offers':OFFERS})
  if path.startswith('/api/discovery/branch/'):
   idx=next((i for i,o in enumerate(OFFERS) if o['branchId']==path.split('/')[-1]),-1);assert idx>=0
   if idx==0 and hold:held.set();await release.wait()
   if idx==2 and not failed:failed=True;return await r.fulfill(status=503,body='unavailable')
   data={'preview':preview,'catalogOnly':not preview,'branchName':OFFERS[idx]['branchName'],'address':OFFERS[idx]['address'],'slots':[],'menu':MENU if idx==0 else []}
   if abnormal=='زیاد' and idx==0:data['menu']=MENU+[dict(MENU[0],variantId='20000000-0000-4000-8000-000000000FFF')]
   if abnormal=='خراب' and idx==0:data['menu']={}
   if preview:data.update(date='2026-12-23',firstDate='2026-12-23',lastDate='2026-12-23')
   return await r.fulfill(json=data)
  if path=='/api/discovery/preview/session':return await r.fulfill(json={'signedIn':False})
  if path.startswith('/api/discovery/preview/stars/'):return await r.fulfill(json={'count':0})
  if path=='/street-map.js':return await r.fulfill(content_type='application/javascript',body='window.KafeStreetMap={streets:async()=>{}};')
  if path=='/openfreemap.js' or path.startswith('/vendor/maplibre'):return await r.fulfill(content_type='text/css' if path.endswith('.css') else 'application/javascript',body='')
  f=(BASE/path.lstrip('/')).resolve()
  if f.is_relative_to(BASE.resolve()) and f.is_file():return await r.fulfill(path=f)
  return await r.fulfill(status=404,body='not found')
 await p.route('**/*',route); await p.goto(ORIGIN);await p.locator('#results .venue-choice').nth(2).wait_for(state='attached')
 if width<850:await p.locator('#panel > summary').click()
 async def select(idx):await p.locator('#results .venue-choice').nth(idx).evaluate('(e)=>e.click()')
 await select(0); await p.locator('#catalog-menu-query').wait_for(state='visible'); rows=p.locator('#branch-menu li:not(:first-child):not([hidden])');q=p.locator('#catalog-menu-query');status=p.locator('#catalog-menu-status')
 ck(await rows.count()==40,'40 received rows visible');ck(await q.get_attribute('maxlength')=='120','bound query');ck(await p.locator('label[for=catalog-menu-query]').count()==1,'associated label');ck('۴۰' in await p.locator('#catalog-menu-limit').inner_text(),'honest cap')
 ck(await p.locator('#branch-menu img').count()==0,'markup literal');ck('تومان' in await rows.first.inner_text() and '۲۵٬۰۰۰' in await rows.first.inner_text(),'whole rial displayed toman')
 n=len(requests);await q.fill('کاپوچینو');ck(await rows.count()==2,'Persian and Arabic alias');ck('ناموجود' in await rows.first.inner_text(),'out-of-stock preserved');await q.fill('  بزرگ  ');ck(await rows.count()==2,'trimmed size and literal item');await q.fill('قهوه سرد');ck(await rows.count()==1,'joiner normalization');await q.fill('هیچ کالایی');ck(await rows.count()==0 and 'پیدا نشد' in await status.inner_text(),'zero match distinct');await q.fill('');ck(await rows.count()==40,'clear restore');ck(len(requests)==n,'filter no request');ck(await p.evaluate('document.documentElement.scrollWidth<=innerWidth+1'),'no x overflow');await p.screenshot(path=str(D/f'{engine}-{width}-{theme}-menu.png'),full_page=False);await q.fill('کاپوچینو');await p.screenshot(path=str(D/f'{engine}-{width}-{theme}-filtered.png'),full_page=False)
 await p.locator('#branch-back').evaluate('(e)=>e.click()');ck(await q.input_value()=='' and not await q.is_visible(),'back clears input and hides');ck(await p.locator('#branch-menu li').count()==0,'back clears public row DOM')
 hold=True;await select(0);await asyncio.wait_for(held.wait(),5);await p.locator('svg .pin').nth(1).evaluate('(e)=>e.dispatchEvent(new MouseEvent("click",{bubbles:true}))');await p.locator('#branch-menu').get_by_text('هنوز منو ثبت نشده',exact=False).wait_for();release.set();await p.wait_for_timeout(100);ck(not await q.is_visible() and await q.input_value()=='','late old branch cannot restore search');ck(await p.locator('#branch-menu li').count()==1,'empty branch distinct');await p.locator('#branch-back').evaluate('(e)=>e.click()');hold=False
 await select(2);await p.locator('#branch-retry').wait_for(state='visible');ck(not await q.is_visible() and await p.locator('#branch-menu li').count()==0,'failed detail no stale rows');await p.locator('#branch-retry').evaluate('(e)=>e.click()');await p.locator('#branch-menu').get_by_text('هنوز منو ثبت نشده',exact=False).wait_for();ck(not await q.is_visible(),'empty retry no search');await p.locator('#branch-back').evaluate('(e)=>e.click()')
 await p.locator('#query').fill('پیش نمایش');await p.locator('#filters').evaluate('(e)=>e.requestSubmit()');await p.wait_for_function("!document.querySelector('#preview').hidden");await select(0);await p.locator('#branch-menu li').nth(40).wait_for(state='attached');ck(not await q.is_visible(),'preview unchanged');ck(await p.locator('#branch-menu li:not(:first-child)').count()==40,'preview full menu unchanged')
 await p.locator('#branch-back').evaluate('(e)=>e.click()')
 for invalid in ['زیاد','خراب']:
  await p.locator('#query').fill(invalid);await p.locator('#filters').evaluate('(e)=>e.requestSubmit()');await p.wait_for_function("document.querySelector('#preview').hidden");await p.wait_for_timeout(50);await select(0);await p.locator('#branch-retry').wait_for(state='visible');ck(not await q.is_visible() and await p.locator('#branch-menu li').count()==0,'invalid normal menu shape fail closed '+invalid);await p.locator('#branch-back').evaluate('(e)=>e.click()')
 ck(not errs and not external,(errs,external));ck(await p.evaluate('sessionStorage.length===0'),'no session storage')
 await c.close();return dict(engine=engine,width=width,height=height,theme=theme,checks=checks,errors=errs,external=external,requests=len(requests))
async def main():
 engine=sys.argv[1] if len(sys.argv)>1 else 'chromium';assert engine in ('chromium','webkit');results=[]
 async with async_playwright() as pw:
  if engine=='webkit':b=await pw.webkit.launch(headless=True)
  else:b=await pw.chromium.launch(headless=True,**({'executable_path':BROWSER} if BROWSER else {}))
  print('actual engine',engine,b.version,flush=True)
  for w,h,t in [(390,844,'light'),(1366,768,'dark')]:
   r=await run(b,engine,w,h,t);results.append(r);print(engine,w,h,t,len(r['checks']),'PASS',flush=True)
  await b.close()
 (D/f'{engine}-results.json').write_text(json.dumps(results,ensure_ascii=False,indent=2));print('PASS',sum(len(r['checks']) for r in results),'checks',flush=True)
asyncio.run(main())
