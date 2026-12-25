"use strict";
const api="/ui13/organization/owner",options=Object.freeze({method:"GET",cache:"no-store",credentials:"same-origin",redirect:"error"});
const exact=(v,k)=>v!==null&&typeof v==="object"&&!Array.isArray(v)&&Object.keys(v).length===k.length&&k.every(x=>Object.hasOwn(v,x));
const id=v=>typeof v==="string"&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(v)&&!/^[0-]+$/.test(v);
const number=new Intl.NumberFormat("fa-IR"),dayMs=86400000,views=["day","week","month"];
function validDate(value){
    if(typeof value!=="string")return false;
    const m=/^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.\d{1,7})?Z$/.exec(value);
    if(!m||m[0]!==value)return false;
    const [y,mo,d,h,mi,s]=m.slice(1).map(Number),leap=y%4===0&&(y%100===0?y%400===0:true);
    const days=[31,leap?29:28,31,30,31,30,31,31,30,31,30,31];
    return y>0&&mo>=1&&mo<=12&&d>=1&&d<=days[mo-1]&&h<24&&mi<60&&s<60&&Number.isFinite(Date.parse(value));
}
const dateOnly=v=>typeof v==="string"&&validDate(v+"T00:00:00Z");
const dateValue=v=>dateOnly(v)?Date.parse(v+"T00:00:00Z"):NaN;
const isoDay=v=>new Date(v).toISOString().slice(0,10);
const sessionDate=v=>typeof v==="string"&&validDate(v.replace(/\+00:00$/,"Z"));
function sessionStamp(payload){
    if(!payload||!sessionDate(payload.lastSuccessfulLoginUtc)||!Array.isArray(payload.sessions)||!payload.sessions.every(s=>s&&typeof s.isCurrent==="boolean"))return null;
    const current=payload.sessions.filter(s=>s.isCurrent);
    return current.length===1&&sessionDate(current[0].issuedUtc)&&sessionDate(current[0].expiresUtc)&&Date.parse(current[0].expiresUtc)>Date.parse(current[0].issuedUtc)
        ?JSON.stringify([current[0].issuedUtc,current[0].expiresUtc,payload.lastSuccessfulLoginUtc]):null;
}
const seatLabel=v=>v===null||typeof v==="string"&&v.length>0&&v.length<=80&&v===v.trim()&&!/[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069\ufeff]/.test(v);
const persianParts=new Intl.DateTimeFormat("en",{calendar:"persian",numberingSystem:"latn",year:"numeric",month:"numeric",day:"numeric",timeZone:"UTC"});
const persianDay=new Intl.DateTimeFormat("fa-IR",{calendar:"persian",weekday:"long",year:"numeric",month:"long",day:"numeric",timeZone:"UTC"});
const parts=(format,value)=>Object.fromEntries(format.formatToParts(new Date(value)).map(p=>[p.type,p.value]));
function expectedPeriod(view,anchor){
    if(!views.includes(view)||!dateOnly(anchor))return null;
    const a=dateValue(anchor);let from=a,until=a+dayMs;
    if(view==="week"){
        from=a-((new Date(a).getUTCDay()+1)%7)*dayMs;until=from+7*dayMs;
    }else if(view==="month"){
        const p=parts(persianParts,a),n=Number(p.day);
        if(!Number.isInteger(n)||n<1||n>31)return null;
        from=a-(n-1)*dayMs;until=NaN;
        if(parts(persianParts,from).day!=="1")return null;
        for(let length=29;length<=31;length++){
            const next=from+length*dayMs,q=parts(persianParts,next);
            if(q.day==="1"&&(q.month!==p.month||q.year!==p.year)){until=next;break;}
        }
        if(!Number.isFinite(until)||a<from||a>=until)return null;
    }
    return dateOnly(isoDay(from))&&dateOnly(isoDay(until))?{from,until}:null;
}
function localClock(zone){
    if(typeof zone!=="string"||zone.length<1||zone.length>100)return null;
    try{
        const local=new Intl.DateTimeFormat("en",{calendar:"gregory",numberingSystem:"latn",year:"numeric",month:"2-digit",day:"2-digit",hour:"2-digit",minute:"2-digit",second:"2-digit",hourCycle:"h23",timeZone:zone});
        const display=new Intl.DateTimeFormat("fa-IR",{calendar:"persian",dateStyle:"short",timeStyle:"short",timeZone:zone});
        const localDay=value=>{const p=parts(local,value);return [p.year.padStart(4,"0"),p.month,p.day].join("-");};
        const midnight=value=>{const p=parts(local,value);return p.hour==="00"&&p.minute==="00"&&p.second==="00"&&value%1000===0;};
        return {localDay,midnight,display};
    }catch{return null;}
}
function validateReadRows(data,clock,readFrom,readUntil){
    if(!validDate(data.fromUtc)||!validDate(data.untilUtc)||!Array.isArray(data.items)||data.items.length>25||typeof data.truncated!=="boolean")return false;
    const from=Date.parse(data.fromUtc),until=Date.parse(data.untilUtc);
    const noFraction=v=>!v.includes(".")||/\.0{1,7}Z$/.test(v);
    if(until<=from||!noFraction(data.fromUtc)||!noFraction(data.untilUtc)||!clock.midnight(from)||!clock.midnight(until)||clock.localDay(from)!==readFrom||clock.localDay(until)!==readUntil||clock.localDay(until-1)!==isoDay(dateValue(readUntil)-dayMs))return false;
    const periodDays=(dateValue(readUntil)-dateValue(readFrom))/dayMs;
    if(periodDays<1||periodDays>32||until-from<periodDays*20*3600000||until-from>periodDays*28*3600000)return false;
    const seen=new Set();let previous=-Infinity;
    for(const row of data.items){
        if(!exact(row,["id","currentSeatLabel","party","startsUtc","visitEndsUtc","state"])||!id(row.id)||seen.has(row.id.toLowerCase())||!seatLabel(row.currentSeatLabel)||
            !Number.isSafeInteger(row.party)||row.party<1||row.party>100||!validDate(row.startsUtc)||!validDate(row.visitEndsUtc)||!["confirmed","arrived"].includes(row.state))return false;
        const start=Date.parse(row.startsUtc),end=Date.parse(row.visitEndsUtc),local=clock.localDay(start);
        if(start<from||start>=until||start<previous||end<=start||local<readFrom||local>=readUntil)return false;
        previous=start;seen.add(row.id.toLowerCase());
    }
    return true;
}
const sameBranch=(value,branch)=>id(value)&&id(branch)&&value.toLowerCase()===branch.toLowerCase();
function validateToday(data,branch){
    if(!exact(data,["branchId","localDay","timeZone","fromUtc","untilUtc","items","truncated"])||!sameBranch(data.branchId,branch)||!dateOnly(data.localDay))return null;
    const clock=localClock(data.timeZone),next=isoDay(dateValue(data.localDay)+dayMs);
    if(!clock||!dateOnly(next)||!validateReadRows(data,clock,data.localDay,next))return null;
    return {today:data.localDay,zone:data.timeZone,clock};
}
function validAnchor(authority,anchor){
    return dateOnly(anchor)&&dateValue(anchor)>=dateValue(authority.today)&&dateValue(anchor)<=dateValue(authority.today)+31*dayMs;
}
function validateCalendar(data,branch,view,anchor,authority){
    if(!exact(data,["branchId","view","anchorLocalDate","todayLocalDate","timeZone","requestedFromLocal","requestedUntilLocal","readableFromLocal","readableUntilLocal","fromUtc","untilUtc","items","truncated"])||
        !sameBranch(data.branchId,branch)||data.view!==view||data.anchorLocalDate!==anchor||data.todayLocalDate!==authority.today||data.timeZone!==authority.zone||!validAnchor(authority,anchor))return null;
    const period=expectedPeriod(view,anchor);if(!period)return null;
    const readFrom=Math.max(period.from,dateValue(authority.today)),readUntil=Math.min(period.until,dateValue(authority.today)+32*dayMs);
    if(readFrom>=readUntil||data.requestedFromLocal!==isoDay(period.from)||data.requestedUntilLocal!==isoDay(period.until)||data.readableFromLocal!==isoDay(readFrom)||data.readableUntilLocal!==isoDay(readUntil)||
        !validateReadRows(data,authority.clock,data.readableFromLocal,data.readableUntilLocal))return null;
    return {...period,readFrom,readUntil};
}
function el(tag,text){const node=document.createElement(tag);if(text!==undefined)node.textContent=text;return node;}
const viewLabel={day:"روزانه",week:"هفتگی",month:"ماهانه"};
export function makeOwnerReservationCalendar(info,branch){
    const details=el("details"),mode=el("div"),dateLabel=el("label","تاریخ انتخابی شعبه (شمسی)"),dateInput=el("select"),load=el("button","خواندن یا تازه‌سازی تقویم"),status=el("p"),periodText=el("p"),days=el("ol");
    details.dataset.ownerReservationCalendarView="true";mode.className="owner-calendar-modes";mode.setAttribute("role","group");mode.setAttribute("aria-label","نوع نمای تقویم رزرو");
    dateInput.disabled=true;dateLabel.append(dateInput);
    load.type="button";load.className="secondary";status.setAttribute("role","status");status.setAttribute("aria-live","polite");
    days.className="owner-calendar-days";days.setAttribute("aria-label","روزهای تقویم رزروهای قطعی");
    details.append(el("summary","تقویم رزروهای قطعی"),el("p","فقط رزروهای قطعی یا حضور ثبت‌شده با مدرک تأیید اولیه؛ نمایش این تقویم به معنی وضعیت آزاد یا اشغال میز نیست."),mode,dateLabel,load,status,periodText,days);
    const endpoint=api+"/branches/"+encodeURIComponent(branch),branchText=info.textContent,account=document.getElementById("portal-account");
    let view="week",authority=null,revision=0,controller=null,disposed=false,blocked=false;
    function identity(){return !disposed&&details.isConnected&&document.body.dataset.role==="owner"&&document.body.dataset.ownerReservationCalendar==="true"&&info.textContent===branchText&&account&&document.getElementById("portal-account")===account&&account.hidden===false;}
    const context=()=>!blocked&&identity()&&details.open&&!document.hidden;
    function clear(dropDate=false){
        revision++;controller?.abort();controller=null;days.replaceChildren();delete days.dataset.calendarView;periodText.textContent="";status.textContent="";load.disabled=blocked;
        if(dropDate){authority=null;dateInput.replaceChildren();dateInput.value="";dateInput.disabled=true;}
    }
    function block(message){clear(true);blocked=true;load.disabled=true;status.textContent=message;}
    const controls=views.map(value=>{
        const button=el("button",viewLabel[value]);button.type="button";button.className="secondary";button.setAttribute("aria-pressed",String(value===view));
        button.addEventListener("click",()=>{
            if(!context()||value===view)return;
            clear();view=value;for(const entry of controls)entry.button.setAttribute("aria-pressed",String(entry.value===view));
        });
        mode.append(button);return {value,button};
    });
    function updateDate(){
        clear();
        status.textContent=authority&&validAnchor(authority,dateInput.value)?"برای نمایش تاریخ انتخابی، تقویم را بخوانید.":"تاریخ معتبر در بازهٔ قابل خواندن انتخاب کنید.";
    }
    dateInput.addEventListener("change",updateDate);
    const invalidate=()=>block("نشست تغییر کرده؛ دوباره وارد شوید.");
    const hidden=()=>{if(document.hidden)clear(true);};
    const pageHidden=()=>clear(true);
    function render(value,period,scope){
        const fmt=value=>{const t=el("time",scope.clock.display.format(new Date(value)));t.dateTime=value;return t;};
        const byDay=new Map();for(const row of value.items){const key=scope.clock.localDay(Date.parse(row.startsUtc));if(!byDay.has(key))byDay.set(key,[]);byDay.get(key).push(row);}
        const cards=[];
        for(let day=period.from;day<period.until;day+=dayMs){
            const key=isoDay(day),cell=el("li"),heading=el("h4",persianDay.format(new Date(day))),readable=day>=period.readFrom&&day<period.readUntil;
            cell.dataset.calendarDay=readable?"readable":"outside";cell.append(heading);
            if(!readable)cell.append(el("p","خارج از بازهٔ قابل نمایش"));
            else{
                const rows=byDay.get(key)??[];
                if(value.truncated)cell.append(el("p","این بازه کامل بررسی نشده است؛ تعداد رزروهای این روز ممکن است بیشتر باشد."));
                else if(!rows.length)cell.append(el("p","رزرو قطعی قابل نمایش برای این روز گزارش نشده است."));
                if(rows.length){
                    const list=el("ul");list.setAttribute("aria-label","رزروهای نمایش‌داده‌شدهٔ این روز");
                    for(const row of rows){
                        const li=el("li"),state=el("strong",row.state==="confirmed"?"قطعی":"حضور ثبت شد"),seat=el("bdi",row.currentSeatLabel??"در دسترس نیست"),reference=el("bdi",row.id);
                        li.dataset.ownerCalendarState=row.state;
                        li.append(state," · "+number.format(row.party)+" نفر",el("br"),"شروع: ",fmt(row.startsUtc),el("br"),"پایان مراجعه: ",fmt(row.visitEndsUtc),el("br"),"نام فعلی میز: ",seat,el("br"),"شناسه رزرو: ",reference);list.append(li);
                    }
                    cell.append(list);
                }
            }
            cards.push(cell);
        }
        if(view==="month")cards[0].style.gridColumnStart=String((new Date(period.from).getUTCDay()+1)%7+1);
        days.dataset.calendarView=view;days.replaceChildren(...cards);
        periodText.textContent="بازهٔ نمایش: "+persianDay.format(new Date(period.from))+" تا "+persianDay.format(new Date(period.until-dayMs))+"؛ بازهٔ قابل خواندن: "+persianDay.format(new Date(period.readFrom))+" تا "+persianDay.format(new Date(period.readUntil-dayMs));
        status.textContent="تعداد موارد نمایش‌داده‌شده: "+number.format(value.items.length)+(value.truncated?"؛ بررسی بازه به ۲۵ مورد اول محدود شده و کامل نیست.":"");
    }
    async function read(){
        if(!context()||load.disabled)return;
        const requestedView=view,selected=authority?dateInput.value:null;
        if(authority&&!validAnchor(authority,selected)){clear();status.textContent="تاریخ معتبر در بازهٔ قابل خواندن انتخاب کنید.";return;}
        clear();const ticket=revision,abort=new AbortController();controller=abort;load.disabled=true;status.textContent="در حال خواندن تقویم رزروها…";
        const current=()=>ticket===revision&&controller===abort&&context(),get=path=>fetch(path,{...options,signal:abort.signal});
        async function stamp(){const r=await get(api+"/sessions");if(!current()||r.status!==200||r.redirected)return null;return sessionStamp(await r.json());}
        function statusError(r){
            if([401,403,404].includes(r.status)){block("دسترسی به تقویم این شعبه تأیید نشد؛ شعبه را دوباره انتخاب کنید.");return true;}
            if(r.status===503){clear(true);status.textContent="تقویم رزروها فعلاً در دسترس نیست.";return true;}
            return false;
        }
        try{
            const before=await stamp();if(!current())return;
            if(before===null){block("نشست تأیید نشد؛ شعبه را دوباره انتخاب کنید.");return;}
            if(authority&&authority.stamp!==before){block("نشست تغییر کرد؛ شعبه را دوباره انتخاب کنید.");return;}
            let scope=authority;
            if(!scope){
                const today=await get(endpoint+"/today-reservations");if(!current())return;if(statusError(today))return;
                if(today.status!==200||today.redirected)throw Error();
                const day=await today.json();if(!current())return;scope=validateToday(day,branch);if(!scope)throw Error();
            }
            const anchor=selected??scope.today;
            const query=new URLSearchParams({view:requestedView,date:anchor});
            const r=await get(endpoint+"/reservation-calendar?"+query);if(!current())return;if(statusError(r))return;
            if(r.status!==200||r.redirected)throw Error();
            const value=await r.json();if(!current())return;const period=validateCalendar(value,branch,requestedView,anchor,scope);if(!period)throw Error();
            if(await stamp()!==before){if(current())block("نشست تغییر کرد؛ شعبه را دوباره انتخاب کنید.");return;}
            if(!current())return;
            if(!authority){
                dateInput.replaceChildren(...Array.from({length:32},(_,i)=>{
                    const day=dateValue(scope.today)+i*dayMs,option=el("option",persianDay.format(new Date(day)));option.value=isoDay(day);return option;
                }));
            }
            authority={...scope,stamp:before};dateInput.disabled=false;dateInput.value=anchor;render(value,period,scope);
        }catch(e){if(current()&&e?.name!=="AbortError"){clear(true);status.textContent="دریافت تقویم رزروها ممکن نشد؛ دوباره تلاش کنید.";}}
        finally{if(current()){controller=null;load.disabled=false;}}
    }
    load.addEventListener("click",()=>void read());details.addEventListener("toggle",()=>{if(!details.open)clear(true);});
    const sessionButtons=[document.getElementById("portal-logout"),document.getElementById("portal-revoke")].filter(Boolean);
    sessionButtons.forEach(node=>node.addEventListener("click",invalidate,{capture:true}));
    window.addEventListener("pagehide",pageHidden);document.addEventListener("visibilitychange",hidden);
    const observer=new MutationObserver(()=>{if(!identity())block("نشست یا شعبه تغییر کرده؛ شعبه را دوباره انتخاب کنید.");});
    observer.observe(document.body,{attributes:true,attributeFilter:["data-role","data-owner-reservation-calendar"]});
    if(account)observer.observe(account,{attributes:true,attributeFilter:["hidden"]});
    observer.observe(info,{childList:true,subtree:true,characterData:true});
    return {details,dispose(){disposed=true;observer.disconnect();clear(true);sessionButtons.forEach(node=>node.removeEventListener("click",invalidate,{capture:true}));window.removeEventListener("pagehide",pageHidden);document.removeEventListener("visibilitychange",hidden);}};
}
