"""Permanent local public role brand receipt validation. No real auth/SQL/network."""
import asyncio,json,os,sys,tempfile
from collections import deque
from copy import deepcopy
from pathlib import Path
from urllib.parse import urlparse
from playwright.async_api import async_playwright
ROOT=Path(__file__).resolve().parents[2]; WWW=ROOT/'src/Kafe2.Web/wwwroot'; D=Path(os.environ.get('KAFE2_BROWSER_ARTIFACTS') or tempfile.mkdtemp(prefix='kafe2-brand-'));D.mkdir(parents=True,exist_ok=True)
ORIGIN='https://brand-fixture.invalid';ROLES=['manager','marketer','owner','customer'];COLORS=['background','surface','text','muted','primary','onPrimary','focus']
VIEW_JSON=os.environ.get('KAFE2_APPEARANCE_VIEW_JSON');CANONICAL=json.loads(Path(VIEW_JSON).read_text()) if VIEW_JSON else []
def palette(id,light,dark):return {'id':id,'light':{k:light for k in COLORS},'dark':{k:dark for k in COLORS}}
def receipt(role,id='ocean',story='standard',mark='standard',art='none',icon='standard',rev=1):
 return dict(surface=role,palette=palette(id,'#075985' if id=='ocean' else '#6B21A8' if id=='plum' else '#065F46','#7DD3FC' if id=='ocean' else '#D8B4FE' if id=='plum' else '#6EE7B7'),accent={'light':{'color':'#AABBCC','onColor':'#111111'},'dark':{'color':'#CCDDEE','onColor':'#222222'}},primaryPreset='base',accentPreset='base',menuPreset='base',cardPreset='base',chartPreset='base',menu={'light':{'color':'#075985','onColor':'#FFFFFF'},'dark':{'color':'#7DD3FC','onColor':'#0F172A'}},card={'light':{'color':'#FFFFFF','onColor':'#0F172A'},'dark':{'color':'#14293C','onColor':'#F8FAFC'}},chart={'light':{'color':'#075985','onColor':'#FFFFFF'},'dark':{'color':'#7DD3FC','onColor':'#0F172A'}},revision=rev,readability='standard',geometry='standard',fontFamily='vazir',textSize='standard',effects='none',storyPreset=story,markPreset=mark,artPreset=art,tabIconPreset=icon)
async def run(browser,role,engine):
 c=await browser.new_context(service_workers='block');p=await c.new_page();responses=deque([(200,receipt(role),None)]);errs=[];external=[];calls=[];checks=[];p.on('pageerror',lambda e:errs.append(str(e)))
 def ck(x,label):assert x,label;checks.append(label)
 async def route(r):
  u=urlparse(r.request.url);path=u.path
  if u.netloc!='brand-fixture.invalid':external.append(u.netloc);return await r.abort()
  if r.request.method!='GET':errs.append('unexpected method');return await r.abort()
  if path=='/':return await r.fulfill(content_type='text/html',body=f'''<!doctype html><html dir="rtl"><head></head><body data-role="{role}"><div class="role-signin"><section class="role-story"><img src="/cafe-icon.svg" alt=""><h2>عنوان اصلی {role}</h2></section></div><script type="module" src="/ui13-brand.js"></script></body></html>''')
  if path.startswith('/ui13/appearance/'):
   calls.append(path.split('/')[-1]);assert responses,'unexpected GET';status,payload,gate=responses.popleft();
   if gate:gate[0].set();await gate[1].wait()
   if status==201:return await r.fulfill(status=201,json=payload)
   if status==302:return await r.fulfill(status=302,headers={'Location':'https://outside-fixture.invalid/appearance'},body='')
   if status==299:return await r.fulfill(status=200,content_type='text/plain',body=json.dumps(payload))
   if status==298:return await r.fulfill(status=200,content_type='application/json',body=' '*8193+json.dumps(payload))
   if status!=200:return await r.fulfill(status=status,body='unavailable')
   return await r.fulfill(json=payload)
  f=(WWW/path.lstrip('/')).resolve()
  if f.is_relative_to(WWW.resolve()) and f.is_file():return await r.fulfill(path=f)
  return await r.fulfill(status=404,body='not found')
 await p.route('**/*',route);await p.goto(ORIGIN);await p.wait_for_function("document.documentElement.dataset.brandPalette==='ocean'")
 async def snapshot():return await p.evaluate('''()=>{const r=document.documentElement,s=document.querySelector('.role-story');return {style:r.getAttribute('style'),palette:r.dataset.brandPalette,font:r.dataset.brandFont,readability:r.dataset.brandReadability,geometry:r.dataset.brandGeometry,size:r.dataset.brandTextSize,effects:r.dataset.brandEffects,headline:s.querySelector('h2').textContent,slogan:s.querySelector('.ui13-login-slogan')?.textContent??null,mark:s.querySelector('.ui13-login-monogram')?.textContent??'standard',art:s.querySelector('.ui13-login-art')?.dataset.art??null,icon:document.getElementById('ui13-role-favicon')?.getAttribute('href')}}''')
 async def apply(data,status=200):responses.append((status,data,None));await p.evaluate("async r=>(await import('/ui13-brand.js')).applyBrand(r)",role)
 initial=await snapshot();ck(initial['palette']=='ocean' and initial['mark']=='standard' and initial['icon']=='/cafe-icon.svg','initial complete default')
 changed=receipt(role,'plum','bushehr','monogram','coast','cup',2)
 for field,value in [('storyPreset','invalid'),('storyPreset',['welcome']),('markPreset','invalid'),('artPreset','invalid'),('tabIconPreset','invalid'),('tabIconPreset',['cup']),('fontFamily','invalid'),('accentPreset','external-url'),('primaryPreset','invalid'),('revision',-1),('accent',None),('surface',next(x for x in ROLES if x!=role))]:
  malformed=deepcopy(changed);malformed[field]=value;await apply(malformed);ck(await snapshot()==initial,'reject entire invalid '+field)
 missing=deepcopy(changed);del missing['storyPreset'];await apply(missing);ck(await snapshot()==initial,'missing identity preserves all')
 malformed=deepcopy(changed);malformed['palette']['light']['text']=['#111111'];await apply(malformed);ck(await snapshot()==initial,'reject coerced color array')
 await apply(None,503);ck(await snapshot()==initial,'failed fetch preserves all')
 for status,label in [(201,'non200'),(299,'wrong media'),(298,'oversize'),(302,'redirect')]:
  # WebKit Route.fulfill cannot simulate redirect status; the companion real
  # loopback HTTP transport fixture verifies redirect refusal for both engines.
  if status==302 and engine=='webkit':continue
  await apply(changed,status);ck(await snapshot()==initial,label+' preserves all')
 await apply(changed);prior=await snapshot();ck(prior['palette']=='plum' and prior['mark']=='ک' and prior['art']=='coast' and prior['icon']=='/ui13-login-icon-cup.svg' and prior['slogan'] is not None,'complete valid revision')
 bad=deepcopy(receipt(role,'emerald','welcome','standard','coffee','standard',3));bad['tabIconPreset']='unknown';await apply(bad);ck(await snapshot()==prior,'bad subsequent response leaves complete prior revision')
 # Out-of-order GET response cannot overwrite newer role appearance.
 gate=(asyncio.Event(),asyncio.Event());responses.append((200,receipt(role,'emerald','welcome','standard','coffee','standard',3),gate));t=asyncio.create_task(p.evaluate("async r=>(await import('/ui13-brand.js')).applyBrand(r)",role));await asyncio.wait_for(gate[0].wait(),5);await apply(receipt(role,'ocean','standard','standard','none','standard',4));latest=await snapshot();gate[1].set();await t;ck(await snapshot()==latest and latest['palette']=='ocean' and latest['art'] is None and latest['slogan'] is None and latest['mark']=='standard','out-of-order old response ignored; reset restored all')
 gate=(asyncio.Event(),asyncio.Event());responses.append((200,changed,gate));t=asyncio.create_task(p.evaluate("async r=>(await import('/ui13-brand.js')).applyBrand(r)",role));await asyncio.wait_for(gate[0].wait(),5);await p.evaluate("r=>document.body.dataset.role=r",next(x for x in ROLES if x!=role));gate[1].set();await t;ck(await snapshot()==latest,'role changed before response ignored');await p.evaluate('r=>document.body.dataset.role=r',role)
 if CANONICAL:
  rows=[x for x in CANONICAL if x['surface']==role];ck(len(rows)==10,'ten actual compiled server View DTOs per role')
  for n,row in enumerate(rows):
   await apply(row);actual=await snapshot()
   styles=await p.evaluate("""row=>{const s=document.documentElement.style,keys=['background','surface','text','muted','primary','onPrimary','focus'],k=x=>x.replace(/[A-Z]/g,c=>'-'+c.toLowerCase());return ['light','dark'].every(m=>keys.every(x=>s.getPropertyValue('--ui13-brand-'+m+'-'+k(x))===row.palette[m][x])&&s.getPropertyValue('--ui13-brand-'+m+'-accent')===row.accent[m].color&&s.getPropertyValue('--ui13-brand-'+m+'-on-accent')===row.accent[m].onColor)}""",row)
   ck(styles and actual['palette']==row['palette']['id'] and actual['font']==row['fontFamily'] and actual['size']==row['textSize'] and actual['readability']==row['readability'] and actual['geometry']==row['geometry'] and actual['effects']==row['effects'] and actual['art']==(None if row['artPreset']=='none' else row['artPreset']) and actual['mark']==('ک' if row['markPreset']=='monogram' else 'standard') and actual['icon']==('/ui13-login-icon-cup.svg' if row['tabIconPreset']=='cup' else '/cafe-icon.svg'),'actual compiled View accepted '+str(n))
 ck(not errs and not external and all(x==role for x in calls),'no errors/external/cross-role request');await c.close();return dict(role=role,checks=checks,calls=len(calls),errors=errs,external=external,redirect_mock_skipped=engine=="webkit")
async def main():
 engine=sys.argv[1] if len(sys.argv)>1 else 'webkit';assert engine in ('webkit','chromium');results=[]
 async with async_playwright() as pw:
  if engine=='webkit':b=await pw.webkit.launch(headless=True)
  else:
   bin=os.environ.get('KAFE2_CHROMIUM_PATH');b=await pw.chromium.launch(headless=True,**({'executable_path':bin} if bin else {}))
  print('actual engine',engine,b.version,flush=True)
  for role in ROLES:
   row=await run(b,role,engine);results.append(row);print(role,len(row['checks']),'PASS',flush=True)
  await b.close()
 (D/f'{engine}-public-brand-results.json').write_text(json.dumps(results,ensure_ascii=False,indent=2));print('PASS',sum(len(r['checks']) for r in results),'checks')
asyncio.run(main())
