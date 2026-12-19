"use strict";
const fs=require("node:fs"),crypto=require("node:crypto"),assert=require("node:assert/strict");
const doc=JSON.parse(fs.readFileSync("docs/openapi.json","utf8"));
const all=[];
function stable(o){if(!o||typeof o!=="object")return o;if(Array.isArray(o))return o.map(stable);return Object.fromEntries(Object.keys(o).sort().map(k=>[k,stable(o[k])]));}
function resolve(ref){assert.ok(ref.startsWith("#/"),"external reference needs review");return ref.slice(2).split("/").reduce((o,k)=>o?.[k],doc);}
function closure(v,found){if(!v||typeof v!=="object")return; if(v.$ref&&!Object.hasOwn(found,v.$ref)){const x=resolve(v.$ref);assert.ok(x,"broken "+v.$ref);found[v.$ref]=x;closure(x,found);}for(const x of Object.values(v))closure(x,found);}
const tags=new Set();
const publicReadBody=new Set(["POST /search/purchase-guidance"]);
for(const [p,methods] of Object.entries(doc.paths))for(const [m,o] of Object.entries(methods)){
    assert.ok(["Implemented","Planned"].includes(o["x-kafe2-status"])); assert.ok(o.operationId&&o.responses&&o.security);
    assert.ok(o["x-kafe2-scope"]);assert.ok(Array.isArray(o.tags)&&o.tags.length===1);
    tags.add(o.tags[0]);
    const deps={};closure(o,deps);all.push({key:m.toUpperCase()+" "+p,op:o,deps});
    for(const found of p.matchAll(/\{([^}]+)\}/g))assert.ok(o.parameters?.some(f=>f.in==="path"&&f.name===found[1]&&f.required));
    if(o["x-kafe2-status"]==="Implemented"){
        assert.equal(o["x-kafe2-environment"],"local-sandbox-only");
        assert.ok(m==="get"||publicReadBody.has(m.toUpperCase()+" "+p),"implemented mutation requires separate review");
        assert.equal(o["x-kafe2-scope"],"public");assert.deepEqual(o.security,[]);
    }
    if(!["public","pre-auth"].includes(o["x-kafe2-scope"]))assert.deepEqual(o.security,[{centralBearer:[]}]);
}
assert.equal(doc.openapi,"3.1.0");assert.equal(doc.servers[0].url,"/api/v1");assert.equal(tags.size,21);
assert.equal(new Set(all.map(({op})=>op.operationId)).size,all.length);
const fingerprint={};
for(const {key,op,deps} of all.filter(x=>x.op["x-kafe2-status"]==="Implemented")){
    const {operationId,parameters,requestBody,responses,security}=op;
    const refs=Object.fromEntries(Object.entries(deps).map(([k,v])=>[k,v]));
    const relevant={operationId,parameters,requestBody,responses,security,scope:op["x-kafe2-scope"],refs};
    fingerprint[key]=crypto.createHash("sha256").update(JSON.stringify(stable(relevant))).digest("hex");
}
const baseline="docs/api-v1-baseline.json";
if(process.argv.includes("--initialize")){
    fs.writeFileSync(baseline,JSON.stringify(fingerprint,null,2)+"\n",{flag:"wx"});
}else{
    const previous=JSON.parse(fs.readFileSync(baseline,"utf8"));
    for(const [key,hash] of Object.entries(previous))assert.equal(fingerprint[key],hash,"v1 contract changed; review compatibility and add a version for breaking changes: "+key);
    const added=Object.keys(fingerprint).filter(key=>!Object.hasOwn(previous,key));
    if(process.argv.includes("--record-verified-additions")){
        const reviewed=new Set(["POST /search/purchase-guidance","GET /branches/{branchId}/rating"]);
        assert.ok(added.length>0&&added.every(key=>reviewed.has(key)),"only these verified additive contracts can be recorded");
        fs.writeFileSync(baseline,JSON.stringify({...previous,...Object.fromEntries(added.map(key=>[key,fingerprint[key]]))},null,2)+"\n");
    }else assert.deepEqual(added,[],"record and validate every newly implemented contract");
}
console.log("PASS API specs:",all.length,"operations,",Object.keys(fingerprint).length,"implemented,",tags.size,"capabilities.");
