"use strict";
// Ordinary marketer, read-only configured platform commission. Not earned or paid amounts.
const api="/ui13/organization/marketer",endpoint=api+"/commission-records";
const options=Object.freeze({method:"GET",cache:"no-store",credentials:"same-origin",redirect:"error"});
const exact=(v,keys)=>v!==null&&typeof v==="object"&&!Array.isArray(v)&&Object.keys(v).length===keys.length&&keys.every(k=>Object.hasOwn(v,k));
const validId=v=>typeof v==="string"&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(v)&&!/^[0-]+$/.test(v);
const validName=v=>typeof v==="string"&&v.length>0&&v.length<=160&&v===v.trim()&&!/[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069\ufeff]/.test(v);
const max=9223372036854775807n;
const validRial=v=>typeof v==="string"&&/^(0|[1-9]\d{0,18})$/.test(v)&&BigInt(v)<=max;
const number=new Intl.NumberFormat("fa-IR"),dateFormat=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:"Asia/Tehran"});
function validDate(value){
    if(typeof value!=="string")return false;
    const m=/^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.\d{1,7})?Z$/.exec(value);
    if(!m||m[0]!==value)return false;
    const [y,mo,d,h,mi,s]=m.slice(1).map(Number),leap=y%4===0&&(y%100!==0||y%400===0);
    const days=[31,leap?29:28,31,30,31,30,31,31,30,31,30,31];
    return y>0&&mo>=1&&mo<=12&&d>=1&&d<=days[mo-1]&&h<24&&mi<60&&s<60&&Number.isFinite(Date.parse(value));
}
const sessionDate=value=>typeof value==="string"&&validDate(value.replace(/\+00:00$/,"Z"));
function sessionStamp(payload){
    if(!payload||!sessionDate(payload.lastSuccessfulLoginUtc)||!Array.isArray(payload.sessions)||!payload.sessions.every(s=>s&&typeof s.isCurrent==="boolean"))return null;
    const current=payload.sessions.filter(s=>s.isCurrent);
    return current.length===1&&sessionDate(current[0].issuedUtc)&&sessionDate(current[0].expiresUtc)&&Date.parse(current[0].expiresUtc)>Date.parse(current[0].issuedUtc)
        ?JSON.stringify([current[0].issuedUtc,current[0].expiresUtc,payload.lastSuccessfulLoginUtc]):null;
}
function validBranches(value){
    if(!exact(value,["branches","truncated"])||!Array.isArray(value.branches)||value.branches.length>100||typeof value.truncated!=="boolean")return false;
    const seen=new Set();
    for(const b of value.branches){
        if(!exact(b,["id","name"])||!validId(b.id)||!validName(b.name)||seen.has(b.id.toLowerCase()))return false;
        seen.add(b.id.toLowerCase());
    }
    return true;
}
function validDetail(value,branch){
    if(!exact(value,["branchId","asOfUtc","status","revision","bands"])||!validId(value.branchId)||value.branchId.toLowerCase()!==branch.toLowerCase()||
        !validDate(value.asOfUtc)||!Array.isArray(value.bands)||!["configured","unconfigured","conflict","invalid","unavailable"].includes(value.status))return false;
    if(value.status!=="configured")return value.revision===null&&value.bands.length===0;
    if(!Number.isSafeInteger(value.revision)||value.revision<1||value.revision>2147483647||value.bands.length<1||value.bands.length>64)return false;
    let next=0n;
    for(let i=0;i<value.bands.length;i++){
        const b=value.bands[i],last=i===value.bands.length-1;
        if(!exact(b,["minimumRialInclusive","maximumRialInclusive","rateBasisPoints"])||!validRial(b.minimumRialInclusive)||
            BigInt(b.minimumRialInclusive)!==next||!Number.isSafeInteger(b.rateBasisPoints)||b.rateBasisPoints<0||b.rateBasisPoints>10000)return false;
        if(last){if(b.maximumRialInclusive!==null)return false;}
        else{if(!validRial(b.maximumRialInclusive)||BigInt(b.maximumRialInclusive)<next||BigInt(b.maximumRialInclusive)===max)return false;next=BigInt(b.maximumRialInclusive)+1n;}
    }
    return true;
}
function toman(rial){const n=BigInt(rial),fraction=n%10n;return number.format(n/10n)+(fraction?"٫"+number.format(fraction):"")+" تومان";}
function percent(bps){const whole=Math.floor(bps/100),fraction=bps%100;return number.format(whole)+(fraction?"٫"+String(fraction).padStart(2,"0").replace(/0$/,"").replace(/\d/g,d=>number.format(Number(d))):"")+"٪";}
function el(tag,text){const node=document.createElement(tag);if(text!==undefined)node.textContent=text;return node;}
export function mountMarketerCommissionRecords(account){
    if(document.body.dataset.role!=="marketer"||document.body.dataset.marketerCommissionRecords!=="true"||account.hidden)return ()=>{};
    const panel=el("section"),title=el("h3","پورسانت ثبت‌شدهٔ شعبه‌ها"),hint=el("p","این نرخ، پورسانت کل سفارش برای سامانه است؛ درآمد بازاریاب یا تسویه بانکی نیست. ویرایش در این بخش انجام نمی‌شود."),
        searchLabel=el("label","جستجوی شعبه مجاز"),search=el("input"),find=el("button","نمایش شعبه‌های مجاز"),branchLabel=el("label","انتخاب شعبه"),select=el("select"),status=el("p"),detail=el("ul");
    panel.id="marketer-commission-records";panel.dir="rtl";search.id="marketer-commission-search";search.type="search";search.maxLength=80;searchLabel.htmlFor=search.id;
    select.id="marketer-commission-branch";branchLabel.htmlFor=select.id;find.type="button";find.className="secondary";status.setAttribute("role","status");status.setAttribute("aria-live","polite");detail.setAttribute("aria-label","پله‌های پورسانت ثبت‌شده");
    const searchGroup=el("div"),branchGroup=el("div");
    searchGroup.append(searchLabel,search,find);branchGroup.append(branchLabel,select);
    panel.append(title,hint,searchGroup,branchGroup,status,detail);account.append(panel);
    let revision=0,controller=null,disposed=false,blocked=false,known=new Set(),knownProof=null;
    function stop(){revision++;controller?.abort();controller=null;detail.replaceChildren();status.textContent="";find.disabled=blocked;}
    function clearBranches(){stop();known=new Set();knownProof=null;select.replaceChildren(new Option("ابتدا شعبه‌های مجاز را نمایش دهید",""));select.disabled=true;}
    function block(message){blocked=true;clearBranches();find.disabled=true;status.textContent=message;}
    clearBranches();
    const context=()=>!disposed&&!blocked&&!account.hidden&&!document.hidden&&panel.isConnected&&document.body.dataset.role==="marketer"&&document.body.dataset.marketerCommissionRecords==="true";
    const text={unconfigured:"برنامهٔ پورسانت برای این شعبه ثبت نشده است.",conflict:"بیش از یک برنامهٔ موثر ثبت شده؛ وضعیت را مدیر بررسی کند.",invalid:"پله‌های ثبت‌شده معتبر نیستند.",unavailable:"برنامهٔ پورسانت فعلاً در دسترس نیست."};
    async function load(isList){
        if(!context())return;
        if(isList)clearBranches();else stop();
        const q=search.value.trim(),branch=select.value;
        if(isList&&(q.length>80||/[\u0000-\u001f\u007f-\u009f]/.test(q))){status.textContent="جستجو معتبر نیست.";return;}
        if(!isList&&(!validId(branch)||!known.has(branch.toLowerCase())))return;
        const ticket=revision,abort=new AbortController();controller=abort;find.disabled=true;status.textContent="در حال دریافت…";
        const current=()=>context()&&revision===ticket&&controller===abort&&(isList?search.value.trim()===q:select.value===branch);
        const get=path=>fetch(path,{...options,signal:abort.signal});
        async function stamp(){const r=await get(api+"/sessions");if(!current()||r.status!==200||r.redirected)return null;return sessionStamp(await r.json());}
        try{
            const before=await stamp();if(!current())return;if(before===null){block("نشست تأیید نشد؛ صفحه را بازخوانی کنید.");return;}
            if(!isList&&before!==knownProof){block("نشست تغییر کرد؛ صفحه را بازخوانی کنید.");return;}
            const r=await get(isList?endpoint+(q?"?"+new URLSearchParams({q}):""):endpoint+"/"+encodeURIComponent(branch));if(!current())return;
            if([401,403,404].includes(r.status)){block("دسترسی به اطلاعات پورسانت تأیید نشد؛ صفحه را بازخوانی کنید.");return;}
            if(r.status===503){status.textContent="اطلاعات پورسانت فعلاً در دسترس نیست.";return;}
            if(r.status!==200||r.redirected)throw Error();
            const value=await r.json();if(!current())return;if(isList?!validBranches(value):!validDetail(value,branch))throw Error();
            if(await stamp()!==before){if(current())block("نشست تغییر کرد؛ صفحه را بازخوانی کنید.");return;}
            if(!current())return;
            if(isList){
                knownProof=before;known=new Set(value.branches.map(b=>b.id.toLowerCase()));select.replaceChildren(new Option("شعبه را انتخاب کنید",""),...value.branches.map(b=>new Option(b.name,b.id)));
                select.disabled=value.branches.length===0;
                status.textContent=value.branches.length?"تعداد شعبه‌های نمایش‌داده‌شده: "+number.format(value.branches.length)+(value.truncated?"؛ برای موارد بیشتر جستجو کنید.":""):"شعبه‌ای برای نمایش در این جستجو نیست.";
            }else if(value.status!=="configured")status.textContent=text[value.status];
            else{
                detail.replaceChildren(...value.bands.map(b=>el("li",toman(b.minimumRialInclusive)+(b.maximumRialInclusive===null?" و بیشتر":" تا "+toman(b.maximumRialInclusive))+" · "+percent(b.rateBasisPoints))));
                status.textContent="نسخهٔ ثبت‌شده "+number.format(value.revision)+" · بررسی در "+dateFormat.format(new Date(value.asOfUtc));
            }
        }catch(e){if(current()&&e?.name!=="AbortError")status.textContent="دریافت اطلاعات پورسانت ممکن نشد؛ دوباره تلاش کنید.";}
        finally{if(current()){controller=null;find.disabled=false;}}
    }
    search.addEventListener("input",clearBranches);find.addEventListener("click",()=>void load(true));select.addEventListener("change",()=>void load(false));
    const invalidate=()=>block("نشست تغییر کرده؛ دوباره وارد شوید.");
    const sessionButtons=[document.getElementById("portal-logout"),document.getElementById("portal-revoke")].filter(Boolean);
    sessionButtons.forEach(node=>node.addEventListener("click",invalidate,{capture:true}));
    const hidden=()=>{if(document.hidden)clearBranches();};window.addEventListener("pagehide",clearBranches);document.addEventListener("visibilitychange",hidden);
    return ()=>{disposed=true;clearBranches();sessionButtons.forEach(node=>node.removeEventListener("click",invalidate,{capture:true}));window.removeEventListener("pagehide",clearBranches);document.removeEventListener("visibilitychange",hidden);panel.remove();};
}
const account=document.getElementById("portal-account");
if(document.body.dataset.role==="marketer"&&document.body.dataset.marketerCommissionRecords==="true"&&account){
    let dispose;
    function clear(){dispose?.();dispose=undefined;}
    function sync(){if(account.hidden)clear();else dispose??=mountMarketerCommissionRecords(account);}
    const observer=new MutationObserver(sync);observer.observe(account,{attributes:true,attributeFilter:["hidden"]});
    window.addEventListener("pagehide",clear);window.addEventListener("pageshow",sync);sync();
}
