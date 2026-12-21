"use strict";
const assert=require("node:assert/strict");
const fs=require("node:fs");
const path=require("node:path");
const vm=require("node:vm");
const root=path.resolve(__dirname,"../..");
const asset="/vendor/mapbox-rtl-0.2.3/mapbox-gl-rtl-text.min.js";
const read=p=>fs.readFileSync(path.join(root,p),"utf8");
let plugin;
vm.runInNewContext(read("src/Kafe2.Web/wwwroot"+asset),{
    console, self:{registerRTLTextPlugin(value){plugin=value;}}
},{timeout:5000});
assert.ok(plugin);
for(const [text,shaped,visual] of [
    ["بوشهر","ﺑﻮﺷﻬﺮ","ﺮﻬﺷﻮﺑ"],
    ["خیابان ساحلی ۱۲","ﺧﯿﺎﺑﺎﻥ ﺳﺎﺣﻠﯽ ۱۲","۱۲ ﯽﻠﺣﺎﺳ ﻥﺎﺑﺎﯿﺧ"],
    ["Bushehr 12","Bushehr 12","Bushehr 12"]
]){
    assert.equal(plugin.applyArabicShaping(text),shaped);
    assert.deepEqual(Array.from(plugin.processBidirectionalText(shaped,[])),[visual]);
}
for(const [file,library] of [
    ["src/Kafe2.Web/wwwroot/openfreemap.js","library"],
    ["deploy/preview/hosted-preview.js","maplibregl"]
]){
    const source=read(file);
    const worker=source.indexOf(library+".setWorkerUrl(");
    const registration=source.indexOf(library+".setRTLTextPlugin("+JSON.stringify(asset)+", true)");
    assert.ok(worker>=0&&registration>worker&&source.indexOf("new "+library+".Map(")>registration,
        file+" must configure its worker and the self-hosted RTL plugin before starting the map");
}
console.log("PASS Persian map shaping and bidi (including Persian digits), Latin labels unchanged, both boot paths wired.");
