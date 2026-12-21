"use strict";
// Offline source-fragment checks only. No server, browser, accounts or writes.
const fs = require("node:fs");
const path = require("node:path");
const assert = require("node:assert/strict");
const vm = require("node:vm");
const read = file => fs.readFileSync(path.join(__dirname, "../src/Kafe2.Web/wwwroot", file), "utf8");
const origin = "https://navigation.invalid";
const tag = read("index.html").match(/<a\b[^>]*\bid="ops-link"[^>]*>/)?.[0];
assert.ok(tag && /\bhidden\b/.test(tag));
const href = tag.match(/href="([^"]+)"/)[1];
const visibility = read("discovery.js").match(/by\("ops-link"\)\.hidden\s*=\s*[^;]+;/)?.[0];
assert.ok(visibility);
for (const home of ["/", "/index.html"]) {
  const link = {hidden:true, href};
  for (const preview of [false,true,false]) {
    vm.runInNewContext(visibility, {by:id => id==="ops-link" && link, data:{preview}}, {timeout:500});
    assert.equal(link.hidden,!preview);
  }
  assert.equal(new URL(href,origin+home).href,origin+"/ops.html");
  assert.match(read("ops.html"), /id="role-title"/);
  console.log("PASS mock", home, "preview toggle and ops target");
}
const ops = read("ops.js");
const factory = ops.match(/function cafeOwnerLink\(\)\s*\{[^{}]*\}/)?.[0];
const condition = ops.match(/if\s*\(b\.ownerLoginReady\)manage\.append\([^;]+;/)?.[0];
assert.ok(factory && condition);
for (const ready of [false,true]) {
  const items = [];
  vm.runInNewContext(factory+"\n"+condition, {
    node:tag=>({tag}), b:{ownerLoginReady:ready}, manage:{append:(...args)=>items.push(...args)}
  }, {timeout:500});
  const links = items.filter(x=>x.tag==="a");
  assert.equal(links.length, Number(ready));
  if (ready) {
    assert.equal(new URL(links[0].href,origin+"/ops.html").href,origin+"/cafe-owner-enrollment.html");
    assert.equal(links[0].target,"_blank");
    assert.match(read("cafe-owner-enrollment.html"), /class="enrollment-intro"/);
  }
  console.log("PASS mock ownerLoginReady",ready);
}
console.log("NOT TESTED: HTTP routes, rendered UI, role login coexistence");

const customerTag = read("index.html").match(/<a\b[^>]*\bid="customer-login-link"[^>]*>/)?.[0];
assert.ok(customerTag && /\bhidden\b/.test(customerTag) && /\bhref="\/login"/.test(customerTag));
const customerToggle = read("discovery.js").match(/by\("customer-login-link"\)\.hidden\s*=\s*[^;]+;/)?.[0];
const accountToggle = read("discovery.js").match(/by\("account-link"\)\.hidden\s*=\s*[^;]+;/)?.[0];
assert.ok(customerToggle && accountToggle);
for (const preview of [false,true]) {
  const links = {"customer-login-link":{hidden:true}, "account-link":{hidden:true}};
  vm.runInNewContext(customerToggle+accountToggle,{by:id=>links[id],data:{preview}},{timeout:500});
  assert.equal(links["customer-login-link"].hidden, preview);
  assert.equal(links["account-link"].hidden, !preview);
  console.log("PASS mock customer login links, preview =", preview);
}

(async () => {
  const asset = read("index.html").match(/<script src="(\/discovery\.js\?[^"]+)"/)?.[1];
  assert.ok(asset);
  const handlers = new Map(), removed = [], cached = [];
  let opened, calls = 0;
  vm.runInNewContext(read("sw.js"), {
    URL, Response,
    self:{location:{origin},addEventListener:(event, handler)=>handlers.set(event,handler)},
    caches:{open:async key=>{opened=key;return {addAll:async urls=>cached.push(...urls)};},
      keys:async()=>["kafe2-public-shell-v24","kafe2-public-shell-v25","unrelated"],
      delete:async key=>removed.push(key)},
    fetch:async()=>{ calls++; return new Response("network"); }
  },{timeout:500});
  const run = event => new Promise(resolve => handlers.get(event)({waitUntil:resolve}));
  await run("install");
  assert.equal(opened,"kafe2-public-shell-v25");
  assert.ok(cached.includes(asset));
  assert.ok(!cached.includes("/discovery.js?v=ui13-date-1"));
  await run("activate");
  assert.deepEqual(removed,["kafe2-public-shell-v24"]);
  console.log("PASS refreshed map script in new shell; only previous shell removed");
  for(const route of ["/login","/admin/login","/marketer/login","/owner/login"]){
    let intercepted=false;
    handlers.get("fetch")({request:{url:origin+route,method:"GET",mode:"navigate"},respondWith:()=>{intercepted=true;}});
    assert.equal(intercepted,false);
  }
  assert.equal(calls,0);
  console.log("PASS service worker leaves all four login navigations outside the public cache");
})().catch(error => { console.error(error); process.exitCode=1; });
