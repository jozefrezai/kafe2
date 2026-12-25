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
const stamp=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:"Asia/Tehran"});
const statusNames=Object.freeze({created:"ثبت اولیه",verifying:"در حال بررسی",received:"دریافت ثبت‌شده",declined:"ردشده",uncertain:"نامشخص",reversed:"برگشت ثبت‌شده"});
const money=x=>typeof x==="string"&&/^(0|[1-9]\d{0,18})$/.test(x)&&BigInt(x)<=9223372036854775807n;
function toman(rial){const n=BigInt(rial),fraction=n%10n;return number.format(n/10n)+(fraction?"٫"+number.format(fraction):"")+" تومان";}
function amountNode(rial){const value=el("bdi");value.dir="rtl";const parts=toman(rial).split("٬");parts.forEach((part,index)=>{value.append(document.createTextNode(part));if(index<parts.length-1)value.append(document.createTextNode("٬"),el("wbr"));});return value;}
function validInitialPurchases(value){
    const validId=x=>typeof x==="string"&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x)&&!/^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(x);
    if(!exact(value,["items","hasMore"])||!Array.isArray(value.items)||value.items.length>25||typeof value.hasMore!=="boolean"||value.hasMore&&value.items.length!==25)return false;
    const ids=new Set();let previous=Infinity;
    for(const row of value.items){
        if(!exact(row,["id","purchasedUtc","kind","nominalRial","payableRial","discountBasisPoints","state","initialProof"])||
            !validId(row.id)||!validDate(row.purchasedUtc)||Date.parse(row.purchasedUtc)>previous||!["credit","preorder"].includes(row.kind)||
            !money(row.nominalRial)||!money(row.payableRial)||BigInt(row.nominalRial)<=0n||BigInt(row.payableRial)>BigInt(row.nominalRial)||
            !Number.isInteger(row.discountBasisPoints)||row.discountBasisPoints<0||row.discountBasisPoints>10000||!Object.hasOwn(statusNames,row.state)||
            (BigInt(row.nominalRial)*BigInt(10000-row.discountBasisPoints)+5000n)/10000n!==BigInt(row.payableRial)||typeof row.initialProof!=="boolean"||row.initialProof&&(row.state!=="received"||row.payableRial==="0"&&row.discountBasisPoints!==10000)||ids.has(row.id.toLowerCase()))return false;
        ids.add(row.id.toLowerCase());previous=Date.parse(row.purchasedUtc);
    }
    return true;
}
function el(tag,text){const node=document.createElement(tag);if(text!==undefined)node.textContent=text;return node;}
export function mountCustomerInitialPurchases(account){
    if(document.body.dataset.customerInitialPurchases!=="true"||!account||account.id!=="portal-customer-account"||account.querySelector("[data-customer-initial-purchases-panel]"))return null;
    const panel=el("section"),title=el("h3","خریدهای اولیه من"),button=el("button","نمایش یا تازه‌سازی خریدها"),status=el("p"),recent=el("ul");
    panel.dataset.customerInitialPurchasesPanel="true";panel.hidden=true;title.id="customer-initial-purchases-title";panel.setAttribute("aria-labelledby",title.id);
    button.type="button";button.className="secondary";button.disabled=true;status.setAttribute("role","status");status.setAttribute("aria-live","polite");recent.setAttribute("aria-label","فهرست خریدهای اولیه");
    panel.append(title,el("p","فقط خرید اولیه‌ای که پرداخت‌کنندهٔ آن شما هستید. این مبلغ، فاکتور نهایی، مانده پس از برگشت یا مبلغ تسویه نیست."),button,status,recent);
    // Place initial-purchases before the history/notice pair; asynchronous module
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
        empty();const ticket=revision,currentProof=proof,abort=new AbortController();controller=abort;button.disabled=true;status.textContent="در حال خواندن خریدها…";
        const current=()=>!disposed&&revision===ticket&&controller===abort&&proof===currentProof&&!account.hidden&&!document.hidden;
        const get=path=>fetch(api+path,{...options,signal:abort.signal});
        async function same(){const r=await get("/sessions");return current()&&r.status===200&&!r.redirected&&sessionStamp(await r.json())===currentProof&&current();}
        try{
            if(!await same()){if(current())block("نشست تغییر کرده یا تأیید نشد؛ صفحه را بازخوانی کنید.");return;}
            const r=await get("/initial-purchases");if(!current())return;
            if([401,403].includes(r.status)){block("دسترسی به خریدها تأیید نشد؛ صفحه را بازخوانی کنید.");return;}
            if(r.status===503){status.textContent="خریدها فعلاً در دسترس نیست.";return;}
            if(r.status!==200||r.redirected)throw Error();
            const value=await r.json();if(!current())return;if(!validInitialPurchases(value))throw Error();
            if(!await same()){if(current())block("نشست تغییر کرده یا تأیید نشد؛ صفحه را بازخوانی کنید.");return;}
            if(!current())return;
            recent.replaceChildren(...value.items.map(row=>{
                const li=el("li"),reference=el("bdi",row.id),time=el("time",stamp.format(new Date(row.purchasedUtc)));
                reference.dir="ltr";li.style.overflowWrap="anywhere";time.dateTime=row.purchasedUtc;
                const proof=row.state==="received"?(row.initialProof?(row.payableRial==="0"?" · اثبات خرید بدون مبلغ قابل پرداخت ثبت شده":" · مدرک مالی اولیه موجود است"):" · مدرک اولیه کافی نیست"):"";
                li.append(el("strong",row.kind==="credit"?"اعتبار خرید":"پیش‌سفارش")," · ",time,el("br"),statusNames[row.state]+proof,el("br"),
                    "مبلغ اسمی اولیه: ",amountNode(row.nominalRial),el("br"),"مبلغ قابل پرداخت اولیه: ",amountNode(row.payableRial),el("br"),
                    "تخفیف ثبت‌شده: "+number.format(row.discountBasisPoints/100)+"٪",el("br"),"شناسه خرید: ",reference);
                return li;
            }));
            status.textContent=value.items.length?"تعداد خریدهای نمایش‌داده‌شده: "+number.format(value.items.length)+(value.hasMore?"؛ فقط ۲۵ مورد اخیر.":""):"خرید اولیه‌ای برای نمایش ثبت نشده است.";

        }catch(e){if(current()&&e?.name!=="AbortError")status.textContent="دریافت خریدها ممکن نشد؛ دوباره تلاش کنید.";}
        finally{if(current()){controller=null;button.disabled=false;}}
    }
    button.addEventListener("click",()=>void load());
    const observer=new MutationObserver(()=>{if(account.hidden)clear();});observer.observe(account,{attributes:true,attributeFilter:["hidden"]});
    const hidden=()=>{if(document.hidden)clear();};window.addEventListener("pagehide",clear);document.addEventListener("visibilitychange",hidden);
    return Object.freeze({confirmSession,clear,dispose(){clear();disposed=true;observer.disconnect();window.removeEventListener("pagehide",clear);document.removeEventListener("visibilitychange",hidden);panel.remove();}});
}
