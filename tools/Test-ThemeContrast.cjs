"use strict";
const vm = require("node:vm"), fs = require("node:fs"), assert = require("node:assert/strict");
const code=fs.readFileSync("src/Kafe2.Web/wwwroot/theme.js","utf8");
const store=new Map(), listeners={}, attrs={}, caption={}, btn={setAttribute:(k,v)=>attrs[k]=v,querySelector:()=>caption,addEventListener:(k,fn)=>listeners[k]=fn};
function run(blocked=false, button=btn) {
    const root={dataset:{}};
    vm.runInNewContext(code,{document:{documentElement:root,getElementById:()=>button},
        localStorage:{getItem:k=>{if(blocked)throw Error();return store.get(k);},setItem:(k,v)=>{if(blocked)throw Error();store.set(k,v);}},
        window:{addEventListener:(k,fn)=>listeners[k]=fn}});
    return root.dataset;
}
let first=run();
assert.equal(first.theme,"auto");
listeners.click();assert.equal(first.theme,"light");
listeners.click();assert.equal(first.theme,"dark");assert.match(attrs["aria-label"],/تاریک/);
assert.equal(run().theme,"dark");
assert.equal(run(false,null).theme,"dark");
listeners.storage({key:"kafe2-color-mode",newValue:"unknown"});
let blocked=run(true);assert.equal(blocked.theme,"auto");listeners.click();assert.equal(blocked.theme,"light");
function light(hex) {
    const rgb=hex.match(/../g).map(h=>parseInt(h,16)/255);
    return rgb.reduce((s,v,i)=>s+(v<=0.04045?v/12.92:((v+0.055)/1.055)**2.4)*[.2126,.7152,.0722][i],0);
}
function ratio(a,b){const x=light(a),y=light(b);return (Math.max(x,y)+.05)/(Math.min(x,y)+.05);}
const checks=[
    ["light focus: map","864607","92cedf",3],
    ["light focus: paper","864607","fbf8ef",3],
    ["dark focus: map","f0ab54","254d5b",3],
    ["dark focus: card","f0ab54","20372f",3],
    ["dark invalid: paper","ee9488","132722",3],
    ["light error text","8f1b1b","fff0eb",4.5],
    ["dark error text","ffdcda","492725",4.5],
    ["light button text","ffffff","145b4e",4.5],
    ["dark button text","ffffff","236c5d",4.5]
];
const css=fs.readFileSync("src/Kafe2.Web/wwwroot/discovery.css","utf8");
for(const [name,fg,bg,min] of checks){
    assert.ok(css.includes("#"+fg)||fg==="ffffff",name);
    assert.ok(css.includes("#"+bg),name);
    const result=ratio(fg,bg);
    assert.ok(result>=min,name);
    console.log(name+": "+result.toFixed(2)+":1");
}
console.log("PASS: shared theme preference, fallback, and nine contrast pairs.");
