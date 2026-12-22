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
    let version=0,actionGeneration=0,posting=false;
    function clear(){
        version++;actionGeneration++;queue.replaceChildren();status.textContent="";
        panel.hidden=true;open.setAttribute("aria-expanded","false");
        posting=false;refresh.disabled=false;open.disabled=false;
    }
    function hide(restoreIfBody=false){
        const focus=nav.contains(document.activeElement)||panel.contains(document.activeElement)||(restoreIfBody&&document.activeElement===document.body);
        clear();nav.remove();panel.remove();
        if(focus&&!account.hidden)account.querySelector("#portal-logout")?.focus();
    }
    function visible(v){return v===version&&!account.hidden;}
    async function sync(){
        if(account.hidden){hide();return;}
        const v=++version;
        try{
            const r=await fetch(base+"/access",{cache:"no-store"});
            if(!visible(v))return;
            if(r.status===401){onUnauthorized();return;}
            if(r.status===204){if(!nav.isConnected)account.append(nav,panel);}
            else hide();
        }catch{if(visible(v))hide();}
    }
    new MutationObserver(()=>void sync()).observe(account,{attributes:true,attributeFilter:["hidden"]});
    void sync();
    async function load(result=""){
        const v=++version;
        refresh.disabled=true;queue.replaceChildren();status.textContent="در حال دریافت پیشنهادها…";
        try{
            const r=await fetch(approved?base+"/approved":base,{cache:"no-store"});
            if(!visible(v))return;
            if(r.status===401){onUnauthorized();return;}
            if(r.status===403){hide(true);return;}
            if(!r.ok)throw Error();
            const data=await r.json();
            if(!visible(v))return;
            if(!Array.isArray(data.offers))throw Error();
            for(const [index,row] of data.offers.entries()){
                const summary=number.format(row.discountBasisPoints/100)+"٪ تخفیف · ظرفیت هر سانس: "+number.format(row.quotaPerWindow);
                const dates=date.format(new Date(row.firstLocalDate+"T00:00:00Z"))+" تا "+date.format(new Date(row.lastLocalDate+"T00:00:00Z"));
                const times=clock(row.startsAtLocal)+" تا "+clock(row.endsAtLocal)+(row.endsAtLocal<row.startsAtLocal?" روز بعد":"");
                const availability=row.branchSuspended?"شعبه تعلیق است.":row.branchBusinessReview!==1?"تأیید نهایی شعبه ثبت نشده.":"";
                const li=el("li");li.append(el("strong",{},row.branchName),el("p",{},summary),el("p",{},dates+" · "+times));
                if(availability)li.append(el("p",{},availability));
                if(!validId(row.id)||typeof row.version!=="string"||!/^[A-Za-z0-9+/]{11}=$/.test(row.version))throw Error();
                const floor=data.minimumDiscountBasisPoints;
                if(!approved&&(!Number.isSafeInteger(floor)||floor<1||floor>10000))throw Error();
                const publishable=row.discountBasisPoints>=floor&&row.discountBasisPoints<10000;
                if(!approved&&!publishable)li.append(el("p",{},row.discountBasisPoints===10000
                    ?"تخفیف ۱۰۰٪ تا آماده شدن رزرو رایگان قابل انتشار نیست."
                    :"این پیشنهاد کمتر از کف مجاز "+number.format(floor/100)+"٪ است."));
                for(const actionName of approved?["stop"]:publishable?["approve","reject"]:["reject"]){
                    const actionLabel=actionLabels[actionName];
                    const form=el("form",{class:"manager-offer-"+actionName+"-form","aria-label":actionLabel+" "+row.branchName});
                    const id="manager-offer-"+actionName+"-confirm-"+index;
                    const confirm=el("input",{id,type:"checkbox",required:""});
                    const submit=el("button",{type:"submit",class:"secondary",disabled:""},actionLabel);
                    confirm.addEventListener("change",()=>{submit.disabled=!confirm.checked;});
                    const label=actionName==="stop"?"تأیید می‌کنم خرید جدید با همین پیشنهاد متوقف شود.":actionName==="approve"
                        ?"تأیید می‌کنم همین پیشنهاد برای خرید جدید فعال شود.":"تأیید می‌کنم که همین پیشنهاد رد شود.";
                    form.append(confirm,el("label",{for:id},label),submit);
                    form.addEventListener("submit",event=>{
                        event.preventDefault();
                        if(!visible(v)||posting||!confirm.checked)return;
                        void decideOffer(v,row,actionName);
                    });
                    li.append(form);
                }
                queue.append(li);
            }
            const listStatus=data.truncated?"۱۰۰ پیشنهاد با نزدیک‌ترین تاریخ پایان نمایش داده شده‌اند.":data.offers.length?"":approved?"پیشنهاد تأییدشده و متوقف‌نشده‌ای در محدودهٔ این حساب وجود ندارد.":"پیشنهاد فعالی برای بررسی در محدودهٔ این حساب وجود ندارد.";
            status.textContent=[result,listStatus].filter(Boolean).join(" ");
        }catch{
            if(visible(v)){queue.replaceChildren();status.textContent=[result,"فهرست دریافت نشد؛ دوباره تلاش کنید."].filter(Boolean).join(" ");}
        }finally{if(visible(v))refresh.disabled=false;}
    }
    async function decideOffer(v,row,actionName){
        const actionLabel=actionLabels[actionName];
        const action=++actionGeneration;
        posting=true;refresh.disabled=true;open.disabled=true;
        for(const control of queue.querySelectorAll("input,button"))control.disabled=true;
        status.textContent="در حال ثبت "+actionLabel+"…";
        try{
            const r=await fetch(base+"/"+encodeURIComponent(row.id)+"/"+actionName,{
                method:"POST",cache:"no-store",headers:{"Content-Type":"application/json"},
                body:JSON.stringify({expectedVersion:row.version,confirm:true})
            });
            if(!visible(v))return;
            if(r.status===401){onUnauthorized();return;}
            if(r.status===403){hide(true);return;}
            if(r.ok){
                const result=await r.json();
                if(!visible(v))return;
                const expected={approve:"approved",reject:"rejected",stop:"stopped"}[actionName];
                if(r.status!==200||result?.status!==expected)throw Error();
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
        const rows=Array.isArray(data.branches)?data.branches.filter(row=>validId(row?.id)):[];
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
