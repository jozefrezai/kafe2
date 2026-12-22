#!/usr/bin/env python3
"""Read-only deployment receipt for the exact isolated KAFE2 package.

No network unless --verify-closed is chosen explicitly; always fixed staging
host with verified HTTPS, no redirects, no secrets, cookies or POSTs. Stop on
first failed contract. This is not SQL, authentication or release acceptance.
"""
from dataclasses import dataclass
from html.parser import HTMLParser
import argparse
import http.client
import json
import ssl
import sys

HOST = 'kafe2-test.runasp.net'
BUILD = 'e717fc700c1bdae359f9d70bb18aa445389a5886'
MAX_BODY = 2 * 1024 * 1024
ROLES = ('/admin/login','/marketer/login','/owner/login','/login')
PRIVATE_TEMPLATES = ('/ui13-enter.html','/ui13-organization.html','/ui13-customer.html','/Kafe2.IsolatedStaging')

class GateFailure(Exception):
    pass

@dataclass(frozen=True)
class Response:
    status: int
    headers: tuple[tuple[str,str], ...]
    body: bytes

    def values(self, name):
        return [v for k,v in self.headers if k.casefold()==name.casefold()]

class FormShape(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.inputs=[];self.buttons=[];self.scripts=0;self.ready=[];self.forms=[]
    def handle_starttag(self,tag,attrs):
        d=dict(attrs)
        if 'data-ready' in d: self.ready.append(d['data-ready'])
        if tag=='input': self.inputs.append(d)
        if tag=='button': self.buttons.append(d)
        if tag=='script': self.scripts+=1
        if tag=='form': self.forms.append(d)
    handle_startendtag=handle_starttag

def require(claim, message):
    if not claim: raise GateFailure(message)

def same_headers(path, r, status):
    require(r.status==status,f'{path}: expected HTTP {status}, got {r.status}')
    require(not r.values('Set-Cookie'), f'{path}: unexpected cookie')
    require(not r.values('Location'), f'{path}: unexpected redirect location')
    require(len(r.body)<=MAX_BODY, f'{path}: response exceeds bounded body')

def text_body(path,r):
    try: return r.body.decode('utf-8-sig',errors='strict')
    except UnicodeError: raise GateFailure(f'{path}: invalid UTF-8') from None

def browser_headers(path, r):
    require(r.values('X-Content-Type-Options')==['nosniff'], f'{path}: missing nosniff')
    require(r.values('Referrer-Policy')==['no-referrer'],f'{path}: unexpected referrer policy')
    csp=r.values('Content-Security-Policy')
    require(len(csp)==1 and all(x in csp[0] for x in ("default-src 'self'", "base-uri 'none'", "frame-ancestors 'none'", "form-action 'self'")),f'{path}: invalid base CSP')

def html_shape(path,r):
    require(any('text/html' in v for v in r.values('Content-Type')), f'{path}: not HTML')
    html=FormShape();html.feed(text_body(path,r));html.close();return html

def verify_closed(fetch):
    evidence=[]
    def one(path, expected, validate):
        r=fetch(path);same_headers(path,r,expected);validate(path,r);evidence.append(path)
    def marker(path,r):
        require(text_body(path,r).strip()==BUILD, f'{path}: build mismatch')
    # No other requests are allowed until marker matches exactly.
    one('/kafe2-build.txt',200,marker)
    one('/',200,lambda p,r: (browser_headers(p,r),html_shape(p,r)))
    def entry(p,r):
        browser_headers(p,r);h=html_shape(p,r)
        require(h.ready==['false'],f'{p}: entry did not remain closed')
    one('/enter',200,entry)
    def role(p,r):
        browser_headers(p,r);h=html_shape(p,r)
        require(h.scripts==0 and len(h.forms)==1 and h.inputs and h.buttons, f'{p}: disabled login form absent or script active')
        require(all('disabled' in x for x in h.inputs+h.buttons),f'{p}: enabled login control')
        field='customer-mobile' if p=='/login' else 'portal-password'
        require(any(x.get('id')==field for x in h.inputs),f'{p}: expected role-specific field absent')
    for p in ROLES: one(p,200,role)
    def json_value(p,r,expected):
        require(any('application/json' in v for v in r.values('Content-Type')),f'{p}: wrong content type')
        try: d=json.loads(text_body(p,r))
        except (ValueError,TypeError): raise GateFailure(f'{p}: invalid JSON') from None
        require(d==expected,f'{p}: not a closed synthetic response')
    one('/api/discovery/map-provider',200,lambda p,r:json_value(p,r,{'enabled':False}))
    one('/api/discovery',200,lambda p,r:json_value(p,r,{'preview':False,'offers':[]}))
    for p in PRIVATE_TEMPLATES: one(p,404,lambda p,r:None)
    return evidence

def fetch_public(path):
    # HTTPConnection does not follow redirects or use ambient proxy env, and
    # the standard context requires a trusted chain and hostname. No options
    # to substitute origin/host, accept self-signed certs or send credentials.
    context=ssl.create_default_context()
    conn=http.client.HTTPSConnection(HOST,443,timeout=12,context=context)
    try:
        conn.request('GET',path,headers={'Accept-Encoding':'identity','Cache-Control':'no-cache','User-Agent':'Kafe2-Staging-Deployment-Receipt/1'})
        r=conn.getresponse();body=r.read(MAX_BODY+1)
        return Response(r.status,tuple(r.getheaders()),body)
    finally: conn.close()

def fake_response(path):
    common=(('X-Content-Type-Options','nosniff'),('Referrer-Policy','no-referrer'),('Content-Security-Policy',"default-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'"),('Content-Type','text/html; charset=utf-8'))
    if path=='/kafe2-build.txt':return Response(200,(),(BUILD+'\n').encode())
    if path in PRIVATE_TEMPLATES:return Response(404,(),b'')
    if path=='/api/discovery/map-provider': return Response(200,(('Content-Type','application/json'),),b'{"enabled":false}')
    if path=='/api/discovery': return Response(200,(('Content-Type','application/json'),),b'{"preview":false,"offers":[]}')
    if path=='/enter':return Response(200,common,b'<main data-ready="false"></main>')
    if path in ROLES:
        field='customer-mobile' if path=='/login' else 'portal-password'
        return Response(200,common,f'<form><input id="{field}" disabled><button disabled>x</button></form>'.encode())
    return Response(200,common,b'<html></html>')

def self_test():
    assert len(verify_closed(fake_response))==13
    failures=[
        ('/kafe2-build.txt',lambda r:Response(404,r.headers,b'')),
        ('/kafe2-build.txt',lambda r:Response(200,r.headers,b'other')),
        ('/kafe2-build.txt',lambda r:Response(302,(('Location','https://kafe2.runasp.net/'),),b'')),
        ('/kafe2-build.txt',lambda r:Response(200,(('Set-Cookie','discarded'),),r.body)),
        ('/kafe2-build.txt',lambda r:Response(200,r.headers,b'x'*(MAX_BODY+1))),
        ('/',lambda r:Response(200,tuple(x for x in r.headers if x[0]!='Content-Security-Policy'),r.body)),
        ('/enter',lambda r:Response(200,r.headers,b'<div data-ready="true"></div>')),
        ('/admin/login',lambda r:Response(200,r.headers,r.body+b'<script src="x"></script>')),
        ('/owner/login',lambda r:Response(200,r.headers,r.body.replace(b' disabled',b'',1))),
        ('/marketer/login',lambda r:Response(200,r.headers,r.body.replace(b'portal-password',b'wrong-field'))),
        ('/login',lambda r:Response(200,r.headers+(('Set-Cookie','discarded'),),r.body)),
        ('/api/discovery/map-provider',lambda r:Response(200,r.headers,b'{"enabled":true}')),
        ('/api/discovery',lambda r:Response(200,r.headers,b'{"preview":false,"offers":[1]}')),
        ('/ui13-enter.html',lambda r:Response(200,r.headers,b'exposed')),
        ('/Kafe2.IsolatedStaging',lambda r:Response(200,r.headers,b'exposed')),
    ]
    for path,mutate in failures:
        requests=[]
        def fetch(p):
            requests.append(p);r=fake_response(p);return mutate(r) if p==path else r
        try: verify_closed(fetch)
        except GateFailure: assert requests[-1]==path
        else: raise AssertionError(f'not rejected: {path}')
    print(f'PASS {1+len(failures)}/{1+len(failures)} offline receipt controls; no network')

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    modes=parser.add_mutually_exclusive_group(required=True)
    modes.add_argument('--self-test',action='store_true');modes.add_argument('--verify-closed',action='store_true')
    args=parser.parse_args()
    if args.self_test: self_test();return 0
    try: e=verify_closed(fetch_public)
    except GateFailure as e: print(f'FAIL closed staging shell: {e}',file=sys.stderr);return 2
    except (OSError,http.client.HTTPException,ssl.SSLError) as e:
        print(f'FAIL HTTPS transport: {type(e).__name__}',file=sys.stderr);return 3
    print(json.dumps({'build':BUILD,'host':HOST,'checks_passed':len(e),'paths':e,'sql_executed':False,'auth_executed':False},ensure_ascii=False))
    return 0

if __name__=='__main__': raise SystemExit(main())
