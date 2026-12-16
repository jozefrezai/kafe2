"use strict";
const assert=require("node:assert/strict");
const fs=require("node:fs");
const vm=require("node:vm");
const path=require("node:path");
class Element {
  constructor(){this.textContent="";this.children=[];this.handlers={};this.hidden=false;this.valueAsNumber=NaN;}
  append(...children){this.children.push(...children);}
  replaceChildren(...children){this.children=children;}
  setAttribute(){}
  addEventListener(event,fn){this.handlers[event]=fn;}
  before(element){this.preceding=element;}
  get text(){return [this.textContent,...this.children.map(c=>c.text)].join(" ");}
}
const els=new Map();
const get=id=>{if(!els.has(id))els.set(id,new Element());return els.get(id);};
const dom={createElement:()=>new Element(),getElementById:get,querySelectorAll:()=>[],addEventListener(){}};
const ctx=vm.createContext({document:dom,window:{addEventListener(){}},fetch:async()=>({status:401,ok:false})});
vm.runInContext(fs.readFileSync(path.join(__dirname,"../src/Kafe2.Web/wwwroot/ops.js"),"utf8"),ctx);
const box=get("commission-form").preceding;
function apply(cap,first,next){
  get("commission-split").valueAsNumber=cap;
  get("commission-first").valueAsNumber=first;
  get("commission-next").valueAsNumber=next;
  get("commission-form").handlers.input();
  return box.text;
}
const sample=apply(500000,10,8);
assert.equal(box.hidden,false);
for(const value of ["۴۹۹٬۹۹۹","۵۰۰٬۰۰۰","۵۰۰٬۰۰۱","۱۰٪","۸٪","۵۰٬۰۰۰","۴۰٬۰۰۰٫۱","۹٬۹۹۹٫۹","هشدار"]) assert.ok(sample.includes(value),value);
assert.ok(!apply(500000,8,10).includes("هشدار"));
apply(NaN,10,8);assert.ok(box.hidden);
apply(500000,-1,8);assert.ok(box.hidden);
console.log("PASS T04-02: production ops.js reacts to the input event; three orders, exact rial rounding, decreasing-only warning and invalid draft cases.");

