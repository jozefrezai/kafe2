"use strict";
const fs=require("node:fs"),path=require("node:path"),assert=require("node:assert/strict");
const {chromium}=require(path.resolve("artifacts/ui13-gate01/playwright/node_modules/playwright-core"));
const reports="docs/Reports/UI-13/";
const steps=Array.from({length:12},(_,i)=>{
 const f=reports+"STEP-"+String(i+1).padStart(2,"0")+".json";
 return fs.existsSync(f)?JSON.parse(fs.readFileSync(f,"utf8").replace(/^\uFEFF/,"")):null;
});
const reportFile=reports+"PARALLEL-RESULTS.json";
const independent=fs.existsSync(reportFile)?JSON.parse(fs.readFileSync(reportFile,"utf8").replace(/^\uFEFF/,"")):{};
const focus=Number(process.env.UI13_GANTT_FOCUS_STEP);
const activeIndex=Number.isInteger(focus)&&focus>0&&focus<=steps.length&&steps[focus-1]?.status!=="PASS"?focus-1:steps.findIndex(s=>s?.status!=="PASS");
const active=steps[activeIndex]??null;
const inProgress=new Set((process.env.UI13_GANTT_ACTIVE_STEPS??"").split(",").filter(Boolean).map(Number));
const number=new Intl.NumberFormat("fa-IR",{maximumFractionDigits:1,useGrouping:false});
const pct=(n,d)=>d?100*n/d:0;
const now=new Intl.DateTimeFormat("fa-IR-u-ca-gregory",{dateStyle:"medium",timeStyle:"short",timeZone:"Asia/Tehran"}).format(new Date());
const phases=[
["ممیزی و راه‌اندازی",0],["طراحی مشترک و تم",0],["ورود چهار نقش",1],
["پنل مدیر",2],["پنل بازاریاب",2],["کافه‌دار و رستوران‌دار",2],["مشتری، نقشه و خرید",2],
["مالی و گزارش‌ها",2],["ناوبری و اعلان‌ها",3],["بازآزمون عملکرد",4],["کنترل ظاهر و مرورگرها",4],["دمو و پذیرش نهایی",5]
];
const heads=["گام","انجام‌شده","اکنون","پذیرش پس از گام ۳","اتصال پنل‌ها","آزمون یکپارچه","پذیرش نهایی","آماده‌سازی"];
const green=(t)=>'<span class="bar done">'+t+'</span>';
const white=(t)=>'<span class="bar wait">'+t+'</span>';
const prep=i=>i>=4&&i<=6?"PARALLEL-04-06.md":i===7||i===8?"PARALLEL-07-08.md":i===11?"PARALLEL-11.md":null;
const checkpoints=active?.branchScopeReadRegression;
const switchProof=active?.roleSwitchBrowser;
const getPct=s=>s?.required?number.format(pct(s.passed,s.required))+"٪":"در انتظار سنجش";
const progress=activeIndex<0?"۱۰۰٪":getPct(active);
const phaseTotal=steps.filter(s=>s?.status==="PASS").length;
const phase=number.format(Math.round(pct(phaseTotal,steps.length)))+"٪";
const previous=process.env.UI13_GANTT_PREVIOUS_PASSED;
const growth=previous!==undefined&&/^\d+$/.test(previous)
 ?number.format(pct(phaseTotal-Number(previous),steps.length))+" واحد درصد"
 :"مقایسه ثبت نشده";
const tick='<span class="tick" aria-label="در جریان">✓</span>';
const smallProof=checkpoints
 ? (active?.latestIntegratedRegression?'بازآزمون نسخهٔ فعلی: <strong>'+number.format(active.latestIntegratedRegression.passed)+' از '+number.format(active.latestIntegratedRegression.required)+' بررسی موفق</strong>. ': '')+(switchProof?'تغییر نقش: <strong>۱ از ۱ سناریو</strong>. ':'')+
 'آزمون ورود و دسترسی: <strong>'+number.format(checkpoints.verifiedSubchecks)+' از '+number.format(checkpoints.requiredSubchecks)+' ('+number.format(pct(checkpoints.verifiedSubchecks,checkpoints.requiredSubchecks))+'٪)</strong>.'
 :"درصد رسمی بر اساس گام‌های تأییدشدهٔ فاز محاسبه شده است.";
const cell=(idx,wave)=>{
 const step=steps[idx-1];
 const separate=independent[String(idx).padStart(2,"0")];
 if(wave===1&&!step&&!inProgress.has(idx)&&separate?.status==="TESTED")return '<span class="bar progress">'+number.format(separate.passed)+' از '+number.format(separate.required)+' آزمون مستقل</span>';
 if(wave===0&&step?.status==="PASS")return green("۱۰۰٪");
 if(wave===1&&(step||inProgress.has(idx)))return '<span class="bar progress">'+(inProgress.has(idx)?tick:"")+(step?getPct(step):"آزمون مستقل")+'</span>';
 if(idx===8 && wave===3)return white("تست مشترک");
 return white("هنوز شروع نشده");
};
const body=phases.map(([name,wave],i)=>{
 const idx=i+1,file=prep(idx);
 const s=steps[i];
 const partial=independent[String(idx).padStart(2,"0")]?.status==="TESTED"; const slot=s?.status==="PASS"?0:s||inProgress.has(idx)||partial?1:wave;
 const planned=Array.from({length:6},(_,w)=>'<td>'+((w===slot||(!s&&idx===8&&w===3))?cell(idx,w):"")+'</td>').join("");
 return '<tr><th scope="row"><b>'+number.format(idx)+'</b>'+name+'</th>'+planned+'<td class="prep">'+(file&&fs.existsSync(reports+file)?green("آماده‌سازی شد"):"")+'</td></tr>';
}).join("");
const changePath=process.argv[3]||reports+"PROGRESS-DELTA.json";
const change=fs.existsSync(changePath)?JSON.parse(fs.readFileSync(changePath,"utf8")):null;
const esc=x=>String(x).replace(/[&<>"']/g,ch=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[ch]));
const count=(n,d)=>number.format(n)+" از "+number.format(d);
const deltaPercent=(a,b,d)=>{const pp=pct(a-b,d);return (pp>0?"+":"")+number.format(pp)+" واحد درصد";};
const changeHtml=(()=>{
 if(!change)return "";
 const {step,before,after,total}=change;
 const current=steps[step-1];
 assert.ok(current&&[before,after,total].every(Number.isInteger)&&total>0&&before>=0&&after>=0&&before<=total&&after<=total);
 assert.equal(change.criteria.length,current.required-current.passed);
 return '<section class="delta" aria-label="تغییر از گزارش قبلی"><div class="delta-title"><div><p>تغییر از گزارش قبلی · '+esc(change.recordedAt)+'</p><h2>'+esc(change.title)+'</h2></div><div class="delta-pass"><span>'+esc(change.measurement)+'</span><strong>قبلی: '+count(before,total)+' · فعلی: '+count(after,total)+'</strong><span>تغییر: <bdi>'+deltaPercent(after,before,total)+'</bdi></span></div></div>'+
 '<p>'+esc(change.result)+'</p><div class="delta-next"><strong>گام '+number.format(step)+' · پذیرش رسمی: '+count(current.passed,current.required)+'</strong><span>قدم بعد: '+esc(change.next)+'</span></div>'+
 '<ol>'+change.criteria.map(([title,remaining])=>'<li><b>'+esc(title)+'</b><span>'+esc(remaining)+'</span></li>').join("")+'</ol></section>';
})();

const html='<!doctype html><html lang="fa" dir="rtl"><meta charset="utf-8"><title>گان‌چارت فاز ۱۳ کافه‌یاب</title><style>'+
'*{box-sizing:border-box}body{margin:0;background:#f3f7f5;font-family:Tahoma,Arial,sans-serif;color:#142d25}main{padding:27px 28px;width:1190px}header{display:flex;justify-content:space-between;align-items:center;margin-bottom:12px}h1{font-size:29px;margin:0 0 7px}p{margin:0;font-size:15px;line-height:1.75;color:#345148}.badges{display:flex;gap:7px}.badge{background:white;border:1px solid #c9ded2;padding:10px 12px;border-radius:8px;font-size:14px;white-space:nowrap}table{border-collapse:separate;border-spacing:0;border:1px solid #cddbd3;border-radius:10px;overflow:hidden;background:#fff;width:100%;table-layout:fixed;margin:14px 0 12px}thead th{background:#e2eee7;font-weight:bold;font-size:13px;height:46px;color:#23483a}thead th:first-child{width:193px}thead th:last-child{width:125px}th,td{border-bottom:1px solid #dfe9e2;border-left:1px solid #e8eee9;text-align:center;padding:5px;height:40px}tr:last-child td,tr:last-child th{border-bottom:none}th:last-child,td:last-child{border-left:none}tbody th{text-align:right;font-size:13px;background:#f9fbfa}tbody th b{min-width:24px;display:inline-block;margin-left:4px;text-align:center;color:#265446}.prep{background:#f8fbf8}.bar{font-size:11px;font-weight:bold;display:flex;align-items:center;justify-content:center;gap:6px;min-height:27px;border:1px solid transparent;border-radius:3px;padding:3px;white-space:nowrap}.done{background:#14733d;color:#fff}.progress{background:#c9ebd2;border-color:#96c7a5;color:#103e24}.wait{background:#fff;border-color:#aab8af;color:#3e5348}.tick{display:inline-grid;place-items:center;min-width:17px;height:17px;background:#22365b;color:white;border-radius:50%;font-size:12px}.under{background:#e3f2e7;border-right:4px solid #369359;padding:8px 11px;border-radius:4px;margin:0 0 8px;font-size:13px;line-height:1.85}.legend{display:flex;gap:7px;align-items:center}.legend .bar{padding:3px 10px}.note{font-size:12px;margin-top:8px;color:#49675b}.delta{background:#fff;border:1px solid #c9ded2;border-radius:12px;padding:14px 18px;margin:12px 0 16px}.delta-title{display:flex;justify-content:space-between;align-items:center;gap:12px}.delta h2{margin:2px 0 5px;font-size:23px}.delta-pass{display:grid;grid-template-columns:1fr;gap:2px;min-width:255px;background:#d8f3e0;border-radius:8px;padding:8px 13px;font-size:13px}.delta-pass strong{font-size:16px}.delta-next{display:flex;justify-content:space-between;gap:10px;border-top:1px solid #e4eee8;margin-top:8px;padding-top:8px;font-size:14px}.delta ol{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:7px;list-style:none;padding:0;margin:8px 0 0}.delta li{display:grid;gap:3px;background:#f2f6f4;border-radius:7px;padding:6px 9px;font-size:12px}.delta li span{color:#345148}</style>'+
'<main><header><div><h1>گان‌چارت فاز ۱۳ کافه‌یاب</h1><p>وضعیت به وقت بوشهر · '+now+'</p></div><div class="badges"><span class="badge">فاز ۱۳: <strong>'+phase+'</strong></span><span class="badge">گام '+(activeIndex<0?"نهایی":number.format(activeIndex+1))+': <strong>'+progress+'</strong></span><span class="badge">رشد رسمی: '+growth+'</span></div></header>'+
changeHtml+'<table aria-label="جدول گام‌های فاز سیزده"><thead><tr>'+heads.map(h=>'<th scope="col">'+h+'</th>').join("")+'</tr></thead><tbody>'+body+'</tbody></table>'+
'<div class="under">'+smallProof+(active?.fourRoleLoginVisual?" چیدمان ورود: "+number.format(active.fourRoleLoginVisual.passed)+" از "+number.format(active.fourRoleLoginVisual.required)+".":"")+(active?.customerPhoneFormat?" قالب شمارهٔ مشتری: ۳ از ۳.":"")+(active?.directAuthenticatedBrowserProof?' مرورگر داخلی: ورود و خروج ۴ از ۴ حساب؛ کنترل نشست چندنقشی باز.':active?.directInternalBrowserForms?' مرورگر داخلی: ۴ از ۴ فرم؛ ورود با حساب هنوز باز است.':checkpoints?' بازبینی مرورگر داخلی هنوز باز است.':'')+'</div>'+
'<div class="legend">'+green("تمام‌شده")+'<span class="bar progress">پیشرفت ثبت‌شده، هنوز باز</span>'+white("شروع نشده")+'<span class="bar"><span class="tick">✓</span>در جریان</span></div><p class="note">آزمون مستقل می‌تواند پیش از گام ۳ شروع شود؛ تیک یعنی کار جاری است، نه پذیرش نهایی. سبز در ستون آخر فقط پایان آماده‌سازی است.</p></main>';
(async()=>{
 const browser=await chromium.launch({channel:"chrome",headless:true});
 try {
  const page=await browser.newPage({viewport:{width:1190,height:840},deviceScaleFactor:1.25});
  await page.setContent(html);
  await page.evaluate(()=>document.fonts.ready);
  assert.equal(await page.locator("tbody tr").count(),12);
 if(change){assert.equal(await page.locator(".delta li").count(),change.criteria.length);assert.equal(await page.locator(".delta h2").textContent(),change.title);}
  assert.equal(await page.locator("tbody tr .tick").count(),phases.filter((_,i)=>inProgress.has(i+1)&&steps[i]?.status!=="PASS").length);
  assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth),1190);
  const target=path.resolve(process.argv[2]||"artifacts/ui13-gantt/phase13-status.png");
  fs.mkdirSync(path.dirname(target),{recursive:true});await page.locator("main").screenshot({path:target});
  const data=fs.readFileSync(target);assert.ok(data.subarray(0,8).equals(Buffer.from([137,80,78,71,13,10,26,10])));
  console.log("PNG "+data.readUInt32BE(16)+"x"+data.readUInt32BE(20)+" "+data.length+" bytes");
 }finally{await browser.close();}
})().catch(err=>{console.error(err.message);process.exitCode=1;});