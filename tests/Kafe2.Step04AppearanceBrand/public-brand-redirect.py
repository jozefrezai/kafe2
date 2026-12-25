"""Actual loopback HTTPS transport, synthetic public brand only; no auth/SQL."""
import asyncio,ssl,subprocess,tempfile,os,sys,json
from pathlib import Path
from aiohttp import web
from playwright.async_api import async_playwright
ROOT=Path(__file__).resolve().parents[2];WWW=ROOT/'src/Kafe2.Web/wwwroot';D=Path(os.environ.get('KAFE2_BROWSER_ARTIFACTS') or tempfile.mkdtemp(prefix='kafe2-brand-http-'));D.mkdir(parents=True,exist_ok=True)
ROWS=json.loads(Path(os.environ['KAFE2_APPEARANCE_VIEW_JSON']).read_text())
ROLES=['manager','marketer','owner','customer']
async def run(browser,sslctx,role,engine):
 values=[z for z in ROWS if z['surface']==role];assert len(values)==10
 seen={'appearance':0,'redirect-target':0};errors=[];external=[]
 async def handler(req):
  path=req.path
  if path=='/':return web.Response(content_type='text/html',text=f'<!doctype html><html dir="rtl"><head></head><body data-role="{role}"><div class="role-signin"><section class="role-story"><img src="/cafe-icon.svg" alt=""><h2>عنوان نمونه</h2></section></div><script type="module" src="/ui13-brand.js"></script></body></html>')
  if path=='/ui13/appearance/'+role:
   seen['appearance']+=1
   if seen['appearance']==1:return web.json_response(values[0])
   raise web.HTTPFound(location='/redirect-target')
  if path=='/redirect-target':seen[path[1:]]+=1;return web.json_response(values[1])
  f=(WWW/path.lstrip('/')).resolve()
  if f.is_relative_to(WWW.resolve()) and f.is_file():return web.FileResponse(f)
  return web.Response(status=404)
 app=web.Application();app.router.add_route('*','/{tail:.*}',handler);runner=web.AppRunner(app,access_log=None);await runner.setup();site=web.TCPSite(runner,'127.0.0.1',0,ssl_context=sslctx);await site.start();port=site._server.sockets[0].getsockname()[1];origin=f'https://127.0.0.1:{port}'
 ctx=await browser.new_context(ignore_https_errors=True,service_workers='block');p=await ctx.new_page();p.on('pageerror',lambda e:errors.append(str(e)))
 async def route(req):
  if req.request.url.startswith(origin+'/'):await req.continue_()
  else:external.append(req.request.url.split(':',1)[0]);await req.abort()
 await ctx.route('**/*',route)
 try:
  await p.goto(origin);await p.wait_for_function("document.documentElement.dataset.brandPalette!==undefined");before=await p.evaluate("()=>[document.documentElement.getAttribute('style'),document.documentElement.dataset.brandPalette,document.querySelector('.role-story h2').textContent,document.getElementById('ui13-role-favicon').getAttribute('href')]");await p.evaluate("async r=>(await import('/ui13-brand.js')).applyBrand(r)",role);after=await p.evaluate("()=>[document.documentElement.getAttribute('style'),document.documentElement.dataset.brandPalette,document.querySelector('.role-story h2').textContent,document.getElementById('ui13-role-favicon').getAttribute('href')]");expected_rejection=engine=='webkit' and len(errors)==1 and f'127.0.0.1:{port}/ui13/appearance/{role}' in errors[0] and errors[0].endswith('due to access control checks.')
  assert before==after and seen=={'appearance':2,'redirect-target':0} and not external,(seen,external)
  assert not errors or expected_rejection,errors
  return dict(role=role,checks=3,seen=seen,external=external,expected_webkit_network_error=bool(expected_rejection),unexpected_errors=[])
 finally:await ctx.close();await runner.cleanup()
async def main():
 engine=sys.argv[1] if len(sys.argv)>1 else 'webkit';assert engine in ('webkit','chromium');rows=[]
 with tempfile.TemporaryDirectory(dir=D) as tmp:
  cert=Path(tmp)/'cert.pem';key=Path(tmp)/'key.pem';subprocess.run(['openssl','req','-x509','-newkey','rsa:2048','-nodes','-days','1','-subj','/CN=localhost','-addext','subjectAltName=IP:127.0.0.1','-keyout',str(key),'-out',str(cert)],check=True,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL);sslctx=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER);sslctx.load_cert_chain(cert,key)
  async with async_playwright() as pw:
   if engine=='webkit':b=await pw.webkit.launch(headless=True)
   else:
    path=os.environ.get('KAFE2_CHROMIUM_PATH');b=await pw.chromium.launch(headless=True,**({'executable_path':path} if path else {}))
   print('actual engine',engine,b.version,flush=True)
   for r in ROLES:rows.append(await run(b,sslctx,r,engine));print(r,'3 PASS actual HTTP redirect not followed',flush=True)
   await b.close()
 (D/f'{engine}-redirect-results.json').write_text(json.dumps(rows,ensure_ascii=False,indent=2));print('PASS',sum(x['checks'] for x in rows),'controls')
asyncio.run(main())
