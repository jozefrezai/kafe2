"use strict";
const api="/ui13/organization/owner",options=Object.freeze({method:"GET",cache:"no-store",credentials:"same-origin",redirect:"error"});
const exact=(v,k)=>v!==null&&typeof v==="object"&&!Array.isArray(v)&&Object.keys(v).length===k.length&&k.every(x=>Object.hasOwn(v,x));
const id=v=>typeof v==="string"&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(v)&&!/^[0-]+$/.test(v);
const number=new Intl.NumberFormat("fa-IR");
const snapshotDay=new Intl.DateTimeFormat("fa-IR",{calendar:"persian",weekday:"long",year:"numeric",month:"long",day:"numeric",timeZone:"UTC"});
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
const seatLabel=value=>value===null||typeof value==="string"&&value.length>0&&value.length<=80&&value===value.trim()&&!/[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069\ufeff]/.test(value);
function validate(data,branch){
    if(!exact(data,["branchId","localDay","timeZone","fromUtc","untilUtc","items","truncated"])||!id(data.branchId)||data.branchId.toLowerCase()!==branch.toLowerCase()||
        typeof data.localDay!=="string"||!validDate(data.localDay+"T00:00:00Z")||typeof data.timeZone!=="string"||data.timeZone.length>100||
        !validDate(data.fromUtc)||!validDate(data.untilUtc)||!Array.isArray(data.items)||data.items.length>25||typeof data.truncated!=="boolean")return null;
    const from=Date.parse(data.fromUtc),until=Date.parse(data.untilUtc);
    if(until-from<20*3600000||until-from>28*3600000)return null;
    let local,display;
    try{
        local=new Intl.DateTimeFormat("en",{calendar:"gregory",numberingSystem:"latn",year:"numeric",month:"2-digit",day:"2-digit",hour:"2-digit",minute:"2-digit",second:"2-digit",hourCycle:"h23",timeZone:data.timeZone});
        display=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:data.timeZone});
    }catch{return null;}
    const parts=value=>Object.fromEntries(local.formatToParts(new Date(value)).map(p=>[p.type,p.value]));
    const day=value=>{const p=parts(value);return [p.year.padStart(4,"0"),p.month,p.day].join("-");};
    const midnight=value=>{const p=parts(value);return p.hour==="00"&&p.minute==="00"&&p.second==="00"&&value%1000===0;};
    if(!midnight(from)||!midnight(until)||day(from)!==data.localDay||day(until-1)!==data.localDay||day(until)===data.localDay)return null;
    const seen=new Set();let previous=-Infinity;
    for(const row of data.items){
        if(!exact(row,["id","currentSeatLabel","party","startsUtc","visitEndsUtc","state"])||!id(row.id)||seen.has(row.id.toLowerCase())||!seatLabel(row.currentSeatLabel)||
            !Number.isSafeInteger(row.party)||row.party<1||row.party>100||!validDate(row.startsUtc)||!validDate(row.visitEndsUtc)||
            !["confirmed","arrived"].includes(row.state))return null;
        const start=Date.parse(row.startsUtc),end=Date.parse(row.visitEndsUtc);
        if(start<from||start>=until||start<previous||end<=start||day(start)!==data.localDay)return null;
        previous=start;seen.add(row.id.toLowerCase());
    }
    return display;
}
function el(tag,text){const node=document.createElement(tag);if(text!==undefined)node.textContent=text;return node;}
export function makeOwnerTodayReservations(info,branch){
    const details=el("details"),button=el("button","نمایش یا تازه‌سازی رزروهای امروز"),status=el("p"),list=el("ul");
    details.dataset.ownerTodayReservationsView="true";button.type="button";button.className="secondary";status.setAttribute("role","status");status.setAttribute("aria-live","polite");list.setAttribute("aria-label","رزروهای قطعی امروز این شعبه");
    const mode=el("div"),viewButtons=[["list",el("button","فهرست")],["card",el("button","کارت")],["timeline",el("button","خط زمان")]];
    mode.className="owner-today-view-switch";mode.setAttribute("role","group");mode.setAttribute("aria-label","نمای رزروهای امروز");
    function setView(view){
        list.dataset.ownerTodayView=view;
        for(const [value,control] of viewButtons)control.setAttribute("aria-pressed",String(value===view));
    }
    for(const [value,control] of viewButtons){
        control.type="button";control.className="secondary";
        control.addEventListener("click",()=>setView(value));mode.append(control);
    }
    setView("list");
    const filterLabel=el("label","فیلتر وضعیت موارد دریافت‌شده"),filter=el("select");
    filter.dataset.ownerTodayStatusFilter="true";
    for(const [value,label] of [["all","همهٔ موارد دریافت‌شده"],["confirmed","قطعی"],["arrived","حضور ثبت شد"]]){
        const option=el("option",label);option.value=value;filter.append(option);
    }
    filter.value="all";filter.disabled=true;filterLabel.append(filter);
    details.append(el("summary","رزروهای قطعی امروز"),el("p","رزروهای قطعی یا حضور ثبت‌شده با مدرک تأیید اولیه، بر اساس روز محلی همین شعبه. این فهرست فقط‌خواندنی است."),button,status,mode,filterLabel,list);
    const branchText=info.textContent,endpoint=api+"/branches/"+encodeURIComponent(branch)+"/today-reservations";
    let revision=0,controller=null,disposed=false,blocked=false,snapshot=null;
    function clear(){revision++;controller?.abort();controller=null;snapshot=null;filter.disabled=true;filter.value="all";list.replaceChildren();status.textContent="";button.disabled=blocked;}
    function block(message){clear();blocked=true;button.disabled=true;status.textContent=message;}
    const context=()=>!disposed&&!blocked&&details.isConnected&&details.open&&!document.hidden&&document.body.dataset.role==="owner"&&document.body.dataset.ownerTodayReservations==="true"&&info.textContent===branchText&&document.getElementById("portal-account")?.hidden===false;
    function applyFilter(){
        if(!snapshot||filter.disabled){filter.value="all";return;}
        if(snapshot.ticket!==revision||!context()){clear();return;}
        if(!["all","confirmed","arrived"].includes(filter.value))filter.value="all";
        let visible=0;
        for(const li of list.children){
            li.hidden=filter.value!=="all"&&li.dataset.ownerTodayState!==filter.value;
            if(!li.hidden)visible++;
        }
        status.textContent=number.format(visible)+" از "+number.format(list.children.length)+" مورد دریافت‌شده نمایش داده می‌شود. روز محلی شعبه در گزارش دریافت‌شده: "+snapshotDay.format(new Date(snapshot.localDay+"T00:00:00Z"))+".";
        if(!list.children.length)status.append(" در موارد دریافت‌شده، رزرو قطعی برای نمایش ثبت نشده است.");
        else if(!visible)status.append(" در موارد دریافت‌شده، وضعیت انتخاب‌شده یافت نشد.");
        if(snapshot.truncated)status.append(" بررسی به ۲۵ مورد اول محدود شده است؛ فهرست کامل نیست.");
    }
    filter.addEventListener("change",applyFilter);
    async function load(){
        if(!context()||button.disabled)return;
        clear();const ticket=revision,abort=new AbortController();controller=abort;button.disabled=true;status.textContent="در حال خواندن رزروها…";
        const current=()=>ticket===revision&&controller===abort&&context(),get=path=>fetch(path,{...options,signal:abort.signal});
        async function stamp(){const r=await get(api+"/sessions");if(!current()||r.status!==200||r.redirected)return null;return sessionStamp(await r.json());}
        try{
            const before=await stamp();if(!current())return;if(before===null){block("نشست تأیید نشد؛ شعبه را دوباره انتخاب کنید.");return;}
            const r=await get(endpoint);if(!current())return;
            if([401,403,404].includes(r.status)){block("دسترسی به رزروهای این شعبه تأیید نشد؛ شعبه را دوباره انتخاب کنید.");return;}
            if(r.status===503){status.textContent="رزروها فعلاً در دسترس نیستند.";return;}
            if(r.status!==200||r.redirected)throw Error();
            const value=await r.json();if(!current())return;const date=validate(value,branch);if(!date)throw Error();
            if(await stamp()!==before){if(current())block("نشست تغییر کرد؛ شعبه را دوباره انتخاب کنید.");return;}
            if(!current())return;
            const fmt=value=>{const t=el("time",date.format(new Date(value)));t.dateTime=value;return t;};
            list.replaceChildren(...value.items.map(row=>{
                const li=el("li"),reference=el("bdi",row.id),seat=el("bdi",row.currentSeatLabel??"در دسترس نیست");
                li.dataset.ownerTodayState=row.state;
                const state=el("strong",row.state==="confirmed"?"قطعی":"حضور ثبت شد");state.className="owner-today-state";
                const times=el("span");times.className="owner-today-times";
                times.append("شروع: ",fmt(row.startsUtc)," · پایان مراجعه: ",fmt(row.visitEndsUtc));
                li.append(state," · "+number.format(row.party)+" نفر",el("br"),times,el("br"),"نام فعلی میز: ",seat,el("br"),"شناسه رزرو: ",reference);
                return li;
            }));
            snapshot={ticket,truncated:value.truncated,localDay:value.localDay};filter.value="all";filter.disabled=false;applyFilter();
        }catch(e){if(current()&&e?.name!=="AbortError")status.textContent="دریافت رزروها ممکن نشد؛ دوباره تلاش کنید.";}
        finally{if(current()){controller=null;button.disabled=false;}}
    }
    button.addEventListener("click",()=>void load());details.addEventListener("toggle",()=>{if(!details.open)clear();});
    const invalidate=()=>block("نشست تغییر کرده؛ دوباره وارد شوید."),hidden=()=>{if(document.hidden)clear();};
    const sessionButtons=[document.getElementById("portal-logout"),document.getElementById("portal-revoke")].filter(Boolean);
    sessionButtons.forEach(node=>node.addEventListener("click",invalidate,{capture:true}));
    window.addEventListener("pagehide",clear);document.addEventListener("visibilitychange",hidden);
    return {details,dispose(){disposed=true;clear();sessionButtons.forEach(node=>node.removeEventListener("click",invalidate,{capture:true}));window.removeEventListener("pagehide",clear);document.removeEventListener("visibilitychange",hidden);}};
}
