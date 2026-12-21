"use strict";
const vm = require("node:vm"), fs = require("node:fs"), assert = require("node:assert/strict");
let activations=0, activeCache; const removedCaches=[];
const hits = [], handlers = {}, offline = { status: 200, text: "Offline; no confirmation" };
const origin = "http://127.0.0.1:5191";
vm.runInNewContext(fs.readFileSync("src/Kafe2.Web/wwwroot/sw.js","utf8"),{
    URL, self:{location:{origin},skipWaiting:async()=>{activations++;},addEventListener:(name, fn)=>handlers[name]=fn},
    caches:{open:async name=>{activeCache=name;return {addAll:async paths=>hits.push(...paths)};},keys:async()=>["kafe2-public-shell-v23",activeCache,"unrelated-test-cache"],delete:async key=>removedCaches.push(key),match:async path=>path==="/offline.html"?offline:undefined},
    fetch:async()=>{throw new TypeError("disconnected");}, Response:{error:()=>({status:0})}
});
async function run(){
    let installation; handlers.install({waitUntil:x=>installation=x}); await installation;
    assert.deepEqual(hits,["/offline.html","/typography.css?v=controls-1","/discovery.css?v=guide-1","/theme.js?v=1","/discovery.js?v=ui13-date-1","/street-map.js","/fonts/Vazirmatn.woff2","/manifest.webmanifest?v=blue-1","/cafe-icon.svg?v=blue-1","/cafe-192.png?v=blue-1","/cafe-512.png","/app-install.js","/form-feedback.js"]);
    assert.equal(activeCache,"kafe2-public-shell-v24");
    let activation; handlers.activate({waitUntil:x=>activation=x}); await activation;
    assert.deepEqual(removedCaches,["kafe2-public-shell-v23"]);
    const offlineHtml = fs.readFileSync("src/Kafe2.Web/wwwroot/offline.html","utf8");
    const dependencies = [...offlineHtml.matchAll(/<(?:link|script)\b[^>]+(?:href|src)="(\/[^"]+)"/g)].map(match=>match[1]);
    assert.ok(dependencies.some(dep=>dep.startsWith("/discovery.css?")), "Offline page must load the public stylesheet");
    assert.ok(dependencies.includes("/theme.js?v=1"), "Offline page must load the cached theme script");
    for (const dep of dependencies) assert.ok(hits.includes(dep), "Offline dependency missing from the public cache: "+dep);
    function request(path, method="GET", mode="cors"){
        let response; handlers.fetch({request:{url:new URL(path,origin),method,mode},respondWith:x=>response=x}); return response;
    }
    assert.equal(request("/api/discovery/preview/receipt","POST"),undefined);
    assert.equal(request("/api/discovery/preview/session"),undefined);
    assert.equal(request("/maps/bushehr-streets.json"),undefined);
    assert.equal(request("/api/discovery/branch/test"),undefined);
    assert.equal(request("https://example.com/discovery.js"),undefined);
    assert.equal(request("/discovery.css?unknown=1"),undefined);
    assert.equal(request("/private-receipt.pdf","GET","navigate"),undefined);
    assert.equal(request("/restaurant-finance/data?year=1403&month=3&format=xlsx"),undefined);
    assert.equal(request("/restaurant-finance/data?year=1403&month=3&format=print","GET","navigate"),undefined);
    assert.equal(request("/restaurant-finance","GET","navigate"),undefined);
    assert.equal(request("/restaurant-expenses/data"),undefined);
    assert.equal(request("/manager-models/usage"),undefined);
    assert.strictEqual(await request("/","GET","navigate"),offline);
    let waiting;
    function trigger(url,type){handlers.message({data:{type},source:{url},waitUntil:x=>waiting=x});}
    trigger("https://example.com/","ACTIVATE_PUBLIC_SHELL");
    trigger(origin+"/ops.html","ACTIVATE_PUBLIC_SHELL");
    trigger(origin+"/","unrecognized");
    assert.equal(activations,0);
    trigger(origin+"/","ACTIVATE_PUBLIC_SHELL");await waiting;
    assert.equal(activations,1);
    console.log("PASS: public-only cache, offline shell, private API exclusion, and approved version activation.");
}
run().catch(e=>{console.error(e);process.exitCode=1;});
