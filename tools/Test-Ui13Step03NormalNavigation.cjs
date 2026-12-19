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
