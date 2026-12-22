#!/usr/bin/env python3
"""Package an already-built, reviewed web release for dedicated staging only.
This command does NOT upload, configure a database, or approve publication.
"""
import argparse,hashlib,json,pathlib,re,zipfile

def main():
    p=argparse.ArgumentParser();p.add_argument('--publish-root',required=True);p.add_argument('--source-sha',required=True);p.add_argument('--web-sha256',required=True);p.add_argument('--output',required=True);a=p.parse_args()
    root=pathlib.Path(a.publish_root).resolve();out=pathlib.Path(a.output).resolve()
    if not re.fullmatch(r'[a-f0-9]{40}',a.source_sha) or not re.fullmatch(r'[a-f0-9]{64}',a.web_sha256):raise ValueError('Require independently verified exact Git and Web SHA hashes.')
    if out.exists() or not out.name.endswith('-NOT-DEPLOY.zip') or not out.parent.is_dir():raise ValueError('Require a fresh explicitly marked NOT-DEPLOY ZIP output.')
    if not root.is_dir() or not (root/'web.config').is_file() or not (root/'Kafe2.Web.dll').is_file() or not (root/'wwwroot/ui13-organization.html').is_file():raise ValueError('Expected framework-dependent web publish root.')
    if (root/'Kafe2.AnonymousPreview').exists() or (root/'Kafe2.IsolatedStaging').exists() or (root/'Kafe2.Web').exists() or (root/'Kafe2.Web.exe').exists():raise ValueError('Expected unmarked framework-dependent publish only.')
    if hashlib.file_digest((root/'Kafe2.Web.dll').open('rb'),'sha256').hexdigest()!=a.web_sha256:raise ValueError('Web assembly does not match independently tested binary.')
    if (root/'wwwroot/kafe2-build.txt').exists():raise ValueError('Expected unmarked build identifier.')
    files=[]
    for f in root.rglob('*'):
        if f.is_symlink():raise ValueError('Unexpected symbolic link.')
        if not f.is_file():continue
        rel=f.relative_to(root).as_posix()
        if rel=='appsettings.Development.json':continue
        if re.search(r'(\.development\.json$|\.publishsettings$|\.pubxml(?:\.user)?$|\.env(?:\.|$)|\.(?:bak|pfx|pem|key|mdf|ldf)$)',f.name,re.I):raise ValueError('Unexpected sensitive file type.')
        if f.name.lower().startswith('appsettings') and f.suffix.lower()=='.json':
            value=json.loads(f.read_text(encoding='utf-8-sig'))
            if set(value)-{'Logging','AllowedHosts'}:raise ValueError('Unexpected app configuration; use secure staging per-site settings, not ZIP contents.')
        files.append(f)
    created=False
    try:
        with out.open('xb') as archive:
            created=True
            with zipfile.ZipFile(archive,'w',zipfile.ZIP_DEFLATED,compresslevel=5) as z:
                for f in sorted(files):z.write(f,f.relative_to(root))
                z.writestr('Kafe2.IsolatedStaging','isolated-staging-v1')
                z.writestr('wwwroot/kafe2-build.txt',a.source_sha)
        with zipfile.ZipFile(out,'r') as z:
            if z.testzip() is not None or z.read('Kafe2.IsolatedStaging')!=b'isolated-staging-v1' or z.read('wwwroot/kafe2-build.txt').decode()!=a.source_sha:raise ValueError('Archive verification failed.')
        print(json.dumps({'files':len(files)+2,'bytes':out.stat().st_size,'sha256':hashlib.file_digest(out.open('rb'),'sha256').hexdigest(),'source_sha':a.source_sha,'web_sha256':a.web_sha256,'status':'STAGING PACKAGE ONLY; NOT DEPLOYED'}))
    except BaseException:
        if created:out.unlink(missing_ok=True)
        raise

if __name__=='__main__':main()
