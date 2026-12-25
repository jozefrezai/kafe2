const states=Object.freeze({
    0:{value:"pending",label:"در انتظار بررسی"},1:{value:"accepted",label:"تأیید شده"},
    2:{value:"rejected",label:"رد شده"},3:{value:"needs-changes",label:"نیازمند اصلاح"}
});
const reasons=Object.freeze({
    "location":"موقعیت شعبه","owner-verification":"وضعیت تأیید مالک",
    "existing-evidence":"مدارک موجود پرونده","business-information":"اطلاعات کسب‌وکار"
});
const validId=id=>typeof id==="string"&&/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(id);
function el(tag,props={},text=""){
    const node=document.createElement(tag);
    for(const [key,val] of Object.entries(props))node.setAttribute(key,val);
    if(text)node.textContent=text;
    return node;
}
const labelState=state=>states[state]?.label??"نامشخص";
function option(value,text){return el("option",{value},text);}

function mountOfferQueue(account,onUnauthorized,approved=false){
    const base="/ui13/organization/manager/admission/offers";
    const prefix=approved?"manager-approved-offer-queue":"manager-offer-queue";
    const actionLabels={approve:"تأیید پیشنهاد",reject:"رد پیشنهاد",stop:"توقف پیشنهاد"};
    const nav=el("nav",{"aria-label":approved?"پیشنهادهای تأییدشده":"بررسی تخفیف‌ها"});
    const open=el("button",{id:prefix+"-open",type:"button",class:"secondary",
        "aria-controls":prefix+"-panel","aria-expanded":"false"},approved?"پیشنهادهای تأییدشده":"پیشنهادهای در انتظار بررسی");
    const panel=el("section",{id:prefix+"-panel",hidden:"","aria-labelledby":prefix+"-title"});
    const title=el("h3",{id:prefix+"-title",tabindex:"-1"},approved?"پیشنهادهای تأییدشده و متوقف‌نشده":"پیشنهادهای تأییدشدهٔ مالک در انتظار بررسی مدیر");
    const explanation=el("p",{},approved?"توقف پیشنهاد از خرید جدید جلوگیری می‌کند. رزرو، پرداخت و استردادِ موجود تغییر نمی‌کنند.":"پیشنهاد در انتظار بررسی را تأیید یا رد کنید. رزروها و پرداخت‌های موجود تغییر نمی‌کنند.");
    const refresh=el("button",{id:prefix+"-refresh",type:"button",class:"secondary"},"به‌روزرسانی پیشنهادها");
    const status=el("p",{role:"status"});
    const queue=el("ul",{id:prefix+"-rows","aria-label":"پیشنهادهای مجاز"});
    nav.append(open);panel.append(title,explanation,refresh,status,queue);
    const date=new Intl.DateTimeFormat("fa-IR-u-ca-persian",{timeZone:"UTC",year:"numeric",month:"2-digit",day:"2-digit"});
    const number=new Intl.NumberFormat("fa-IR",{maximumFractionDigits:2});
    const clock=time=>time.slice(0,5).replace(/[0-9]/g,x=>"۰۱۲۳۴۵۶۷۸۹"[x]);
    const exact=(value,keys)=>value!==null&&typeof value==="object"&&!Array.isArray(value)&&Object.keys(value).length===keys.length&&keys.every(key=>Object.hasOwn(value,key));
    const validVersion=value=>{
        if(typeof value!=="string"||!/^[A-Za-z0-9+/]{11}=$/.test(value))return false;
        try{const bytes=atob(value);return bytes.length===8&&btoa(bytes)===value;}catch{return false;}
    };
    function validDate(value){
        if(typeof value!=="string"||!/^\d{4}-\d{2}-\d{2}$/.test(value))return false;
        const [year,month,day]=value.split("-").map(Number),leap=year%4===0&&(year%100!==0||year%400===0);
        const days=[31,leap?29:28,31,30,31,30,31,31,30,31,30,31];
        return year>0&&month>=1&&month<=12&&day>=1&&day<=days[month-1]&&Number.isFinite(Date.parse(value+"T00:00:00Z"));
    }
    function timeKey(value){
        if(typeof value!=="string")return null;
        const match=/^([01]\d|2[0-3]):([0-5]\d):([0-5]\d)(?:\.(\d{1,7}))?$/.exec(value);
        return match?match[1]+match[2]+match[3]+(match[4]||"").padEnd(7,"0"):null;
    }
    function validQueue(data){
        if(!exact(data,["offers","truncated","minimumDiscountBasisPoints"])||!Array.isArray(data.offers)||data.offers.length>100||typeof data.truncated!=="boolean"||
            data.truncated&&data.offers.length!==100||!Number.isSafeInteger(data.minimumDiscountBasisPoints)||data.minimumDiscountBasisPoints<1||data.minimumDiscountBasisPoints>10000)return false;
        const seen=new Set();
        for(const row of data.offers){
            if(!exact(row,["id","version","branchName","branchBusinessReview","branchSuspended","discountBasisPoints","firstLocalDate","lastLocalDate","startsAtLocal","endsAtLocal","quotaPerWindow"])||
                !validId(row.id)||row.id==="00000000-0000-0000-0000-000000000000"||seen.has(row.id.toLowerCase())||!validVersion(row.version)||
                typeof row.branchName!=="string"||!row.branchName.trim()||row.branchName.length>160||
                !Number.isInteger(row.branchBusinessReview)||row.branchBusinessReview<0||row.branchBusinessReview>3||typeof row.branchSuspended!=="boolean"||
                !Number.isInteger(row.discountBasisPoints)||row.discountBasisPoints<1||row.discountBasisPoints>10000||
                !Number.isInteger(row.quotaPerWindow)||row.quotaPerWindow<1||row.quotaPerWindow>2147483647||
                !validDate(row.firstLocalDate)||!validDate(row.lastLocalDate)||row.lastLocalDate<row.firstLocalDate)return false;
            const start=timeKey(row.startsAtLocal),end=timeKey(row.endsAtLocal);
            if(start===null||end===null||start===end)return false;
            seen.add(row.id.toLowerCase());
        }
        return true;
    }
    const request={cache:"no-store",credentials:"same-origin",mode:"same-origin",redirect:"error"};
    const active=()=>!account.hidden&&!document.hidden&&document.body.dataset.role==="manager";
    let version=0,actionGeneration=0,posting=false,needsRefresh=true;
    function clear(){
        version++;actionGeneration++;queue.replaceChildren();status.textContent="";
        panel.hidden=true;open.setAttribute("aria-expanded","false");
        posting=false;needsRefresh=true;refresh.disabled=false;open.disabled=false;
    }
    function hide(restoreIfBody=false){
        const focus=nav.contains(document.activeElement)||panel.contains(document.activeElement)||(restoreIfBody&&document.activeElement===document.body);
        clear();nav.remove();panel.remove();
        if(focus&&!account.hidden)account.querySelector("#portal-logout")?.focus();
    }
    function visible(v){return v===version&&active();}
    async function sync(){
        if(!active()){hide();return;}
        const v=++version;
        try{
            const r=await fetch(base+"/access",request);
            if(!visible(v))return;
            if(r.status===401){hide();onUnauthorized();return;}
            if(r.status===204){if(!nav.isConnected)account.append(nav,panel);}
            else hide();
        }catch{if(visible(v))hide();}
    }
    const scopeObserver=new MutationObserver(()=>void sync());
    scopeObserver.observe(account,{attributes:true,attributeFilter:["hidden"]});
    scopeObserver.observe(document.body,{attributes:true,attributeFilter:["data-role"]});
    document.addEventListener("visibilitychange",()=>{if(document.hidden)hide();else void sync();});
    window.addEventListener("pagehide",()=>hide());
    window.addEventListener("pageshow",event=>{if(event.persisted)void sync();});
    void sync();
    async function load(result=""){
        if(!active()||panel.hidden){hide();return;}
        const v=++version;
        needsRefresh=true;refresh.disabled=true;queue.replaceChildren();status.textContent="در حال دریافت پیشنهادها…";
        try{
            const r=await fetch(approved?base+"/approved":base,request);
            if(!visible(v))return;
            if(r.status===401){hide();onUnauthorized();return;}
            if(r.status===403){hide(true);return;}
            if(!r.ok)throw Error();
            const data=await r.json();
            if(!visible(v))return;
            if(r.status!==200||!validQueue(data))throw Error();
            for(const [index,row] of data.offers.entries()){
                const summary=number.format(row.discountBasisPoints/100)+"٪ تخفیف · ظرفیت هر سانس: "+number.format(row.quotaPerWindow);
                const dates=date.format(new Date(row.firstLocalDate+"T00:00:00Z"))+" تا "+date.format(new Date(row.lastLocalDate+"T00:00:00Z"));
                const times=clock(row.startsAtLocal)+" تا "+clock(row.endsAtLocal)+(timeKey(row.endsAtLocal)<timeKey(row.startsAtLocal)?" روز بعد":"");
                const availability=row.branchSuspended?"شعبه تعلیق است.":row.branchBusinessReview!==1?"تأیید نهایی شعبه ثبت نشده.":"";
                const li=el("li");li.append(el("strong",{},row.branchName),el("p",{},summary),el("p",{},dates+" · "+times));
                if(availability)li.append(el("p",{},availability));
                const floor=data.minimumDiscountBasisPoints;
                const publishable=row.discountBasisPoints>=floor&&row.discountBasisPoints<10000;
                if(!approved&&!publishable)li.append(el("p",{},row.discountBasisPoints===10000
                    ?"تخفیف ۱۰۰٪ ثبت شده و در انتظار بررسی است؛ تا آماده شدن رزرو رایگان قابل انتشار نیست."
                    :"این پیشنهاد کمتر از کف مجاز "+number.format(floor/100)+"٪ است."));
                for(const actionName of approved?["stop"]:publishable?["approve","reject"]:["reject"]){
                    const actionLabel=actionLabels[actionName];
                    const form=el("form",{class:"manager-offer-"+actionName+"-form","aria-label":actionLabel+" "+row.branchName});
                    const id="manager-offer-"+actionName+"-confirm-"+index;
                    const confirm=el("input",{id,type:"checkbox",required:""});
                    const submit=el("button",{type:"submit",class:"secondary",disabled:""},actionLabel);
                    confirm.addEventListener("change",()=>{submit.disabled=!confirm.checked||posting||needsRefresh||!visible(v)||panel.hidden;});
                    const label=actionName==="stop"?"تأیید می‌کنم خرید جدید با همین پیشنهاد متوقف شود.":actionName==="approve"
                        ?"تأیید می‌کنم همین پیشنهاد تأیید شود؛ شرایط انتشار شعبه و خرید جداگانه بررسی می‌شوند.":"تأیید می‌کنم که همین پیشنهاد رد شود.";
                    form.append(confirm,el("label",{for:id},label),submit);
                    form.addEventListener("submit",event=>{
                        event.preventDefault();
                        if(!visible(v)||panel.hidden||posting||needsRefresh||!confirm.checked)return;
                        void decideOffer(v,row,actionName);
                    });
                    li.append(form);
                }
                queue.append(li);
            }
            const listStatus=data.truncated?"۱۰۰ پیشنهاد با نزدیک‌ترین تاریخ پایان نمایش داده شده‌اند.":data.offers.length?"":approved?"پیشنهاد تأییدشده و متوقف‌نشده‌ای در محدودهٔ این حساب وجود ندارد.":"پیشنهاد فعالی برای بررسی در محدودهٔ این حساب وجود ندارد.";
            status.textContent=[result,listStatus].filter(Boolean).join(" ");
            needsRefresh=false;
        }catch{
            if(visible(v)){needsRefresh=true;queue.replaceChildren();status.textContent=[result,"فهرست دریافت نشد؛ دوباره تلاش کنید."].filter(Boolean).join(" ");}
        }finally{if(visible(v))refresh.disabled=false;}
    }
    async function decideOffer(v,row,actionName){
        const actionLabel=actionLabels[actionName];
        const action=++actionGeneration;
        posting=true;needsRefresh=true;refresh.disabled=true;open.disabled=true;
        for(const control of queue.querySelectorAll("input,button"))control.disabled=true;
        status.textContent="در حال ثبت "+actionLabel+"…";
        try{
            const r=await fetch(base+"/"+encodeURIComponent(row.id)+"/"+actionName,{
                ...request,method:"POST",headers:{"Content-Type":"application/json"},
                body:JSON.stringify({expectedVersion:row.version,confirm:true})
            });
            if(!visible(v))return;
            if(r.status===401){hide();onUnauthorized();return;}
            if(r.status===403){hide(true);return;}
            if(r.ok){
                const result=await r.json();
                if(!visible(v))return;
                const expected={approve:"approved",reject:"rejected",stop:"stopped"}[actionName];
                if(r.status!==200||!exact(result,["status"])||result.status!==expected)throw Error();
            }
            if(r.ok||r.status===404||r.status===409||r.status===422){
                const result=r.ok?(actionName==="stop"?"پیشنهاد برای خرید جدید متوقف شد.":actionName==="approve"
                    ?"پیشنهاد تأیید شد.":"پیشنهاد رد شد."):r.status===409
                    ?"پیشنهاد قبلاً تغییر کرده است. وضعیت تازه را بررسی کنید.":r.status===422
                    ?"درصد این پیشنهاد فعلاً قابل انتشار نیست.":"این پیشنهاد دیگر در دسترس این حساب نیست.";
                title.focus();await load(result);return;
            }
            status.textContent=actionLabel+" ثبت نشد. ابتدا فهرست را به‌روزرسانی کنید.";
        }catch{
            if(visible(v))status.textContent="نتیجه قطعی نیست. قبل از تلاش دوباره فهرست را به‌روزرسانی کنید.";
        }finally{
            if(action===actionGeneration&&!account.hidden){posting=false;refresh.disabled=false;open.disabled=false;}
        }
    }
    open.addEventListener("click",()=>{
        if(posting)return;
        if(!panel.hidden){clear();return;}
        panel.hidden=false;open.setAttribute("aria-expanded","true");title.focus();void load();
    });
    refresh.addEventListener("click",()=>{if(!posting)void load();});
}

export function mount(account,onUnauthorized){
    if(document.body.dataset.role!=="manager"||!account)return;
    mountOfferQueue(account,onUnauthorized);
    mountOfferQueue(account,onUnauthorized,true);
    void import("/ui13-manager-ratings.js").then(m=>m.mount(account,onUnauthorized)).catch(()=>{});
    void import("/ui13-manager-no-show-refunds.js").then(m=>m.mount(account,onUnauthorized)).catch(()=>{});
    void import("/ui13-manager-invoice-disputes.js").then(m=>m.mount(account,onUnauthorized)).catch(()=>{});
    void import("/ui13-manager-commission-tiers.js").then(m=>m.mount(account,onUnauthorized)).catch(()=>{});
    void import("/ui13-manager-map-readiness.js").then(m=>m.mount(account,onUnauthorized)).catch(()=>{});
    const nav=el("nav",{"aria-label":"بررسی پرونده‌ها"});
    const open=el("button",{id:"manager-admission-open",type:"button",class:"secondary",
        "aria-controls":"manager-admission-panel","aria-expanded":"false"},"پرونده‌های شعبه");
    const panel=el("section",{id:"manager-admission-panel",hidden:"","aria-labelledby":"manager-admission-title"});
    const heading=el("h3",{id:"manager-admission-title",tabindex:"-1"},"بررسی پرونده‌های شعبه");
    const refresh=el("button",{id:"manager-admission-refresh",type:"button",class:"secondary"},"به‌روزرسانی فهرست");
    const notice=el("p",{id:"manager-admission-status",role:"status"});
    const queue=el("ul",{id:"manager-admission-queue","aria-label":"شعبه‌های مجاز"});
    const detail=el("div",{id:"manager-admission-detail"});
    nav.append(open);
    panel.append(heading,refresh,notice,queue,detail);
    const base="/ui13/organization/manager/admission";
    let generation=0,scopeGeneration=0,number=0,selected=null,posting=false;
    const live=g=>g===generation&&!account.hidden&&!panel.hidden;
    function empty(){
        const restoreFocus=panel.contains(document.activeElement);
        panel.hidden=true;open.setAttribute("aria-expanded","false");
        generation++;number++;selected=null;posting=false;refresh.disabled=false;
        notice.textContent="";queue.replaceChildren();detail.replaceChildren();
        if(restoreFocus&&!account.hidden)open.focus();
    }
    function hideTools(restoreIfBody=false){
        const restoreFocus=nav.contains(document.activeElement)||panel.contains(document.activeElement)||(restoreIfBody&&document.activeElement===document.body);
        empty();nav.remove();panel.remove();
        if(restoreFocus&&!account.hidden)account.querySelector("#portal-logout")?.focus();
    }
    function sync(){
        const current=++scopeGeneration;
        if(account.hidden){hideTools();return;}
        void (async()=>{
            try{
                const r=await fetch(base+"/access",{cache:"no-store"});
                if(current!==scopeGeneration||account.hidden)return;
                if(r.status===401){onUnauthorized();return;}
                if(r.status===204){if(!nav.isConnected)account.append(nav,panel);}
                else hideTools();
            }catch{if(current===scopeGeneration&&!account.hidden)hideTools();}
        })();
    }
    new MutationObserver(sync).observe(account,{attributes:true,attributeFilter:["hidden"]});
    sync();

    function access(r,g){
        if(!live(g))return false;
        if(r.status===401){onUnauthorized();return false;}
        if(r.status===403){hideTools(true);return false;}
        return true;
    }
    async function loadQueue(g,preferred=null){
        if(!live(g))return;
        refresh.disabled=true;
        const r=await fetch(base,{cache:"no-store"});
        if(!access(r,g))return;
        if(!r.ok)throw Error();
        const data=await r.json();
        if(!live(g))return;
        if(!Array.isArray(data?.branches)||data.branches.length>100||typeof data.truncated!=="boolean"||
            (data.truncated&&data.branches.length!==100))throw Error();
        const rows=data.branches,seen=new Set();
        for(const row of rows){
            if(!validId(row?.id)||typeof row.name!=="string"||!row.name.trim()||
                !Number.isInteger(row.businessReview)||typeof row.isSuspended!=="boolean"||
                seen.has(row.id.toLowerCase()))throw Error();
            seen.add(row.id.toLowerCase());
        }
        queue.replaceChildren(...rows.map(row=>{
            const li=el("li"), btn=el("button",{type:"button",class:"secondary",
                "aria-pressed":String(row.id===preferred)},row.name+" · "+(row.isSuspended?"تعلیق شده":labelState(row.businessReview)));
            btn.addEventListener("click",()=>{if(!posting)void loadDetail(row.id,g,true);});
            li.append(btn);return li;
        }));
        refresh.disabled=false;
        if(!rows.length)notice.textContent="پرونده‌ای در محدودهٔ این حساب یافت نشد.";
        else if(data.truncated)notice.textContent="فقط ۱۰۰ شعبهٔ اول نمایش داده شده‌اند.";
        else notice.textContent="";
        if(preferred&&rows.some(r=>r.id===preferred))await loadDetail(preferred,g,false);
        else{selected=null;detail.replaceChildren();}
    }

    async function loadDetail(id,g,focus){
        if(!validId(id)||!live(g))return;
        const seq=++number;
        selected=id;
        detail.replaceChildren(el("p",{},"در حال دریافت پرونده…"));
        try{
            const r=await fetch(base+"/"+encodeURIComponent(id),{cache:"no-store"});
            if(!access(r,g)||seq!==number)return;
            if(r.status===404){selected=null;detail.replaceChildren(el("p",{},"این پرونده در محدودهٔ فعلی حساب نیست."));return;}
            if(!r.ok)throw Error();
            const row=await r.json();
            if(!live(g)||seq!==number)return;
            if(row.id!==id||!states[row.businessReview])throw Error();
            render(row,g,seq,focus);
        }catch{
            if(live(g)&&seq===number)detail.replaceChildren(el("p",{},"پرونده دریافت نشد؛ فهرست را به‌روزرسانی کنید."));
        }
    }

    function render(row,g,seq,focus){
        const title=el("h4",{tabindex:"-1"},row.name);
        const info=el("p",{},"وضعیت پرونده: "+labelState(row.businessReview)+" · مالک: "+labelState(row.ownerAcceptance)+" · نقشه: "+labelState(row.mapReview)+(row.isSuspended?" · نمایش عمومی و خرید جدید متوقف است.":""));
        const form=el("form",{id:"manager-admission-form",class:"ops-form"});
        const action=el("select",{id:"manager-admission-action",required:""});
        const reason=el("select",{id:"manager-admission-reason",required:""});
        const confirm=el("input",{id:"manager-admission-confirm",type:"checkbox",required:""});
        const submit=el("button",{id:"manager-admission-submit",type:"submit"},"ثبت تصمیم");
        const status=el("p",{id:"manager-admission-decision-status",role:"status"});
        action.append(option("","یک تصمیم انتخاب کنید"));
        if(row.businessReview!==1)action.append(option("approve","تأیید نهایی"));
        if(row.businessReview!==2)action.append(option("reject","رد پرونده"));
        if(row.businessReview!==3)action.append(option("request-corrections","بازگرداندن برای اصلاح"));
        if(row.isSuspended===true)action.append(option("resume","رفع تعلیق"));
        else if(row.isSuspended===false&&row.businessReview===1)action.append(option("suspend","تعلیق شعبه"));
        function updateReason(){
            confirm.checked=false;
            reason.replaceChildren(option("","یک علت انتخاب کنید"));
            if(action.value==="approve")reason.append(option("requirements-verified","شرایط موجود بررسی و تأیید شد"));
            else if(action.value==="suspend")reason.append(option("operations-paused","توقف موقت فعالیت"),option("temporary-review","نیاز به بررسی موقت"));
            else if(action.value==="resume")reason.append(option("operations-resumed","آمادهٔ ازسرگیری فعالیت"));
            else if(action.value)reason.append(...Object.entries(reasons).map(([v,t])=>option(v,t)));
        }
        action.addEventListener("change",updateReason);
        reason.addEventListener("change",()=>{confirm.checked=false;});
        updateReason();
        const confirmLabel=el("label",{for:confirm.id},"تصمیم و اثر آن بر نمایش عمومی را بررسی کردم.");
        form.append(el("label",{for:action.id},"تصمیم"),action,el("label",{for:reason.id},"علت"),reason,
            confirm,confirmLabel,submit,status);
        detail.replaceChildren(title,info,form);
        if(focus)title.focus();
        let mustRefresh=false;
        form.addEventListener("submit",async e=>{
            e.preventDefault();
            if(!live(g)||seq!==number||posting||mustRefresh||!confirm.checked||!form.reportValidity())return;
            posting=true;submit.disabled=true;refresh.disabled=true;status.textContent="در حال ثبت تصمیم…";
            try{
                const suspension=action.value==="suspend"||action.value==="resume";
                const r=await fetch(base+"/"+encodeURIComponent(row.id)+(suspension?"/suspension":"/decision"),{
                    method:"POST",cache:"no-store",headers:{"Content-Type":"application/json"},
                    body:JSON.stringify(suspension?{suspended:action.value==="suspend",expectedSuspended:row.isSuspended,reason:reason.value}:{decision:action.value,reason:reason.value,expectedState:states[row.businessReview].value})
                });
                if(!access(r,g)||seq!==number)return;
                if(r.status===404){await loadQueue(g); if(live(g))notice.textContent="این پرونده دیگر در محدودهٔ دسترسی نیست.";return;}
                const payload=await r.json().catch(()=>({}));
                if(!live(g)||seq!==number)return;
                if(r.ok&&(r.status!==200||!["changed","unchanged"].includes(payload?.status)))throw Error();
                if(r.ok||r.status===409&&payload.status==="stale-review"){
                    const text=r.ok?(payload.status==="unchanged"?"وضعیت پرونده از قبل همین بود.":"تصمیم ثبت شد."):
                        "پرونده پیش از ثبت تغییر کرده است. وضعیت تازه را ببینید و دوباره تصمیم بگیرید.";
                    try{await loadQueue(g,row.id);}catch{
                        if(live(g)){detail.replaceChildren();queue.replaceChildren();selected=null;notice.textContent=text+" آخرین وضعیت دریافت نشد؛ فهرست را به‌روزرسانی کنید.";}
                        return;
                    }
                    if(live(g))notice.textContent=text;
                    return;
                }
                if(r.status>=500)throw Error();
                status.textContent=r.status===409?"شرایط لازم برای تأیید کامل نیست؛ پرونده منتشر نشد.":"تصمیم ثبت نشد؛ گزینه‌ها را بررسی کنید.";
            }catch{
                if(live(g)&&seq===number){mustRefresh=true;confirm.checked=false;
                    status.textContent="پاسخ قطعی دریافت نشد؛ قبل از تلاش دوباره وضعیت را به‌روزرسانی کنید.";}
            }finally{
                if(live(g)){posting=false;submit.disabled=mustRefresh;refresh.disabled=false;}
            }
        });
    }

    function refreshNow(g,keep=null){
        notice.textContent="در حال دریافت فهرست…";
        void loadQueue(g,keep).catch(()=>{
            if(live(g)){refresh.disabled=false;detail.replaceChildren();queue.replaceChildren();
                notice.textContent="فهرست دریافت نشد؛ دوباره تلاش کنید.";}
        });
    }
    open.addEventListener("click",()=>{
        if(account.hidden||posting)return;
        if(!panel.hidden){empty();return;}
        panel.hidden=false;open.setAttribute("aria-expanded","true");heading.focus();refreshNow(++generation);
    });
    refresh.addEventListener("click",()=>{if(!posting&&!panel.hidden)refreshNow(++generation,selected);});
}
