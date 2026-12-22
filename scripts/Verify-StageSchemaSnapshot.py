#!/usr/bin/env python3
"""Compare a separately collected read-only SQL catalog snapshot with pinned expectations.
Never connects to SQL. The snapshot is not trusted proof of target identity; independent
stage preflight is required. V3 inventory checks names/active objects only, not type semantics.
"""
import argparse, copy, hashlib, json, re, sys
from pathlib import Path
MODEL_HASH='b69e8f650aa0365820c3fe305801e988283b815de624730ab07a2e7f365ebeca'
V12_HASH='724e2aacc9279e3d1da35a534b817f81f5fdc1e07d082a1b14af6210f9f2c424'
V3_HASH='595a510c229e75398bb9003a880feae061fac94de142d3645d1e0a3670ece927'
class GateFailure(Exception): pass

def require(claim, msg):
    if not claim: raise GateFailure(msg)

def load_pinned(path,h):
    b=Path(path).read_bytes();require(hashlib.sha256(b).hexdigest()==h,'Wrong immutable contract digest');return json.loads(b)

def named(items,key=lambda o:o['name']):
    result={}
    for o in items:
        k=key(o);require(k not in result,'Duplicate metadata object');result[k]=o
    return result

def ident(o):return o['schema']+'.'+o['name']

def vals(items,key='name'):return [o[key] for o in items]

def normalize(t):
    t=re.sub(r'\s+','',t.lower()).replace('numeric(','decimal(')
    return {'datetime2(7)':'datetime2','datetimeoffset(7)':'datetimeoffset','time(7)':'time','timestamp':'rowversion'}.get(t,t)

def delete_action(t):
    value=t.replace('_','').lower()
    # SQL Server generates NO ACTION for EF Restrict.
    return 'noaction' if value=='restrict' else value

def active(o):return o.get('disabled') is False

def trusted(o):return active(o) and o.get('untrusted') is False

def v3_constraint(t,n):
    if n not in named(t['constraints']):return False
    prefix=n.split('_',1)[0]
    if prefix=='CK':return n in named(t['checks']) and trusted(named(t['checks'])[n])
    if prefix=='FK':return n in named(t['foreignKeys']) and trusted(named(t['foreignKeys'])[n])
    if prefix in ('PK','UQ'):
        ix=named(t['indexes']).get(n);return ix is not None and active(ix) and ix['unique'] is True and (prefix!='PK' or ix['primary'] is True)
    return False # Unreviewed constraint type must not pass.

def compare(model,v3,v12,snapshot,catalog):
    require(re.fullmatch(r'db[0-9]+',catalog) and catalog!='db88244' and snapshot.get('catalog')==catalog,'Unverified or forbidden stage catalog')
    tables=named(snapshot['tables'],ident);views=named(snapshot['views'],ident);triggers=named(snapshot['triggers'],ident)
    count={'efTables':0,'efColumns':0,'efIndexes':0,'efForeignKeys':0,'efChecks':0,'v3Tables':0,'v3Columns':0,'v3Constraints':0,'v3Indexes':0,'v3Views':0,'v3Triggers':0,'v12DdlTables':0,'v12DdlColumns':0,'v12DdlViews':0,'v12DdlTriggers':0}
    for ctx in model['ContextContracts']:
        for exp in ctx['Tables']:
            if exp['ExcludedFromMigrations']:continue # Owner context provides the shared table definition, separately checked.
            k=exp['Schema']+'.'+exp['Name'];require(k in tables,f'Missing EF table {k}');t=tables[k];count['efTables']+=1
            cols=named(t['columns'])
            for x in exp['Columns']:
                c=cols.get(x['Name']);require(c is not None and normalize(c['type'])==normalize(x['StoreType']) and c['nullable'] is x['Nullable'],f'Wrong EF column {k}.{x["Name"]}');count['efColumns']+=1
            ix=named(t['indexes']);pks=[v for v in ix.values() if v['primary'] is True]
            require(len(pks)==1 and active(pks[0]) and pks[0]['unique'] is True and vals(pks[0]['columns'])==exp['PrimaryKey'],f'Wrong primary key {k}')
            for x in exp['Indexes']:
                v=ix.get(x['Name']);require(v is not None and active(v) and v['unique'] is x['Unique'] and vals(v['columns'])==x['Columns'],f'Wrong index {k}.{x["Name"]}');count['efIndexes']+=1
            fk=named(t['foreignKeys']);ck=named(t['checks'])
            for x in exp['ForeignKeys']:
                v=fk.get(x['Name']);require(v is not None and trusted(v) and vals(v['columns'])==x['Columns'] and vals(v['columns'],'principalName')==x['PrincipalColumns'] and v['principalSchema']==x['PrincipalSchema'] and v['principalTable']==x['PrincipalTable'] and delete_action(v['deleteAction'])==delete_action(x['DeleteAction']),f'Wrong FK {k}.{x["Name"]}');count['efForeignKeys']+=1
            for name in exp['Checks']:
                require(name in ck and trusted(ck[name]),f'Missing/disabled/untrusted check {k}.{name}');count['efChecks']+=1
    # All 131 V1/V2 DDL tables, including 38 absent from EF model.
    for key,names in v12['Tables'].items():
        require(key in tables,f'Missing V1/V2 DDL table {key}');count['v12DdlTables']+=1
        cols=named(tables[key]['columns'])
        for name in names:require(name in cols,f'Missing V1/V2 DDL column {key}.{name}');count['v12DdlColumns']+=1
    for x in v12['Views']:require(x in views,f'Missing V1/V2 view {x}');count['v12DdlViews']+=1
    for x in v12['Triggers']:require(x in triggers and active(triggers[x]),f'Missing/disabled V1/V2 trigger {x}');count['v12DdlTriggers']+=1
    for x in v3['Tables']:
        k=x['Name'];require(k in tables,f'Missing V3 table {k}');t=tables[k];count['v3Tables']+=1
        cols=named(t['columns']); cons=named(t['constraints']); checks=named(t['checks']); fks=named(t['foreignKeys'])
        for n in x['Columns']:
            require(n in cols,f'Missing V3 column {k}.{n}');count['v3Columns']+=1
        for n in x['NamedConstraints']:
            require(v3_constraint(t,n),f'Missing/disabled/untrusted V3 constraint {k}.{n}');count['v3Constraints']+=1
    for x in v3['AlterColumns']:
        require(x['Name'] in named(tables[x['Table']]['columns']),f'Missing V3 altered column {x["Table"]}.{x["Name"]}');count['v3Columns']+=1
    for x in v3['AlterConstraints']:
        t=tables[x['Table']];n=x['Name'];ck=named(t['checks']);fk=named(t['foreignKeys']);require(v3_constraint(t,n),f'Missing V3 altered constraint {n}');count['v3Constraints']+=1
    for x in v3['Indexes']:
        v=named(tables[x['Table']]['indexes']).get(x['Name']);require(v is not None and active(v) and v['unique'] is x['Unique'],f'Wrong V3 index {x["Name"]}');count['v3Indexes']+=1
    for x in v3['Views']:require(x in views,f'Missing V3 view {x}');count['v3Views']+=1
    for x in v3['Triggers']:require(x in triggers and active(triggers[x]),f'Missing/disabled V3 trigger {x}');count['v3Triggers']+=1
    return count

def fixture(model,v3,v12):
    tables={}
    def table(k):
        if k not in tables:
            s,n=k.split('.',1);tables[k]=dict(schema=s,name=n,columns=[],indexes=[],foreignKeys=[],checks=[],constraints=[])
        return tables[k]
    def add(items,value):
        if value['name'] not in {x['name'] for x in items}:items.append(value)
    for ctx in model['ContextContracts']:
        for e in ctx['Tables']:
            if e['ExcludedFromMigrations']:continue
            t=table(e['Schema']+'.'+e['Name'])
            for x in e['Columns']:add(t['columns'],dict(name=x['Name'],type=x['StoreType'],nullable=x['Nullable']))
            add(t['indexes'],dict(name='fixture_pk',unique=True,primary=True,disabled=False,columns=[dict(name=n) for n in e['PrimaryKey']]))
            for x in e['Indexes']:add(t['indexes'],dict(name=x['Name'],unique=x['Unique'],primary=False,disabled=False,columns=[dict(name=n) for n in x['Columns']]))
            for x in e['ForeignKeys']:add(t['foreignKeys'],dict(name=x['Name'],disabled=False,untrusted=False,principalSchema=x['PrincipalSchema'],principalTable=x['PrincipalTable'],deleteAction={'Restrict':'NO_ACTION','NoAction':'NO_ACTION','Cascade':'CASCADE','SetNull':'SET_NULL','SetDefault':'SET_DEFAULT'}[x['DeleteAction']],columns=[dict(name=n,principalName=p) for n,p in zip(x['Columns'],x['PrincipalColumns'])]))
            for n in e['Checks']:add(t['checks'],dict(name=n,disabled=False,untrusted=False))
    def add_v3_constraint(t,n):
        add(t['constraints'],dict(name=n));prefix=n.split('_',1)[0]
        if prefix=='CK':add(t['checks'],dict(name=n,disabled=False,untrusted=False))
        elif prefix=='FK':add(t['foreignKeys'],dict(name=n,disabled=False,untrusted=False))
        elif prefix in ('PK','UQ'):add(t['indexes'],dict(name=n,unique=True,primary=prefix=='PK',disabled=False,columns=[]))
    for e in v3['Tables']:
        t=table(e['Name']);[add(t['columns'],dict(name=n,type='fixture-only',nullable=True)) for n in e['Columns']];[add_v3_constraint(t,n) for n in e['NamedConstraints']]
    for x in v3['AlterColumns']:add(table(x['Table'])['columns'],dict(name=x['Name'],type='fixture-only',nullable=True))
    for x in v3['AlterConstraints']:add_v3_constraint(table(x['Table']),x['Name'])
    for x in v3['Indexes']:add(table(x['Table'])['indexes'],dict(name=x['Name'],unique=x['Unique'],primary=False,disabled=False,columns=[]))
    for k,names in v12['Tables'].items():
        for n in names:add(table(k)['columns'],dict(name=n,type='fixture-only',nullable=True))
    def obj(k):s,n=k.split('.',1);return dict(schema=s,name=n)
    return dict(catalog='db99999999',tables=list(tables.values()),views=[obj(x) for x in v3['Views']+v12['Views']],triggers=[dict(**obj(x),disabled=False) for x in v3['Triggers']+v12['Triggers']])

def verify_ef_ddl(m,v12):
    owned={t['Schema']+'.'+t['Name']:{c['Name'] for c in t['Columns']} for ctx in m['ContextContracts'] for t in ctx['Tables'] if not t['ExcludedFromMigrations']}
    ddl=v12['Tables'];require(all(k in ddl and set(ddl[k])==c for k,c in owned.items()),'Reviewed EF model vs V1/V2 DDL name mismatch')
    return len(set(ddl)-set(owned))

def self_test(m,v,v12):
    require(verify_ef_ddl(m,v12)==38,'Expected reviewed SQL-only table count')
    f=fixture(m,v,v12);c=compare(m,v,v12,f,f['catalog']);print(json.dumps(c,ensure_ascii=False));
    def tbl(x,k):return next(t for t in x['tables'] if ident(t)==k)
    k=m['ContextContracts'][0]['Tables'][0];key=k['Schema']+'.'+k['Name'];v3key=v['Tables'][-1]['Name']
    withfk=next(ident(t) for t in f['tables'] if t['foreignKeys']);withck=next(ident(t) for t in f['tables'] if t['checks']);withix=next(ident(t) for t in f['tables'] if any(not x['primary'] for x in t['indexes']) and t['columns'][0]['type']!='fixture-only');
    efkeys={t['Schema']+'.'+t['Name'] for c in m['ContextContracts'] for t in c['Tables'] if not t['ExcludedFromMigrations']};rawkey=next(k for k in v12['Tables'] if k not in efkeys)
    mutations=[lambda x:x.update(catalog='db88244'),lambda x:x['tables'].pop(0),lambda x:x['tables'].append(copy.deepcopy(x['tables'][0])),lambda x:tbl(x,key)['columns'].pop(0),lambda x:tbl(x,key)['columns'][0].update(type='wrong'),lambda x:tbl(x,key)['columns'][0].update(nullable=not tbl(x,key)['columns'][0]['nullable']),lambda x:tbl(x,key)['indexes'][0].update(disabled=True),lambda x:next(y for y in tbl(x,withix)['indexes'] if not y['primary']).update(unique=None),lambda x:tbl(x,withfk)['foreignKeys'][0].update(untrusted=True),lambda x:tbl(x,withfk)['foreignKeys'][0].update(principalTable='wrong'),lambda x:tbl(x,withfk)['foreignKeys'][0].update(deleteAction='WRONG_ACTION'),lambda x:tbl(x,withck)['checks'][0].update(disabled=True),lambda x:tbl(x,v3key)['columns'].pop(0),lambda x:tbl(x,v['AlterColumns'][0]['Table'])['columns'].remove(next(y for y in tbl(x,v['AlterColumns'][0]['Table'])['columns'] if y['name']==v['AlterColumns'][0]['Name'])),lambda x:tbl(x,v['AlterConstraints'][0]['Table'])['constraints'].pop(),lambda x:next(y for y in tbl(x,v['AlterConstraints'][0]['Table'])['checks'] if y['name']==v['AlterConstraints'][0]['Name']).update(untrusted=True),lambda x:x['views'].pop(),lambda x:x['triggers'][0].update(disabled=True),lambda x:x['tables'].remove(tbl(x,rawkey)),lambda x:tbl(x,rawkey)['columns'].pop(),lambda x:x['views'].pop(),lambda x:x['triggers'][-1].update(disabled=True)]
    for change in mutations:
        test=copy.deepcopy(f);change(test)
        try:compare(m,v,v12,test,f['catalog'])
        except GateFailure:pass
        else:raise AssertionError('Fault was accepted')
    print(f'PASS {1+len(mutations)}/{1+len(mutations)} synthetic snapshot controls; NOT SQL')

def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('model');p.add_argument('v3');p.add_argument('v12');g=p.add_mutually_exclusive_group(required=True);g.add_argument('--self-test',action='store_true');g.add_argument('--verify-snapshot');p.add_argument('--expected-catalog');a=p.parse_args()
    try:
        m=load_pinned(a.model,MODEL_HASH);v=load_pinned(a.v3,V3_HASH);v12=load_pinned(a.v12,V12_HASH)
        verify_ef_ddl(m,v12)
        if a.self_test:self_test(m,v,v12);return 0
        require(a.expected_catalog is not None,'Explicit verified staging catalog required')
        b=Path(a.verify_snapshot).read_bytes();require(len(b)<=16*1024*1024,'Snapshot exceeds size boundary');n=json.loads(b);print(json.dumps(compare(m,v,v12,n,a.expected_catalog)));print('Offline metadata comparison only, not runtime SQL acceptance.');return 0
    except (GateFailure,ValueError,TypeError,KeyError,AttributeError,OSError) as e: print('FAIL schema snapshot gate: '+str(e),file=sys.stderr);return 2
if __name__=='__main__':raise SystemExit(main())
