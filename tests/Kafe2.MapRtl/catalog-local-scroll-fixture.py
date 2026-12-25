# Permanent synthetic normal-catalog list scroll and focus regression. No external traffic or SQL.
import asyncio,json,re,mimetypes,sys,os,tempfile
from pathlib import Path
from urllib.parse import urlparse,parse_qs
from playwright.async_api import async_playwright
BASE=Path(__file__).resolve().parents[2]/'src/Kafe2.Web/wwwroot'
D=Path(os.environ.get('KAFE2_BROWSER_ARTIFACTS') or tempfile.mkdtemp(prefix='kafe2-catalog-scroll-'));D.mkdir(parents=True,exist_ok=True)
BROWSER=os.environ.get('KAFE2_CHROMIUM_PATH')
ORIGIN='https://catalog-scroll.invalid'
OFFERS=[dict(branchId=f'00000000-0000-4000-8000-{i+1:012x}',offerId=f'10000000-0000-4000-8000-{i+1:012x}',branchName=f'کافه آزمایشی {i+1}',address=f'محله نمونه {i+1}',latitude=28.96+i*.0001,longitude=50.84+i*.0001,venueType=1,discountBasisPoints=1500,distanceKilometers=1.2) for i in range(24)]
async def run(browser,variant,width,height,theme):
 c=await browser.new_context(viewport={'width':width,'height':height},color_scheme=theme,service_workers='block');p=await c.new_page();errs=[];external=[];requests=[];p.on('pageerror',lambda e:errs.append(str(e)))
 async def route(r):
  u=urlparse(r.request.url); path=u.path;requests.append(path)
  if u.netloc!='catalog-scroll.invalid':external.append(u.netloc);return await r.abort()
  if r.request.method!='GET':errs.append('unexpected method '+r.request.method);return await r.abort()
  if path=='/':return await r.fulfill(path=BASE/'index.html',content_type='text/html; charset=utf-8')
  if path=='/api/discovery':
   q=parse_qs(u.query).get('q',[''])[0]; return await r.fulfill(json={'preview':False,'catalogEnabled':True,'offers':OFFERS[:3] if q=='کوتاه' else OFFERS})
  if path.startswith('/api/discovery/branch/'):
   return await r.fulfill(json={'preview':False,'catalogOnly':True,'branchName':'کافه آزمایشی','address':'محله نمونه','slots':[],'menu':[{'variantId':'20000000-0000-4000-8000-000000000001','name':'کاپوچینو','size':'بزرگ','priceRial':250000,'inStock':True}]})
  if path=='/street-map.js':return await r.fulfill(content_type='application/javascript',body='window.KafeStreetMap={streets:async()=>{}};')
  if path=='/openfreemap.js' or path.startswith('/vendor/maplibre'):return await r.fulfill(content_type='text/css' if path.endswith('.css') else 'application/javascript',body='')
  f=(BASE/path.lstrip('/')).resolve()
  if f.is_relative_to(BASE.resolve()) and f.is_file():return await r.fulfill(path=f)
  return await r.fulfill(status=404,body='not found')
 await p.route('**/*',route); await p.goto(ORIGIN);await p.locator('#results .venue-choice').nth(23).wait_for(state='attached')
 # open mobile details element without changing app selection
 if width<850: await p.locator('#panel > summary').click()
 await p.wait_for_function("document.querySelector('#panel').scrollHeight > document.querySelector('#panel').clientHeight + 200"); await p.screenshot(path=str(D/f'{width}x{height}-{theme}-list.png'),full_page=False); assert await p.evaluate('document.documentElement.scrollWidth<=innerWidth+1')
 await p.locator('#panel').evaluate('(e)=>e.scrollTop=500'); await p.wait_for_timeout(50)
 before=await p.locator('#panel').evaluate('(e)=>e.scrollTop'); assert before>200,(width,before)
 # select visible-near current list scroll with DOM click to prevent unrelated Playwright autoscroll
 await p.locator('#results .venue-choice').nth(8).evaluate('(e)=>e.click()');await p.locator('#branch-details').wait_for(state='visible'); await p.locator('#branch-menu').get_by_text('کاپوچینو',exact=False).wait_for()
 detailFocus=await p.evaluate('document.activeElement?.id==="branch-title"'); await p.screenshot(path=str(D/f'{width}x{height}-{theme}-detail.png'),full_page=False); assert await p.evaluate('document.documentElement.scrollWidth<=innerWidth+1')
 await p.locator('#branch-back').evaluate('(e)=>e.click()');await p.locator('#branch-details').wait_for(state='hidden')
 after=await p.locator('#panel').evaluate('(e)=>e.scrollTop'); focus=await p.evaluate("document.activeElement?.closest('#results li')?.dataset.id")
 preserved=abs(after-before)<=3
 visibleFocus=await p.evaluate('''()=>{const e=document.activeElement,p=document.querySelector('#panel');const a=e?.getBoundingClientRect(),b=p.getBoundingClientRect();return !!a&&a.height>0&&Math.min(a.bottom,b.bottom,innerHeight)-Math.max(a.top,b.top,0)>=Math.min(16,a.height)}''')
 if variant=='candidate':assert detailFocus and visibleFocus,(focus,detailFocus,visibleFocus)
 await p.screenshot(path=str(D/f'{width}x{height}-{theme}-returned.png'),full_page=False)
 # select another map marker from list scroll, switch while detail, then back.
 await p.locator('#panel').evaluate('(e)=>e.scrollTop=700'); before2=await p.locator('#panel').evaluate('(e)=>e.scrollTop')
 await p.locator('#results .venue-choice').nth(11).evaluate('(e)=>e.click()');await p.locator('#branch-details').wait_for(state='visible')
 await p.locator('#map-pins [data-id]').last.evaluate('(e)=>e.dispatchEvent(new MouseEvent("click",{bubbles:true}))') if await p.locator('#map-pins [data-id]').count() else await p.locator('svg .pin').last.evaluate('(e)=>e.dispatchEvent(new MouseEvent("click",{bubbles:true}))')
 await p.locator('#branch-back').evaluate('(e)=>e.click()'); await p.locator('#branch-details').wait_for(state='hidden'); after2=await p.locator('#panel').evaluate('(e)=>e.scrollTop')
 switched=abs(after2-before2)<=3
 switchedFocus=await p.evaluate('''()=>{const e=document.activeElement,p=document.querySelector('#panel');const a=e?.getBoundingClientRect(),b=p.getBoundingClientRect();return !!a&&a.height>0&&Math.min(a.bottom,b.bottom,innerHeight)-Math.max(a.top,b.top,0)>=Math.min(16,a.height)}''')
 if variant=='candidate':assert switchedFocus,(width,after2)
 # Successful list replacement while detail remains selected invalidates old return state.
 await p.locator('#panel').evaluate('(e)=>e.scrollTop=500'); await p.locator('#results .venue-choice').first.evaluate('(e)=>e.click()');await p.locator('#branch-details').wait_for(state='visible')
 await p.locator('#query').fill('کوتاه'); await p.locator('#filters').evaluate('(e)=>e.requestSubmit()');await p.wait_for_function("document.querySelectorAll('#results .venue-choice').length===3")
 await p.locator('#branch-details').wait_for(state='visible'); await p.locator('#branch-back').evaluate('(e)=>e.click()');await p.locator('#branch-details').wait_for(state='hidden')
 searchmax=await p.locator('#panel').evaluate('(e)=>Math.max(0,e.scrollHeight-e.clientHeight)'); current=await p.locator('#panel').evaluate('(e)=>e.scrollTop'); assert 0<=current<=1,(searchmax,current)
 # same-page controls; no external or customer route requests.
 assert not errs and not external,(errs,external)
 assert all('/preview/' not in x for x in requests)
 assert await p.evaluate('sessionStorage.length===0 && localStorage.length<=2') # theme prefs only
 row=dict(variant=variant,width=width,height=height,theme=theme,before=before,after=after,before2=before2,after2=after2,preserved=preserved,switched=switched,searchMax=searchmax,returnedAfterSearch=current,detailFocus=detailFocus,visibleFocus=visibleFocus,switchedFocus=switchedFocus,errors=errs,external=external,focus=focus)
 if variant=='candidate': assert preserved and switched,row
 await c.close();return row
async def main():
 results=[]
 async with async_playwright() as pw:
  engine=sys.argv[1] if len(sys.argv)>1 else 'chromium';assert engine in ('chromium','webkit')
  b=await (pw.webkit.launch(headless=True) if engine=='webkit' else pw.chromium.launch(headless=True,**({'executable_path':BROWSER} if BROWSER else {})));print('actual engine',engine,b.version,flush=True)
  for variant in ['candidate']:
   for width,height in [(360,800),(430,932),(768,1024),(1366,768),(1920,1080)]:
    for theme in ['light','dark']:
     row=await run(b,variant,width,height,theme);results.append(row);print(row,flush=True)
  await b.close()
 (D/f'{engine}-scroll-results.json').write_text(json.dumps(results,ensure_ascii=False,indent=2));print('PASS',len(results),'groups',flush=True)
asyncio.run(main())
