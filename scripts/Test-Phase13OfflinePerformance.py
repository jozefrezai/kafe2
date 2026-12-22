#!/usr/bin/env python3
"""Loopback-only HTTPS smoke/load test of a clean published KAFE2 package.
Never points at a real site, never supplies database/integration settings.
"""
import argparse, concurrent.futures, json, os, pathlib, socket, ssl, statistics, subprocess, tempfile, time, urllib.error, urllib.request

def main():
    p=argparse.ArgumentParser();p.add_argument('--publish-root',required=True);p.add_argument('--dotnet',required=True);a=p.parse_args()
    if not __debug__:raise RuntimeError('Assertions must remain enabled for fixture guards and checks.')
    root=pathlib.Path(a.publish_root).resolve();dotnet=pathlib.Path(a.dotnet).resolve()
    assert root.is_dir() and (root/'Kafe2.Web.dll').is_file() and (root/'web.config').is_file() and dotnet.is_file()
    assert not (root/'Kafe2.AnonymousPreview').exists()
    assert not any(k.upper().startswith(('KAFE2_','CONNECTIONSTRINGS__','CONNECTIONSTRINGS:','NORMALPORTAL__','NORMALPORTAL:','ASPNETCORE_','DOTNET_CONNECTIONSTRINGS','DOTNET_NORMALPORTAL')) for k in os.environ),'Use clean application environment.'
    for file in root.glob('appsettings*.json'):
        data=json.loads(file.read_text(encoding='utf-8-sig'))
        def denied(obj):
            if not isinstance(obj,dict):return False
            return any(k.casefold().replace(':','').replace('__','').startswith(('connectionstrings','normalportal')) or denied(v) for k,v in obj.items())
        assert not denied(data),'No database/portal settings permitted in test package.'
    # Use an independently chosen loopback port and a new self-signed certificate.
    with socket.socket() as sock:
        sock.bind(('127.0.0.1',0));port=sock.getsockname()[1]
    base=f'https://127.0.0.1:{port}'
    with tempfile.TemporaryDirectory(prefix='kafe2-local-https-') as tmp:
        t=pathlib.Path(tmp);cert=t/'cert.pem';key=t/'key.pem'
        subprocess.run(['openssl','req','-x509','-newkey','rsa:2048','-nodes','-days','1','-subj','/CN=localhost','-addext','subjectAltName=DNS:localhost,IP:127.0.0.1','-keyout',str(key),'-out',str(cert)],check=True,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
        context=ssl.create_default_context(cafile=str(cert));env={**os.environ,'ASPNETCORE_ENVIRONMENT':'Production','ASPNETCORE_URLS':base,'ASPNETCORE_Kestrel__Certificates__Default__Path':str(cert),'ASPNETCORE_Kestrel__Certificates__Default__KeyPath':str(key),'DOTNET_GENERATE_ASPNET_CERTIFICATE':'false','DOTNET_CLI_TELEMETRY_OPTOUT':'1'}
        paths=[('/',200),('/enter',200),('/admin/login',200),('/login',200),('/api/discovery',200),('/ui13/organization/signin',503)]
        def request(item):
            route,expected=item;post=route.endswith('/signin');q=urllib.request.Request(base+route,data=b'{}' if post else None,headers={'Origin':base,'Content-Type':'application/json'} if post else {})
            start=time.perf_counter()
            try:r=urllib.request.urlopen(q,context=context,timeout=10)
            except urllib.error.HTTPError as ex:r=ex
            with r:
                status=r.status;body=r.read();elapsed=(time.perf_counter()-start)*1000
                assert status==expected,(route,status,expected)
                assert 'Set-Cookie' not in r.headers,(route,'unexpected cookie')
                if route in ['/','/enter','/admin/login','/login'] or post:assert 'no-store' in r.headers.get('Cache-Control',''),(route,'unexpected cache policy')
                if route=='/api/discovery':assert json.loads(body)=={'preview':False,'offers':[]}
                if post:assert json.loads(body)['status']==503
                return route,elapsed
        with (t/'server.log').open('wb') as log:
            server=subprocess.Popen([str(dotnet),'Kafe2.Web.dll'],cwd=root,env=env,stdout=log,stderr=log)
            try:
                for _ in range(40):
                    if server.poll() is not None:raise RuntimeError('Local server exited')
                    try:request(paths[0]);break
                    except (OSError,urllib.error.URLError):time.sleep(.2)
                else:raise RuntimeError('Local startup timeout')
                for route in paths:request(route)
                start=time.perf_counter()
                with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:results=list(pool.map(request,paths*40))
                elapsed=time.perf_counter()-start;latency=sorted(ms for _,ms in results)
                print(json.dumps({'requests':len(results),'concurrency':8,'errors':0,'wall_s':round(elapsed,3),'median_ms':round(statistics.median(latency),2),'p95_ms':round(latency[int(.95*(len(latency)-1))],2),'max_ms':round(max(latency),2),'scope':'local HTTPS; empty SQL-disabled app only'},ensure_ascii=False))
            finally:
                server.terminate()
                try:server.wait(timeout=5)
                except subprocess.TimeoutExpired:server.kill();server.wait()

if __name__=='__main__':main()
