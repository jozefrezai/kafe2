"use strict";
const vm = require("node:vm"), fs = require("node:fs"), assert = require("node:assert/strict");
let activations=0;
const hits = [], handlers = {}, offline = { status: 200, text: "Offline; no confirmation" };
const origin = "http://127.0.0.1:5191";
vm.runInNewContext(fs.readFileSync("src/Kafe2.Web/wwwroot/sw.js","utf8"),{
    URL, self:{location:{origin},skipWaiting:async()=>{activations++;},addEventListener:(name, fn)=>handlers[name]=fn},
    caches:{open:async()=>({addAll:async paths=>hits.push(...paths)}),match:async path=>path==="/offline.html"?offline:undefined},
    fetch:async()=>{throw new TypeError("disconnected");}, Response:{error:()=>({status:0})}
});
async function run(){
    let installation; handlers.install({waitUntil:x=>installation=x}); await installation;
    assert.deepEqual(hits,["/offline.html","/discovery.css?v=theme","/theme.js?v=1","/discovery.js?v=shared-theme","/street-map.js","/fonts/Vazirmatn.woff2","/manifest.webmanifest","/cafe-icon.svg","/cafe-192.png","/cafe-512.png","/app-install.js","/form-feedback.js"]);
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