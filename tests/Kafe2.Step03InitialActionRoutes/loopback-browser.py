import asyncio,ssl,subprocess,base64,json,mimetypes,tempfile,os
from pathlib import Path
from aiohttp import web
from playwright.async_api import async_playwright
ROOT=Path(__file__).resolve().parents[2]; WWW=ROOT/'src/Kafe2.Web/wwwroot'; HTML=Path(os.environ['KAFE2_INITIAL_HTML_DIR']).resolve(); D=Path(os.environ.get('KAFE2_BROWSER_ARTIFACTS') or tempfile.mkdtemp(prefix='kafe2-action-'));D.mkdir(parents=True,exist_ok=True)
PAGE={'manager':'admin-login','marketer':'marketer-login','owner':'owner-login'}; PATH={r:'/'+p.replace('-login','/login') for r,p in PAGE.items()}; PREFIX={'manager':'o1.m.','marketer':'o1.k.','owner':'o1.o.'};STAMP={'A':'2026-12-22T08:00:00+00:00','B':'2026-12-23T09:00:00+00:00'}
def bearer(r,a):return PREFIX[r]+a*64
def proof(r,a,x):return base64.urlsafe_b64encode(f'synthetic-only:{r}:{a}:{x}'.encode()).decode().rstrip('=')
def dto(r,a,others):return {'sessions':[{'isCurrent':True,'issuedUtc':STAMP[a],'expiresUtc':'2026-12-24T11:00:00+00:00'}]+([{'isCurrent':False,'issuedUtc':'2026-12-21T07:00:00+00:00','expiresUtc':'2026-12-24T10:00:00+00:00'}] if others else []),'lastSuccessfulLoginUtc':STAMP[a],'actionEvidence':{'signout':proof(r,a,'signout'),'revokeOthers':proof(r,a,'revoke-others')}}
async def exercise(browser,sslctx,r,action):
 cookie='__Host-kafe2-ui13-'+r;api='/ui13/organization/'+r;state={a:{'active':True,'others':True} for a in ('A','B')};actions=[];mutations=[];calls=[];errors=[];blocked=[];checks=[]
 async def handler(req):
  p=req.path
  if p==PATH[r]:return web.Response(body=(HTML/(PAGE[r]+'.html')).read_bytes(),content_type='text/html',charset='utf-8')
  if p=='/ui13/appearance/'+r:return web.Response(status=503)
  if p.startswith(api+'/'):
   name=p[len(api)+1:];calls.append(name);token=req.cookies.get(cookie);account=next((x for x in ('A','B') if token==bearer(r,x)),None)
   if name=='sessions':return web.json_response(dto(r,account,state[account]['others'])) if account and state[account]['active'] else web.Response(status=401)
   if name=='alternate-roles':return web.json_response([v for k,v in PATH.items() if k!=r])
   if name=='branches' and r=='owner':return web.json_response([])
   if name in ('signout','revoke-others'):
    data=await req.json();observed=next((x for x in ('A','B') if data=={'actionEvidence':proof(r,x,name)}),None);matched=account is not None and observed==account and state[account]['active'];actions.append((name,account,observed,matched))
    if not matched:return web.Response(status=409)
    mutations.append((name,account));
    if name=='signout':
     state[account]['active']=False;res=web.Response(status=204);res.set_cookie(cookie,'',path='/',max_age=0,secure=True,httponly=True,samesite='Strict');return res
    changed=int(state[account]['others']);state[account]['others']=False;return web.json_response({'revoked':changed})
   blocked.append(name);return web.Response(status=503)
  f=(WWW/p.lstrip('/')).resolve()
  if f.is_relative_to(WWW.resolve()) and f.is_file():return web.FileResponse(f)
  blocked.append(p);return web.Response(status=404)
 app=web.Application();app.router.add_route('*','/{tail:.*}',handler);runner=web.AppRunner(app,access_log=None);await runner.setup();site=web.TCPSite(runner,'127.0.0.1',0,ssl_context=sslctx);await site.start();port=site._server.sockets[0].getsockname()[1];origin=f'https://127.0.0.1:{port}'
 ctx=await browser.new_context(viewport={'width':390,'height':844},ignore_https_errors=True,service_workers='block');await ctx.add_init_script("Object.defineProperty(document,'hidden',{get:()=>false});")
 async def route(req):
  if req.request.url.startswith(origin+'/'):await req.continue_()
  else:blocked.append('external');await req.abort()
 await ctx.route('**/*',route);a=await ctx.new_page();a.on('pageerror',lambda e:errors.append(str(e)))
 def ck(cond,label):assert cond,label;checks.append(label)
 async def set_cookie(x):await ctx.add_cookies([{'name':cookie,'value':bearer(r,x),'url':origin,'secure':True,'httpOnly':True,'sameSite':'Strict'}])
 async def jar():
  x=next((x for x in await ctx.cookies(origin) if x['name']==cookie),None);return next((i for i in ('A','B') if x and x['value']==bearer(r,i)),None)
 try:
  await set_cookie('A');await a.goto(origin+PATH[r]);await a.locator('#portal-account').wait_for(state='visible',timeout=8000);ck(await a.locator('#portal-last-login').get_attribute('datetime')==STAMP['A'] and await jar()=='A','actual HTTPS Cookie A yields A pane')
  b=await ctx.new_page();b.on('pageerror',lambda e:errors.append(str(e)));await set_cookie('B');await b.goto(origin+PATH[r]);await b.locator('#portal-account').wait_for(state='visible',timeout=8000);ck(await b.locator('#portal-last-login').get_attribute('datetime')==STAMP['B'] and await jar()=='B','actual HTTPS Cookie B yields B pane')
  ck(await a.locator('#portal-last-login').get_attribute('datetime')==STAMP['A'],'old A view');await a.locator('#portal-logout' if action=='signout' else '#portal-revoke').click();await a.wait_for_timeout(300)
  ck(actions==[(action,'B','A',False)],'actual wire cookie B and stale A proof rejected');ck(await jar()=='B','B cookie retained');ck(not mutations and all(v['active'] and v['others'] for v in state.values()),'no server fixture mutation');ck(await a.locator('#portal-session-retry').is_visible(),'explicit refresh only');await a.locator('#portal-session-retry').click();await a.locator('#portal-account').wait_for(state='visible');ck(await a.locator('#portal-last-login').get_attribute('datetime')==STAMP['B'],'refresh shows B');await a.locator('#portal-logout' if action=='signout' else '#portal-revoke').click();await a.wait_for_timeout(300);ck(mutations==[(action,'B')],'matching B action only');ck(state['A']=={'active':True,'others':True},'A unchanged');ck(not errors and not blocked,(errors,blocked));return dict(role=r,action=action,checks=checks,cookieWire=True,errors=errors,blocked=blocked)
 finally:await ctx.close();await runner.cleanup()
async def main():
 rows=[]
 with tempfile.TemporaryDirectory(dir=D) as tmp:
  cert=Path(tmp)/'cert.pem';key=Path(tmp)/'key.pem';subprocess.run(['openssl','req','-x509','-newkey','rsa:2048','-nodes','-days','1','-subj','/CN=localhost','-addext','subjectAltName=IP:127.0.0.1','-keyout',str(key),'-out',str(cert)],check=True,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL);sslctx=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER);sslctx.load_cert_chain(cert,key)
  async with async_playwright() as pw:
   b=await pw.webkit.launch(headless=True);print('actual WebKit',b.version,flush=True)
   for r in PAGE:
    for a in ('signout','revoke-others'):
     row=await exercise(b,sslctx,r,a);rows.append(row);print(r,a,len(row['checks']),'PASS',flush=True)
   await b.close()
 (D/'actual-loopback-results.json').write_text(json.dumps(rows,ensure_ascii=False,indent=2));print('PASS',len(rows),'groups',sum(len(r['checks']) for r in rows),'controls')
asyncio.run(main())
