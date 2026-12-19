"use strict";
const assert=require("node:assert/strict");
const origin=process.argv[2]??"";
if(!/^http:\/\/127\.0\.0\.1:(519[2-7]|5200)$/.test(origin)) throw Error("Use a dedicated local UI-13 synthetic browser fixture.");
const {chromium}=require(process.env.KAFE2_PLAYWRIGHT_CORE||"playwright-core");
const rgb=text=>{const parts=text.match(/[\d.]+/g)?.map(Number);assert.ok(parts&&(parts.length===3||(parts.length===4&&parts[3]===1)),text);return parts.slice(0,3);};
const lum=text=>rgb(text).map(x=>x/255).map(x=>x<=.04045?x/12.92:((x+.055)/1.055)**2.4).reduce((s,c,i)=>s+c*[.2126,.7152,.0722][i],0);
const ratio=(a,b)=>{const u=lum(a),v=lum(b);return (Math.max(u,v)+.05)/(Math.min(u,v)+.05);};
async function measure(loc, label, {touch=false,border=false}={}) {
 const s=await loc.evaluate(el=>{
  const cs=getComputedStyle(el),b=el.getBoundingClientRect();
  let bg=cs.backgroundColor, node=el;
  while (node.parentElement&&(bg==="rgba(0, 0, 0, 0)"||bg==="transparent")) {
   node=node.parentElement; bg=getComputedStyle(node).backgroundColor;
  }
  return {fg:cs.color,bg,border:cs.borderTopColor,rtl:cs.direction,font:cs.fontFamily,height:b.height,width:b.width};
 });
 assert.equal(s.rtl,"rtl",label);
 assert.match(s.font,/Vazirmatn/,label);
 const copy=ratio(s.fg,s.bg), line=border?ratio(s.border,s.bg):null;
 assert.ok(copy>=4.5,label+" text contrast "+copy.toFixed(2));
 if(touch) assert.ok(s.height>=44&&s.width>=44,label+" touch target");
 if(border) assert.ok(line>=3,label+" border contrast "+line.toFixed(2));
 return [label,copy.toFixed(2),line?.toFixed(2)??null];
}
(async()=>{
 const browser=await chromium.launch({channel:"chrome",headless:true});
 try {
  for(const width of [390,1366]) for(const colorScheme of ["light","dark"]) {
   const ctx=await browser.newContext({viewport:{width,height:900},colorScheme,serviceWorkers:"block"});
   try {
    await ctx.route("**/*",route=>{const u=new URL(route.request().url());return u.origin===origin||["data:","blob:"].includes(u.protocol)?route.continue():route.abort();});
    const p=await ctx.newPage(),out=[];
    await p.goto(origin,{waitUntil:"domcontentloaded"});
    await p.getByRole("link",{name:"حساب من",exact:true}).click();
    const account=p.getByRole("region",{name:"حساب من"});
    out.push(await measure(account.getByRole("button",{name:"ورود",exact:true}),"customer submit",{touch:true}));
    out.push(await measure(account.locator("#account-title"),"customer title"));
    out.push(await measure(account.locator("#account-choice"),"customer account",{touch:true,border:true}));
    assert.ok(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),"customer horizontal overflow");
    await p.goto(origin+"/ops.html",{waitUntil:"domcontentloaded"});
    await p.getByRole("button",{name:"ورود بازاریاب",exact:true}).click();
    await p.getByRole("heading",{name:"پنل بازاریاب",exact:true}).waitFor();
    await p.getByRole("button",{name:/^ثبت کافه/}).click();
    const form=p.locator("#branch-register"),input=form.getByLabel("نام شعبه");
    await input.waitFor();
    out.push(await measure(input,"marketer form",{touch:true,border:true}));
    out.push(await measure(form.getByRole("button",{name:"ثبت پروندهٔ شعبه"}),"marketer submit",{touch:true}));
    assert.ok(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),"marketer horizontal overflow");
    const open=form.getByRole("button",{name:"انتخاب موقعیت روی نقشه"});
    await open.click();
    const dialog=p.getByRole("dialog",{name:"موقعیت کافه روی نقشه"}); await dialog.waitFor();
    out.push(await measure(dialog.getByRole("button",{name:"انصراف",exact:true}),"location cancel",{touch:true}));
    console.log("PASS visual contrast/RTL/Vazir/touch",width,colorScheme,JSON.stringify(out));
   }finally{await ctx.close();}
  }
 }finally{await browser.close();}
})().catch(err=>{console.error(err.message);process.exitCode=1;});