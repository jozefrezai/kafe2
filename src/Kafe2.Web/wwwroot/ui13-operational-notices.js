"use strict";
// Read-only normal notice view with user-started, visible-session polling. Delivery is not unread.
const kinds=Object.freeze({
    owner:Object.freeze({onsiteIncreaseFunded:"پرداخت افزایش سفارش در محل ثبت شد"}),
    customer:Object.freeze({bookingFunded:"پرداخت رزرو ثبت شد",reservationTerminal:"وضعیت نهایی رزرو ثبت شد",invoiceIssued:"صورتحساب صادر شد",invoiceReminder:"یادآوری صورتحساب",invoiceAccepted:"صورتحساب تأیید شد"})
});
const delivery=Object.freeze({pending:"در انتظار تحویل",delivered:"تحویل ثبت شده",failed:"تحویل ناموفق"});
const routes=Object.freeze({owner:"/ui13/organization/owner",customer:"/ui13/customer"});
const stamp=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:"Asia/Tehran"});
const countFormat=new Intl.NumberFormat("fa-IR");
const request=Object.freeze({method:"GET",cache:"no-store",credentials:"same-origin",redirect:"error"});
const pollMs=20000,retryMs=Object.freeze([30000,60000]);
function validDate(value){
    if(typeof value!=="string"||value.length>40)return false;
    const m=/^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.\d{1,7})?(?:Z|[+-](\d{2}):(\d{2}))$/.exec(value);
    if(!m||m[0]!==value)return false;
    const [,ys,ms,ds,hs,mins,ss,oh,om]=m,[year,month,day,hour,minute,second]=[ys,ms,ds,hs,mins,ss].map(Number);
    const leap=year%4===0&&(year%100!==0||year%400===0),days=[31,leap?29:28,31,30,31,30,31,31,30,31,30,31];
    if(year<1||month<1||month>12||day<1||day>days[month-1]||hour>23||minute>59||second>59)return false;
    if(oh!==undefined&&(Number(oh)>14||Number(om)>59||(Number(oh)===14&&Number(om)!==0)))return false;
    return Number.isFinite(Date.parse(value));
}
function ticks(value){
    const frac=/\.(\d{1,7})(?=Z|[+-]\d{2}:\d{2}$)/.exec(value)?.[1]??"";
    return BigInt(Date.parse(value))*10000n+BigInt(frac.padEnd(7,"0").slice(3));
}
const matchingAccount=(role,account)=>role==="owner"
    ?account.id==="portal-account"&&document.body.dataset.role==="owner"
    :role==="customer"&&account.id==="portal-customer-account"&&!document.body.dataset.role;
const exact=(value,keys)=>value!==null&&typeof value==="object"&&!Array.isArray(value)&&Object.keys(value).length===keys.length&&keys.every(k=>Object.hasOwn(value,k));
function sessionStamp(payload){
    if(!payload||!Array.isArray(payload.sessions)||!validDate(payload.lastSuccessfulLoginUtc)||!payload.sessions.every(s=>s&&typeof s.isCurrent==="boolean"))return null;
    const current=payload.sessions.filter(s=>s.isCurrent);
    if(current.length!==1||!validDate(current[0].issuedUtc)||!validDate(current[0].expiresUtc)||ticks(current[0].expiresUtc)<=ticks(current[0].issuedUtc))return null;
    // Compare only the current session's non-secret timestamps before/after each manual read.
    // This is a conservative browser freshness check, not an authorization identity or token.
    return JSON.stringify([current[0].issuedUtc,current[0].expiresUtc,payload.lastSuccessfulLoginUtc]);
}
function validPayload(payload,role){
    if(!exact(payload,["returnedCount","hasMore","notices"])||!Number.isSafeInteger(payload.returnedCount)||payload.returnedCount<0||payload.returnedCount>100||typeof payload.hasMore!=="boolean"||!Array.isArray(payload.notices)||payload.notices.length!==payload.returnedCount||payload.hasMore&&payload.returnedCount!==100)return false;
    let previous=null;
    for(const n of payload.notices){
        if(!exact(n,["kind","dueUtc","deliveryState"])||typeof n.kind!=="string"||!Object.hasOwn(kinds[role],n.kind)||typeof n.deliveryState!=="string"||!Object.hasOwn(delivery,n.deliveryState)||!validDate(n.dueUtc))return false;
        const due=ticks(n.dueUtc);if(previous!==null&&due>previous)return false;previous=due;
    }
    return true;
}
function el(tag,text){const node=document.createElement(tag);if(text!==undefined)node.textContent=text;return node;}
export function mountOperationalNotices(role,account,fetcher=window.fetch.bind(window)){
    if(!Object.hasOwn(routes,role)||!(account instanceof HTMLElement)||!matchingAccount(role,account)||account.querySelector("[data-operational-notices-panel]"))return null;
    const uid="operational-notices-"+role,panel=el("section"),title=el("h3","اعلان‌های عملیاتی"),toggle=el("button","نمایش و به‌روزرسانی اعلان‌ها"),stop=el("button","توقف به‌روزرسانی خودکار"),status=el("p"),list=el("ul");
    panel.dataset.operationalNoticesPanel="true";panel.hidden=true;panel.setAttribute("aria-labelledby",uid+"-title");title.id=uid+"-title";
    toggle.type="button";toggle.className="secondary";toggle.dataset.noticeRefresh="true";stop.type="button";stop.className="secondary";stop.dataset.noticeStop="true";stop.hidden=true;toggle.setAttribute("aria-controls",uid+"-list");toggle.disabled=true;list.id=uid+"-list";list.hidden=true;
    status.setAttribute("role","status");status.setAttribute("aria-live","polite");
    const hint=el("p","وضعیت تحویل، وضعیت خوانده‌شدن اعلان نیست. فقط موارد اخیر نمایش داده می‌شوند. پس از نمایش، تا زمانی که صفحه فعال است هر ۲۰ ثانیه بازخوانی می‌شود.");panel.append(title,hint,toggle,stop,status,list);account.append(panel);
    let revision=0,proof=null,controller=null,disposed=false,timer=null,polling=false,failures=0;
    const visible=()=>matchingAccount(role,account)&&account.isConnected&&panel.isConnected&&!account.hidden&&!panel.hidden&&!document.hidden;
    function cancelTimer(){if(timer!==null){window.clearTimeout(timer);timer=null;}}
    function stopPolling(){polling=false;failures=0;cancelTimer();stop.hidden=true;}
    function schedule(delay){cancelTimer();if(polling&&!disposed&&proof!==null&&visible())timer=window.setTimeout(()=>{timer=null;void refresh();},delay);}
    function retry(){if(!polling)return null;if(failures>=retryMs.length){stopPolling();return null;}return retryMs[failures++];}
    function resetContent(){cancelTimer();revision++;controller?.abort();controller=null;list.replaceChildren();list.hidden=true;status.textContent="";toggle.textContent="نمایش و به‌روزرسانی اعلان‌ها";toggle.disabled=true;}
    function clear(){stopPolling();resetContent();proof=null;panel.hidden=true;}
    function confirmed(payload){clear();if(disposed||!matchingAccount(role,account)||!account.isConnected||!panel.isConnected||account.hidden||document.hidden)return false;const value=sessionStamp(payload);if(value===null)return false;proof=value;panel.hidden=false;toggle.disabled=false;return true;}
    function stale(message){stopPolling();resetContent();proof=null;panel.hidden=!matchingAccount(role,account)||account.hidden||document.hidden;status.textContent=message;}
    async function refresh(){
        if(disposed||proof===null||!visible()){clear();return;}
        resetContent();const generation=revision,currentProof=proof,abort=new AbortController();controller=abort;
        const current=()=>!disposed&&revision===generation&&controller===abort&&proof===currentProof&&visible();
        const get=path=>fetcher(routes[role]+path,{...request,signal:abort.signal});
        const sameSession=async()=>{
            const response=await get("/sessions");if(!current())return false;
            if(response.status!==200||response.redirected)return false;
            const data=await response.json();return current()&&sessionStamp(data)===currentProof;
        };
        panel.hidden=false;status.textContent="در حال دریافت اعلان‌ها…";let next=null;
        try{
            if(!await sameSession()){if(current())stale("نشست تغییر کرده یا تأیید نشد. صفحه را بازخوانی کنید.");return;}
            const response=await get("/notifications");if(!current())return;
            if(response.status===401||response.status===403){stale("نشست یا دسترسی تأیید نشد. صفحه را بازخوانی کنید.");return;}
            if(response.status===503){next=retry();status.textContent="اعلان‌های عملیاتی فعلاً در دسترس نیستند."+(next===null?" به‌روزرسانی خودکار متوقف شد.":" تلاش دوباره به‌صورت خودکار انجام می‌شود.");return;}
            if(response.status!==200||response.redirected)throw Error();
            const data=await response.json();if(!current())return;
            if(!validPayload(data,role))throw Error();
            if(!await sameSession()){if(current())stale("نشست تغییر کرده یا تأیید نشد. صفحه را بازخوانی کنید.");return;}
            if(!current())return;
            list.replaceChildren(...data.notices.map(n=>{
                const li=el("li"),time=el("time",stamp.format(new Date(n.dueUtc)));time.dateTime=n.dueUtc;
                li.append(el("span",kinds[role][n.kind]),document.createTextNode(" · "),time,document.createTextNode(" · وضعیت تحویل: "+delivery[n.deliveryState]));return li;
            }));
            list.hidden=data.returnedCount===0;
            status.textContent=data.returnedCount===0?"اعلان عملیاتی برای نمایش ثبت نشده است.":"تعداد موارد نمایش‌داده‌شده: "+countFormat.format(data.returnedCount)+(data.hasMore?". فقط ۱۰۰ مورد اخیر نمایش داده شده‌اند.":".");
            toggle.textContent="بازخوانی اعلان‌ها";failures=0;next=pollMs;
        }catch(e){if(current()){stopPolling();status.textContent="دریافت اعلان‌ها ممکن نشد. دوباره تلاش کنید.";}}
        finally{if(current()){controller=null;toggle.disabled=false;if(next!==null)schedule(next);}}
    }
    toggle.addEventListener("click",()=>{if(proof===null||disposed||!visible())return;polling=true;failures=0;stop.hidden=false;void refresh();});
    stop.addEventListener("click",()=>{stopPolling();resetContent();if(proof!==null&&!disposed&&visible()){toggle.disabled=false;status.textContent="به‌روزرسانی خودکار متوقف شد.";}});
    const observer=new MutationObserver(()=>{if(account.hidden||!matchingAccount(role,account))clear();});observer.observe(account,{attributes:true,attributeFilter:["hidden"]});
    observer.observe(document.body,{attributes:true,attributeFilter:["data-role"]});
    const suspend=()=>clear();const visibility=()=>{if(document.hidden)suspend();};
    window.addEventListener("pagehide",suspend);document.addEventListener("visibilitychange",visibility);
    return Object.freeze({confirmSession:confirmed,clear,dispose(){clear();disposed=true;observer.disconnect();window.removeEventListener("pagehide",suspend);document.removeEventListener("visibilitychange",visibility);panel.remove();}});
}
