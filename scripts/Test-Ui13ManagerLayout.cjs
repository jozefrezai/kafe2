// Invoke only from a disposable synthetic HTTPS fixture. Pass two separately
// authenticated Playwright pages on /admin/login with branch-only report grants.
const assert=require("node:assert/strict");
async function call(page,method="GET",tag,body){
    const url=new URL(page.url());
    assert.equal(url.protocol,"https:");
    assert.ok(["localhost","127.0.0.1"].includes(url.hostname));
    assert.equal(url.pathname,"/admin/login");
    return page.evaluate(async ({method,tag,body})=>{
        const headers={};
        if(tag)headers["If-Match"]=tag;
        if(body)headers["Content-Type"]="application/json";
        const r=await fetch("/ui13/organization/manager/reports/layout",{
            method,headers,cache:"no-store",body:JSON.stringify(body)
        });
        return {code:r.status,tag:r.headers.get("etag"),data:r.status===200?await r.json():null};
    },{method,tag,body});
}
exports.oldInstall=async page=>{
    assert.equal((await call(page)).code,503);
    assert.equal((await call(page,"DELETE",'"old"')).code,503);
};
exports.twoManagers=async (a,b)=>{
    assert.notEqual(a.context(),b.context());
    const first=await call(a),second=await call(b);
    assert.equal(first.code,200);
    assert.equal(second.code,200);
    assert.deepEqual(first.data.items.map(x=>x.key),["activity","marketers"]);
    assert.deepEqual(second.data,first.data);
    const changed=structuredClone(first.data);
    changed.items.reverse();
    changed.items[0].compact=true;
    changed.items[1].hidden=true;
    assert.equal((await call(b,"PUT",first.tag,changed)).code,412);
    assert.equal((await call(a,"PUT",first.tag,{...changed,userId:"other"})).code,400);
    for(const key of [null,"unknown",""]){
        const invalid=structuredClone(changed);
        invalid.items[0].key=key;
        assert.equal((await call(a,"PUT",first.tag,invalid)).code,400);
    }
    const denied=structuredClone(changed);
    denied.items[0].key="finance";
    assert.equal((await call(a,"PUT",first.tag,denied)).code,403);
    const race=await Promise.all([1,2].map(()=>call(a,"PUT",first.tag,changed)));
    assert.deepEqual(race.map(r=>r.code).sort(),[204,412]);
    const saved=await call(a);
    assert.deepEqual(saved.data,changed);
    assert.deepEqual((await call(b)).data,second.data);
    assert.equal((await call(b,"PUT",second.tag,changed)).code,204);
    assert.equal((await call(a,"DELETE",saved.tag)).code,204);
    assert.equal((await call(a,"PUT",saved.tag,changed)).code,412);
    assert.equal((await call(a,"PUT",first.tag,changed)).code,412);
    assert.deepEqual((await call(a)).data,first.data);
    assert.deepEqual((await call(b)).data,changed);
};
exports.legacyRow=async page=>{
    const old=await call(page);
    assert.equal(old.code,409);
    assert.equal((await call(page,"DELETE",'"old"')).code,409);
};

// Run with the same synthetic account before downgrade and after re-upgrade.
exports.snapshot=async page=>{
    const saved=await call(page);
    assert.equal(saved.code,200);
    return saved.data;
};
exports.rolledBack=async page=>{
    assert.equal((await call(page)).code,404);
    assert.equal(await page.locator("#manager-report-layout-save").count(),0);
    assert.equal(await page.evaluate(async ()=>(await fetch("/ui13/organization/manager/reports/access")).status),204);
};
exports.reUpgraded=async (page,before)=>assert.deepEqual(await exports.snapshot(page),before);
