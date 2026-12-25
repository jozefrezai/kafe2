const endpoint="/ui13/organization/manager/offer-floor";
const id="manager-offer-floor";
const fa=new Intl.NumberFormat("fa-IR",{maximumFractionDigits:2});
function element(tag,attributes={},text=""){
    const node=document.createElement(tag);
    for(const [key,value] of Object.entries(attributes))node.setAttribute(key,value);
    node.textContent=text;
    return node;
}
function exact(value,keys){
    return value!==null&&typeof value==="object"&&!Array.isArray(value)&&
        Object.keys(value).sort().join(",")===keys;
}
function valid(value){
    return value && Number.isSafeInteger(value.revision) && value.revision>=0&&value.revision<=2147483647 &&
        typeof value.minimumPercent==="number"&&Number.isFinite(value.minimumPercent)&&
        value.minimumPercent>=.01&&value.minimumPercent<=100&&
        Math.abs(value.minimumPercent*100-Math.round(value.minimumPercent*100))<1e-8;
}
// Revision zero is the server's fixed initial 10% policy, not an arbitrary receipt.
function validReceipt(value){return valid(value)&&(value.revision!==0||value.minimumPercent===10);}
export function mount(account,onUnauthorized){
    if(!account||document.body.dataset.role!=="manager"||document.getElementById(id+"-open"))return;
    const nav=element("nav",{"aria-label":"حداقل تخفیف سراسری"});
    const open=element("button",{id:id+"-open",type:"button",class:"secondary",
        "aria-controls":id+"-panel","aria-expanded":"false"},"حداقل تخفیف سراسری");
    const panel=element("section",{id:id+"-panel",hidden:"","aria-labelledby":id+"-title"});
    const title=element("h3",{id:id+"-title",tabindex:"-1"},"حداقل تخفیف سامانه");
    const current=element("p",{id:id+"-current"});
    const form=element("form",{id:id+"-form"});
    const field=element("input",{id:id+"-percent",type:"number",min:"0.01",max:"100",step:"0.01",
        inputmode:"decimal",required:"",disabled:""});
    const save=element("button",{id:id+"-save",type:"submit",disabled:""},"ثبت کف تخفیف");
    const refresh=element("button",{id:id+"-refresh",type:"button",class:"secondary"},"دریافت مقدار فعلی");
    const status=element("p",{id:id+"-status",role:"status"});
    form.append(element("label",{for:field.id},"حداقل درصد تخفیف"),field,save);
    panel.append(title,element("p",{},"تنظیم سراسری برای پیشنهادهای جدید است؛ سفارش‌های گذشته تغییر نمی‌کنند. تخفیف کامل فعلاً به معنی فعال بودن خرید با مبلغ صفر نیست. با کف ۱۰۰٪، تا آماده شدن رزرو رایگان پیشنهاد جدیدی قابل انتشار نخواهد بود."),
        current,form,refresh,status);
    nav.append(open);
    let epoch=0,controller,model=null,pending=null,busy=false;
    const available=()=>!account.hidden&&!document.hidden&&document.body.dataset.role==="manager";
    const active=token=>token===epoch&&available();
    function interrupt(){epoch++;controller?.abort();controller=null;busy=false;refresh.disabled=false;}
    function clear(){model=null;pending=null;current.textContent="";field.value="";field.disabled=true;save.disabled=true;}
    function hide(){
        const focused=nav.contains(document.activeElement)||panel.contains(document.activeElement);
        interrupt();clear();status.textContent="";panel.hidden=true;open.setAttribute("aria-expanded","false");
        nav.remove();panel.remove();
        if(focused&&available())account.querySelector("#portal-logout")?.focus();
    }
    function denied(response){
        if(response.status===401){hide();onUnauthorized();return true;}
        if(response.status===403){hide();return true;}
        return false;
    }
    function show(data){
        model={revision:data.revision,minimumPercent:data.minimumPercent};pending=null;
        current.textContent="کف فعلی: "+fa.format(data.minimumPercent)+"٪";
        field.value=String(data.minimumPercent);field.disabled=false;save.disabled=false;
    }
    async function read(probe=false,receipt=null){
        interrupt();clear();
        if(!available()){hide();return;}
        const confirmed=receipt?.status==="replayed"?"ثبت قبلی تأیید شد":receipt?.status==="unchanged"?"مقدار تغییری نکرد":"ثبت کف تخفیف تأیید شد";
        const token=epoch;controller=new AbortController();
        status.textContent=probe?"":"در حال دریافت تنظیمات…";
        try{
            const r=await fetch(endpoint,{cache:"no-store",mode:"same-origin",redirect:"error",signal:controller.signal});
            if(!active(token)||denied(r))return;
            if(r.status!==200)throw Error();
            const data=await r.json();
            if(!active(token)||!exact(data,"minimumPercent,revision")||!validReceipt(data)||
                (receipt&&(data.revision<receipt.revision||
                    (data.revision===receipt.revision&&data.minimumPercent!==receipt.minimumPercent))))throw Error();
            if(!nav.isConnected)account.append(nav,panel);
            show(data);status.textContent=receipt?confirmed+"؛ کف فعلی از سامانه دریافت شد.":"";
        }catch{if(active(token)&&!panel.hidden)status.textContent=receipt?
            confirmed+" اما کف فعلی دریافت نشد؛ دوباره مقدار فعلی را دریافت کنید.":
            "تنظیمات دریافت نشد؛ دوباره مقدار فعلی را دریافت کنید.";}
    }
    open.addEventListener("click",()=>{
        if(!available()||!nav.isConnected)return;
        if(!panel.hidden){interrupt();clear();panel.hidden=true;open.setAttribute("aria-expanded","false");open.focus();return;}
        panel.hidden=false;open.setAttribute("aria-expanded","true");title.focus();void read();
    });
    refresh.addEventListener("click",()=>{if(available()&&!busy&&!panel.hidden)void read();});
    form.addEventListener("submit",async event=>{
        event.preventDefault();
        if(!model||busy||!available()||panel.hidden||!nav.isConnected||!field.checkValidity())return;
        const percent=field.valueAsNumber;
        if(!valid({revision:model.revision,minimumPercent:percent}))return;
        if(!pending||pending.expectedRevision!==model.revision||pending.minimumPercent!==percent)
            pending={requestId:crypto.randomUUID(),expectedRevision:model.revision,minimumPercent:percent};
        const sent=pending, prior=model;
        const token=++epoch;controller?.abort();controller=new AbortController();
        busy=true;save.disabled=true;field.disabled=true;refresh.disabled=true;
        status.textContent="در حال ثبت…";
        try{
            const r=await fetch(endpoint,{method:"POST",cache:"no-store",mode:"same-origin",redirect:"error",
                headers:{"Content-Type":"application/json"},body:JSON.stringify(sent),signal:controller.signal});
            if(!active(token)||denied(r))return;
            if(r.status===409){clear();status.textContent="مقدار تغییر کرده است؛ مقدار فعلی را دوباره دریافت کنید.";return;}
            if(r.status!==200)throw Error();
            const data=await r.json();
            if(!active(token)||!exact(data,"minimumPercent,revision,status")||!validReceipt(data)||
                data.minimumPercent!==sent.minimumPercent)throw Error();
            const changed=sent.minimumPercent!==prior.minimumPercent;
            if(data.status==="unchanged"){
                if(changed||data.revision!==sent.expectedRevision)throw Error();
            }else if(data.status==="appended"||data.status==="replayed"){
                if(!changed||data.revision!==sent.expectedRevision+1)throw Error();
            }else throw Error();
            // Every confirmed command receipt describes its decision revision, not a guarantee
            // that another manager has not already changed the current floor. Read fresh current.
            await read(false,data);
        }catch{
            if(active(token))status.textContent="ثبت تأیید نشد؛ می‌توانید با همان مقدار دوباره تلاش کنید.";
        }finally{
            if(active(token)){busy=false;refresh.disabled=false;field.disabled=!model;save.disabled=!model;}
        }
    });
    function syncAccess(){if(!available())hide();else void read(true);}
    const scopeObserver=new MutationObserver(syncAccess);
    scopeObserver.observe(account,{attributes:true,attributeFilter:["hidden"]});
    scopeObserver.observe(document.body,{attributes:true,attributeFilter:["data-role"]});
    document.addEventListener("visibilitychange",syncAccess);
    window.addEventListener("pagehide",hide);
    window.addEventListener("pageshow",event=>{if(event.persisted)syncAccess();});
    if(available())void read(true);
}
