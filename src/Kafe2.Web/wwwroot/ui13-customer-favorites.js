"use strict";
const api="/ui13/customer",options=Object.freeze({method:"GET",cache:"no-store",credentials:"same-origin",redirect:"error"});
const exact=(v,k)=>v!==null&&typeof v==="object"&&!Array.isArray(v)&&Object.keys(v).length===k.length&&k.every(x=>Object.hasOwn(v,x));
const number=new Intl.NumberFormat("fa-IR");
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
function validFavorites(value){
    const validId=x=>typeof x==="string"&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x)&&!/^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(x);
    const validName=x=>typeof x==="string"&&x.length>0&&x.length<=160&&x===x.trim()&&!/[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069\ufeff]/.test(x);
    if(!exact(value,["items","hasMore"])||!Array.isArray(value.items)||value.items.length>25||typeof value.hasMore!=="boolean"||value.hasMore&&value.items.length!==25)return false;
    const ids=new Set();
    for(const row of value.items){if(!exact(row,["branchId","name","kind"])||!validId(row.branchId)||!validName(row.name)||!["cafe","restaurant"].includes(row.kind)||ids.has(row.branchId.toLowerCase()))return false;ids.add(row.branchId.toLowerCase());}
    return true;
}
function el(tag,text){const node=document.createElement(tag);if(text!==undefined)node.textContent=text;return node;}
export function mountCustomerFavorites(account){
    if(document.body.dataset.customerFavorites!=="true"||!account||account.id!=="portal-customer-account"||account.querySelector("[data-customer-favorites-panel]"))return null;
    const panel=el("section"),title=el("h3","مجموعه‌های محبوب من"),button=el("button","نمایش یا تازه‌سازی علاقه‌مندی‌ها"),status=el("p"),recent=el("ul");
    panel.dataset.customerFavoritesPanel="true";panel.hidden=true;title.id="customer-favorites-title";panel.setAttribute("aria-labelledby",title.id);
    button.type="button";button.className="secondary";button.disabled=true;status.setAttribute("role","status");status.setAttribute("aria-live","polite");recent.setAttribute("aria-label","فهرست علاقه‌مندی‌ها");
    panel.append(title,el("p","فقط مجموعه‌های مورد علاقه که همچنان تأییدشده و عمومی هستند نمایش داده می‌شوند."),button,status,recent);
    // Place favorites before the history/notice pair; asynchronous module
    // resolution must not split the existing two-column customer cards.
    const history=account.querySelector("#customer-reservation-history");
    if(history?.parentElement===account)account.insertBefore(panel,history);else account.append(panel);
    let revision=0,proof=null,controller=null,disposed=false;
    function empty(){revision++;controller?.abort();controller=null;recent.replaceChildren();status.textContent="";button.disabled=true;}
    function clear(){empty();proof=null;panel.hidden=true;}
    function confirmSession(payload){clear();if(disposed||account.hidden||document.hidden)return false;const value=sessionStamp(payload);if(value===null)return false;proof=value;panel.hidden=false;button.disabled=false;return true;}
    function block(message){empty();proof=null;panel.hidden=account.hidden||document.hidden;status.textContent=message;}
    async function load(){
        if(disposed||proof===null||account.hidden||document.hidden)return;
        empty();const ticket=revision,currentProof=proof,abort=new AbortController();controller=abort;button.disabled=true;status.textContent="در حال خواندن علاقه‌مندی‌ها…";
        const current=()=>!disposed&&revision===ticket&&controller===abort&&proof===currentProof&&!account.hidden&&!document.hidden;
        const get=path=>fetch(api+path,{...options,signal:abort.signal});
        async function same(){const r=await get("/sessions");return current()&&r.status===200&&!r.redirected&&sessionStamp(await r.json())===currentProof&&current();}
        try{
            if(!await same()){if(current())block("نشست تغییر کرده یا تأیید نشد؛ صفحه را بازخوانی کنید.");return;}
            const r=await get("/favorites");if(!current())return;
            if([401,403].includes(r.status)){block("دسترسی به علاقه‌مندی‌ها تأیید نشد؛ صفحه را بازخوانی کنید.");return;}
            if(r.status===503){status.textContent="علاقه‌مندی‌ها فعلاً در دسترس نیست.";return;}
            if(r.status!==200||r.redirected)throw Error();
            const value=await r.json();if(!current())return;if(!validFavorites(value))throw Error();
            if(!await same()){if(current())block("نشست تغییر کرده یا تأیید نشد؛ صفحه را بازخوانی کنید.");return;}
            if(!current())return;
            recent.replaceChildren(...value.items.map(row=>{const li=el("li"),name=el("bdi",row.name);li.style.overflowWrap="anywhere";li.append(name," · ",row.kind==="cafe"?"کافه":"رستوران");return li;}));
            status.textContent=value.items.length?"تعداد مجموعه‌های نمایش‌داده‌شده: "+number.format(value.items.length)+(value.hasMore?"؛ فقط ۲۵ مورد اخیر.":""):"مجموعهٔ عمومی مورد علاقه‌ای برای نمایش ثبت نشده است.";

        }catch(e){if(current()&&e?.name!=="AbortError")status.textContent="دریافت علاقه‌مندی‌ها ممکن نشد؛ دوباره تلاش کنید.";}
        finally{if(current()){controller=null;button.disabled=false;}}
    }
    button.addEventListener("click",()=>void load());
    const observer=new MutationObserver(()=>{if(account.hidden)clear();});observer.observe(account,{attributes:true,attributeFilter:["hidden"]});
    const hidden=()=>{if(document.hidden)clear();};window.addEventListener("pagehide",clear);document.addEventListener("visibilitychange",hidden);
    return Object.freeze({confirmSession,clear,dispose(){clear();disposed=true;observer.disconnect();window.removeEventListener("pagehide",clear);document.removeEventListener("visibilitychange",hidden);panel.remove();}});
}
