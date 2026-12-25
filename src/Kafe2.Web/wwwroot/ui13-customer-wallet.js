"use strict";
const api="/ui13/customer",options=Object.freeze({method:"GET",cache:"no-store",credentials:"same-origin",redirect:"error"});
const exact=(v,k)=>v!==null&&typeof v==="object"&&!Array.isArray(v)&&Object.keys(v).length===k.length&&k.every(x=>Object.hasOwn(v,x));
const decimalMax=79228162514264337593543950335n,longMax=9223372036854775807n;
const validAmount=(value,max=decimalMax)=>typeof value==="string"&&/^(0|[1-9]\d{0,28})$/.test(value)&&BigInt(value)<=max;
const number=new Intl.NumberFormat("fa-IR"),stamp=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:"Asia/Tehran"});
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
function validWallet(value){
    if(!exact(value,["balanceRial","reservedRial","availableRial","reconciliationRequired","recent","hasMore"])||
        !validAmount(value.balanceRial)||!validAmount(value.reservedRial)||!validAmount(value.availableRial)||
        typeof value.reconciliationRequired!=="boolean"||typeof value.hasMore!=="boolean"||!Array.isArray(value.recent)||
        value.recent.length>20||value.hasMore&&value.recent.length!==20)return false;
    const total=BigInt(value.balanceRial),reserved=BigInt(value.reservedRial),available=BigInt(value.availableRial),over=reserved>total;
    if(available!==(over?0n:total-reserved)||value.reconciliationRequired!==over)return false;
    let previous=null;
    for(const row of value.recent){
        if(!exact(row,["recordedUtc","credit","amountRial"])||!validDate(row.recordedUtc)||typeof row.credit!=="boolean"||
            !validAmount(row.amountRial,longMax)||BigInt(row.amountRial)===0n)return false;
        // Exact UTC ordering matches the server's seven-digit ticks, not Date.parse's milliseconds.
        const key=row.recordedUtc.slice(0,19)+row.recordedUtc.slice(19,-1).replace(/^\./,"").padEnd(7,"0");
        if(previous!==null&&key>previous)return false;
        previous=key;
    }
    return true;
}
function toman(rial){const n=BigInt(rial),fraction=n%10n;return number.format(n/10n)+(fraction?"٫"+number.format(fraction):"")+" تومان";}
function el(tag,text){const node=document.createElement(tag);if(text!==undefined)node.textContent=text;return node;}
// Let stress-sized exact amounts wrap at thousands separators, without changing
// their text or losing any digit in a narrow mobile account panel.
function amountNode(rial){
    const value=el("bdi");value.dir="rtl";
    const parts=toman(rial).split("٬");
    parts.forEach((part,index)=>{value.append(document.createTextNode(part));if(index<parts.length-1)value.append(document.createTextNode("٬"),el("wbr"));});
    return value;
}
export function mountCustomerWallet(account,onProofInvalidated=null){
    if(document.body.dataset.customerWallet!=="true"||!account||account.id!=="portal-customer-account"||account.querySelector("[data-customer-wallet-panel]"))return null;
    const panel=el("section"),title=el("h3","کیف پول سراسری من"),button=el("button","نمایش یا تازه‌سازی کیف پول"),status=el("p"),balances=el("dl"),recent=el("ul");
    panel.dataset.customerWalletPanel="true";panel.hidden=true;title.id="customer-wallet-title";panel.setAttribute("aria-labelledby",title.id);
    button.type="button";button.className="secondary";button.disabled=true;status.setAttribute("role","status");status.setAttribute("aria-live","polite");recent.setAttribute("aria-label","گردش اخیر کیف پول");
    panel.append(title,el("p","اعتبار کیف پول برای خرید داخل سامانه است. برداشت بانکی یا انتقال در این بخش وجود ندارد. ماندهٔ قابل استفاده هنگام خرید دوباره بررسی می‌شود."),button,status,balances,recent);
    // Always place wallet before the history/notice pair; asynchronous module
    // resolution must not split the existing two-column customer cards.
    const history=account.querySelector("#customer-reservation-history");
    if(history?.parentElement===account)account.insertBefore(panel,history);else account.append(panel);
    let revision=0,proof=null,controller=null,disposed=false;
    function empty(){revision++;controller?.abort();controller=null;balances.replaceChildren();recent.replaceChildren();status.textContent="";button.disabled=true;}
    function notifyInvalidated(){if(typeof onProofInvalidated==="function")try{onProofInvalidated();}catch{ /* navigation is not wallet authority */ }}
    function clear(){empty();proof=null;panel.hidden=true;notifyInvalidated();}
    function confirmSession(payload){clear();if(disposed||account.hidden||document.hidden)return false;const value=sessionStamp(payload);if(value===null)return false;proof=value;panel.hidden=false;button.disabled=false;return true;}
    function block(message){empty();proof=null;panel.hidden=account.hidden||document.hidden;status.textContent=message;notifyInvalidated();}
    async function load(){
        if(disposed||proof===null||account.hidden||document.hidden)return;
        empty();const ticket=revision,currentProof=proof,abort=new AbortController();controller=abort;button.disabled=true;status.textContent="در حال خواندن کیف پول…";
        const current=()=>!disposed&&revision===ticket&&controller===abort&&proof===currentProof&&!account.hidden&&!document.hidden;
        const get=path=>fetch(api+path,{...options,signal:abort.signal});
        async function same(){const r=await get("/sessions");return current()&&r.status===200&&!r.redirected&&sessionStamp(await r.json())===currentProof&&current();}
        try{
            if(!await same()){if(current())block("نشست تغییر کرده یا تأیید نشد؛ صفحه را بازخوانی کنید.");return;}
            const r=await get("/wallet");if(!current())return;
            if([401,403].includes(r.status)){block("دسترسی به کیف پول تأیید نشد؛ صفحه را بازخوانی کنید.");return;}
            if(r.status===503){status.textContent="کیف پول فعلاً در دسترس نیست.";return;}
            if(r.status!==200||r.redirected)throw Error();
            const value=await r.json();if(!current())return;if(!validWallet(value))throw Error();
            if(!await same()){if(current())block("نشست تغییر کرده یا تأیید نشد؛ صفحه را بازخوانی کنید.");return;}
            if(!current())return;
            for(const [name,amount] of [["مانده ثبت‌شده",value.balanceRial],["مبلغ بلوکه تا تعیین تکلیف",value.reservedRial],["مانده قابل استفاده",value.availableRial]]){const dd=el("dd");dd.append(amountNode(amount));balances.append(el("dt",name),dd);}
            recent.replaceChildren(...value.recent.map(row=>{const time=el("time",stamp.format(new Date(row.recordedUtc)));time.dateTime=row.recordedUtc;const li=el("li"),amount=el("strong");amount.append(amountNode(row.amountRial));li.append(row.credit?"افزایش اعتبار: ":"کاهش اعتبار: ",amount," · ",time);return li;}));
            status.textContent=value.reconciliationRequired?"مبلغ بلوکه از مانده بیشتر است؛ مانده قابل استفاده صفر و نیازمند بررسی است. ":"";
            status.append(value.recent.length?"تعداد گردش‌های نمایش‌داده‌شده: "+number.format(value.recent.length)+(value.hasMore?"؛ فقط ۲۰ مورد اخیر.":""):"گردشی در کیف پول برای نمایش ثبت نشده است.");
        }catch(e){if(current()&&e?.name!=="AbortError")status.textContent="دریافت کیف پول ممکن نشد؛ دوباره تلاش کنید.";}
        finally{if(current()){controller=null;button.disabled=false;}}
    }
    button.addEventListener("click",()=>void load());
    const observer=new MutationObserver(()=>{if(account.hidden)clear();});observer.observe(account,{attributes:true,attributeFilter:["hidden"]});
    const hidden=()=>{if(document.hidden)clear();};window.addEventListener("pagehide",clear);document.addEventListener("visibilitychange",hidden);
    return Object.freeze({confirmSession,clear,dispose(){clear();disposed=true;observer.disconnect();window.removeEventListener("pagehide",clear);document.removeEventListener("visibilitychange",hidden);panel.remove();}});
}
