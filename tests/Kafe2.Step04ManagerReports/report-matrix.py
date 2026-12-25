"""Actual WebKit26.5 exact V16 manager branch/activity/growth/layout read-only browser fixture.
No financial records, no actual auth/SQL/provider, all non-GET and external requests blocked."""
from pathlib import Path
import asyncio,json,hashlib,mimetypes,sys,os,tempfile
from urllib.parse import urlparse,parse_qs
from datetime import date,timedelta
from playwright.async_api import async_playwright
REPO=Path(__file__).resolve().parents[2];SRC=REPO/'src/Kafe2.Web/wwwroot'
WWW=Path(os.environ.get('KAFE2_PUBLISHED_WWWROOT',str(SRC))).resolve();HTML=Path(os.environ['KAFE2_MANAGER_HTML']).resolve()
ROOT=Path(os.environ.get('KAFE2_BROWSER_ARTIFACTS') or tempfile.mkdtemp(prefix='kafe2-manager-reports-'));(ROOT/'screens').mkdir(parents=True,exist_ok=True)
ORIGIN='https://reports-fixture.invalid';API='/ui13/organization/manager/'
DIMS=[(390,844),(1366,768)]
A='01234567-89ab-4cde-8123-456789abcdef';B='11234567-89ab-4cde-8123-456789abcdef'
NAME_A='کافه‌ی آزمایشی ساحل';NAME_B='رستوران آزمایشی بندر'
ISSUE='2026-12-22T08:00:00+00:00';EXP='2026-12-24T11:00:00+00:00'
SESSION={'sessions':[{'isCurrent':True,'issuedUtc':ISSUE,'expiresUtc':EXP}],'lastSuccessfulLoginUtc':ISSUE}
rows=[{'id':A,'name':NAME_A,'bookingRecords':12,'previousBookingRecords':9,'arrived':4,'cancelled':2,'noShow':1,'held':1,'confirmed':2,'expired':1,'transferred':1},{'id':B,'name':NAME_B,'bookingRecords':6,'previousBookingRecords':8,'arrived':1,'cancelled':1,'noShow':0,'held':0,'confirmed':3,'expired':1,'transferred':0}]
assets={}
def period(q):
 f=date.fromisoformat(q['from'][0]);t=date.fromisoformat(q['through'][0]);assert 0<=(t-f).days<31
 end=f-timedelta(days=1);start=end-(t-f)
 return f,t,start,end
async def run(browser,width,height,theme,scope):
 ctx=await browser.new_context(viewport={'width':width,'height':height},color_scheme=theme,service_workers='block')
 page=await ctx.new_page();checks=[];errors=[];external=[];unknown=[];calls=[];focus=[];layout=[];shots=[]
 page.on('pageerror',lambda e: errors.append(str(e)))
 await page.add_init_script("try{localStorage.setItem('kafe2-color-mode',"+json.dumps(theme)+");}catch{}")
 async def route(r):
  u=urlparse(r.request.url);path=u.path;calls.append([r.request.method,path,u.query])
  if u.netloc!='reports-fixture.invalid':external.append(u.netloc);return await r.abort()
  if r.request.method!='GET':unknown.append('WRITE '+path);return await r.abort()
  if path=='/admin/login':return await r.fulfill(status=200,content_type='text/html; charset=utf-8',body=HTML.read_bytes())
  if path=='/ui13/appearance/manager':return await r.fulfill(status=503,body='')
  if path.startswith(API):
   name=path[len(API):];q=parse_qs(u.query)
   if name=='sessions':return await r.fulfill(json=SESSION)
   if name=='alternate-roles':return await r.fulfill(json=[])
   if name=='reports/access':return await r.fulfill(status=204,body='')
   if name=='reports/layout':
    keys=['growth','activity','marketers'] if scope=='full' else ['growth']
    return await r.fulfill(json={'version':1,'items':[{'key':k,'hidden':False,'compact':k=='activity'} for k in keys]},headers={'ETag':'"fixture-layout-v1"'})
   if name in ['reports/finance','regions','gateway-configuration','marketer-assignments','admission/offers/access','admission/access','ratings/branches','no-show-refunds/access','invoice-disputes/access','commission-tiers','map-readiness/access','offer-floor']:return await r.fulfill(status=403,body='')
   if name=='reports':
    assert 'format' not in q
    if scope=='growth-only':return await r.fulfill(status=403,body='')
    f,t,pf,pt=period(q);b=q.get('branchId',[''])[0];selected=[x for x in rows if not b or x['id']==b];assert selected
    events=[{'branchName':NAME_A,'action':'offerApproved','recordedUtc':f.isoformat()+'T12:15:00Z'},{'branchName':NAME_A,'action':'branchRegistered','recordedUtc':f.isoformat()+'T10:00:00Z'},{'branchName':NAME_B,'action':'branchApproved','recordedUtc':f.isoformat()+'T09:00:00Z'}]
    if b:events=[x for x in events if x['branchName']==selected[0]['name']]
    return await r.fulfill(json={'from':f.isoformat(),'through':t.isoformat(),'timeZone':'Asia/Tehran','previousFrom':pf.isoformat(),'previousThrough':pt.isoformat(),'branches':selected,'truncated':False,'recentActivity':{'items':events,'truncated':False},'marketerComparison':{'introducedDateBasis':'branchRegistration','assignmentBasis':'currentBranchGrant','items':[{'ordinal':1,'introduced':1,'assigned':1}]+([{'ordinal':2,'introduced':0,'assigned':1}] if not b else []),'truncated':False},'profitStatus':'notCalculated'})
   if name=='reports/customer-growth':
    assert 'branchId' not in q and 'format' not in q
    f,t,pf,pt=period(q);daily=[] if scope=='growth-only' else [{'date':f.isoformat(),'recorded':3}]+([{'date':t.isoformat(),'recorded':2}] if t!=f else [])
    return await r.fulfill(json={'from':f.isoformat(),'through':t.isoformat(),'timeZone':'Asia/Tehran','coverage':'recordedEventsOnly','recordedTotal':sum(x['recorded'] for x in daily) if daily else None,'daily':daily,'previous':{'from':pf.isoformat(),'through':pt.isoformat(),'recordedTotal':4}})
  asset=WWW/path.lstrip('/')
  if asset.is_file() and asset.resolve().is_relative_to(WWW.resolve()):
   body=asset.read_bytes();other=SRC/path.lstrip('/')
   assert other.is_file() and body==other.read_bytes(),path
   assets[path]=hashlib.sha256(body).hexdigest()
   return await r.fulfill(content_type=mimetypes.guess_type(str(asset))[0] or 'application/octet-stream',body=body)
  unknown.append(path+'?'+u.query);return await r.fulfill(status=403,body='')
 await ctx.route('**/*',route)
 def check(n,v):
  checks.append({'name':n,'passed':bool(v)})
  if not v:raise AssertionError(f'{width}x{height} {theme} {scope}: {n}')
 async def geometry(label):
  g=await page.evaluate("""() => {
   const shown=e=>e.getClientRects().length&&getComputedStyle(e).visibility!=='hidden'&&e.closest('[hidden]')===null;
   const controls=[...document.querySelectorAll('#manager-report-panel button,#manager-report-panel input,#manager-report-panel select,#manager-report-panel summary,#manager-report-panel a')].filter(shown).map(e=>{const r=e.getBoundingClientRect();return {id:e.id||e.tagName,w:r.width,h:r.height,left:r.left,right:r.right,enabled:!e.disabled};});
   return {dir:document.documentElement.dir,theme:document.documentElement.dataset.theme,bodyWidth:document.documentElement.clientWidth,scrollWidth:document.documentElement.scrollWidth,fonts:[...document.fonts].map(x=>({family:x.family,status:x.status})),controls,widgets:[...document.querySelectorAll('#manager-report-widgets>section')].filter(shown).map(e=>({id:e.id,w:e.getBoundingClientRect().width,compact:e.classList.contains('layout-compact')}))};
  }""")
  check(label+' RTL and theme',g['dir']=='rtl' and g['theme']==theme)
  check(label+' no horizontal overflow',g['scrollWidth']<=g['bodyWidth']+1)
  check(label+' visible controls fit width',len(g['controls'])>0 and all(x['w']>0 and x['h']>0 and x['left']>=-1 and x['right']<=width+1 for x in g['controls']))
  check(label+' Vazirmatn loaded',any('Vazirmatn' in f['family'] and f['status']=='loaded' for f in g['fonts']))
  layout.append({'label':label,**g})
 async def screenshot(label):
  p=ROOT/'screens'/f'{width}x{height}-{theme}-{scope}-{label}.png'
  await page.screenshot(path=str(p),full_page=True,animations='disabled')
  shots.append({'file':p.relative_to(ROOT).as_posix(),'sha256':hashlib.sha256(p.read_bytes()).hexdigest(),'bytes':p.stat().st_size})
 async def click_control(key,action):
  locator=page.locator(f'[data-layout-key="{key}"][data-layout-action="{action}"]')
  await locator.click()
  a=await page.evaluate("()=>({key:document.activeElement.dataset.layoutKey,action:document.activeElement.dataset.layoutAction,w:document.activeElement.getBoundingClientRect().width,h:document.activeElement.getBoundingClientRect().height})")
  focus.append(a)
  check('layout local action focus retained '+key+'/'+action,a['key']==key and a['w']>0 and a['h']>0)
 try:
  await page.goto(ORIGIN+'/admin/login',wait_until='domcontentloaded')
  await page.locator('#portal-account').wait_for(state='visible')
  await page.locator('#manager-report-open').wait_for(state='visible')
  await page.evaluate('document.fonts.ready')
  await page.wait_for_function("(theme)=>document.documentElement.dataset.theme===theme",arg=theme)
  await page.locator('#manager-report-open').click()
  check('report title focus',await page.evaluate("document.activeElement.id")=='manager-report-title')
  await page.locator('#manager-report-from').fill('1405/09/20')
  await page.locator('#manager-report-through').fill('1405/09/22')
  await page.locator('#manager-report-from').focus()
  await page.keyboard.press('Tab')
  a=await page.evaluate("()=>({id:document.activeElement.id,visible:document.activeElement.matches(':focus-visible')})")
  focus.append(a);check('real Tab between Persian date inputs',a['id']=='manager-report-through' and a['visible'])
  await page.locator('#manager-report-apply').click()
  await page.locator('#manager-report-growth').wait_for(state='visible')
  await page.wait_for_function("!document.getElementById('manager-report-apply').disabled")
  check('growth proper current and prior coverage', 'دورهٔ قبل' in await page.locator('#manager-report-growth-status').inner_text())
  check('global growth export href safe same-origin existing path',await page.locator('#manager-report-growth-xlsx').get_attribute('href') is not None and 'format=xlsx' in await page.locator('#manager-report-growth-xlsx').get_attribute('href'))
  check('finance explicitly denied and no cost/profit data',not await page.locator('#manager-report-finance').is_visible())
  if scope=='full':
   check('exact 2 branch rows and comparison bars',await page.locator('#manager-report-rows>li').count()==2 and await page.locator('.manager-branch-meter').count()==2)
   check('branch counts and history comparison',NAME_A in await page.locator('#manager-report-rows').inner_text() and 'رکورد رزرو: ۱۲' in await page.locator('#manager-report-rows').inner_text() and '۹ رزرو' in await page.locator('#manager-report-rows').inner_text())
   check('three exact operational activity rows',await page.locator('#manager-report-activity-rows>li').count()==3 and 'تأیید پیشنهاد تخفیف' in await page.locator('#manager-report-activity-rows').inner_text())
   check('anonymous marketer comparison two ranks',await page.locator('#manager-report-marketers-rows>li').count()==2 and 'بازاریاب ۱' in await page.locator('#manager-report-marketers-rows').inner_text())
   check('two sparse growth days total5',await page.locator('#manager-report-growth-rows>li').count()==2 and '۵ حساب' in await page.locator('#manager-report-growth-status').inner_text())
   check('branch XLSX/print authorized links rendered',await page.locator('#manager-report-xlsx').is_visible() and await page.locator('#manager-report-print').is_visible())
  else:
   check('growth-only branch report refused (no invented count)',await page.locator('#manager-report-rows>li').count()==0 and 'در دسترس نیست' in await page.locator('#manager-report-status').inner_text())
   check('empty current growth explicitly unknown with observed prior',await page.locator('#manager-report-growth-rows>li').count()==0 and 'رویداد ثبت حساب در دست نیست' in await page.locator('#manager-report-growth-status').inner_text() and '۴ حساب' in await page.locator('#manager-report-growth-status').inner_text())
   check('no branch exports or activity/marketer data',not await page.locator('#manager-report-xlsx').is_visible() and not await page.locator('#manager-report-activity').is_visible() and not await page.locator('#manager-report-marketers').is_visible())
  await page.locator('#manager-report-layout summary').click()
  await page.locator('#manager-report-layout-options li').first.wait_for(state='visible')
  await page.wait_for_function("!document.getElementById('manager-report-layout-save').disabled")
  expected=['growth','activity','marketers'] if scope=='full' else ['growth']
  keys=await page.locator('#manager-report-layout-options [data-layout-action="hide"]').evaluate_all("els=>els.map(e=>e.dataset.layoutKey)")
  check('layout exactly visible authorized keys in stored order',keys==expected)
  await geometry('initial reports and layout');await screenshot('initial')
  if scope=='full':
   check('stored activity compact preference present',await page.locator('#manager-report-activity').evaluate("e=>e.classList.contains('layout-compact')"))
   await click_control('marketers','up')
   check('local reordering updates widget order',await page.locator('#manager-report-layout-options [data-layout-action="hide"]').evaluate_all("els=>els.map(e=>e.dataset.layoutKey)")==['growth','marketers','activity'])
  await click_control('growth','hide');check('local hide only growth',not await page.locator('#manager-report-growth').is_visible())
  await click_control('growth','hide');check('local restore growth',await page.locator('#manager-report-growth').is_visible())
  await click_control('growth','size');check('local compact growth selected',await page.locator('#manager-report-growth').evaluate("e=>e.classList.contains('layout-compact')"))
  await geometry('local-only layout controls');await screenshot('local-layout')
  if scope=='full':
   await page.locator('.manager-branch-drilldown').first.click()
   await page.wait_for_function("document.querySelector('#manager-report-rows').children.length===1 && !document.getElementById('manager-report-apply').disabled")
   check('selected branch drilldown exact and no other row',await page.locator('#manager-report-branch').input_value()==A and NAME_A in await page.locator('#manager-report-rows').inner_text() and NAME_B not in await page.locator('#manager-report-rows').inner_text())
   check('global growth hidden in selected branch view',not await page.locator('#manager-report-growth').is_visible() and not await page.locator('#manager-report-growth-xlsx').is_visible())
   check('activity scoped selected branch only',await page.locator('#manager-report-activity-rows>li').count()==2 and NAME_B not in await page.locator('#manager-report-activity-rows').inner_text())
   await geometry('branch drilldown');await screenshot('branch')
  check('zero external unexpected requests or JS errors',not external and not unknown and not errors)
  check('no write/export request',all(x[0]=='GET' and 'format=' not in x[2] for x in calls))
  return {'width':width,'height':height,'theme':theme,'scope':scope,'checks':checks,'focus':focus,'layout':layout,'calls':calls,'shots':shots,'external':external,'unknown':unknown,'pageErrors':errors}
 except Exception:
  print('FAIL state',width,height,theme,scope,'errors',errors,'unknown',unknown,'external',external,'calls',calls,'focus',focus,flush=True)
  await page.screenshot(path=str(ROOT/'screens'/f'FAIL-{width}-{theme}-{scope}.png'),full_page=True)
  raise
 finally:await ctx.close()
async def main():
 results=[]
 async with async_playwright() as pw:
  b=await pw.webkit.launch(headless=True)
  print('Actual Playwright WebKit version',b.version,flush=True)
  for width,height in DIMS:
   for theme in ['light','dark']:
    for scope in ['full','growth-only']:
     row=await run(b,width,height,theme,scope);results.append(row)
     (ROOT/'results.json').write_text(json.dumps(results,ensure_ascii=False,indent=2))
     (ROOT/'assets.json').write_text(json.dumps(assets,indent=2))
     print('PASS',width,height,theme,scope,len(row['checks']),flush=True)
     if '--smoke' in sys.argv and len(results)==2:await b.close();return
  await b.close()
 print('TOTAL',len(results),'groups',sum(len(x['checks']) for x in results),'checks',flush=True)
asyncio.run(main())
