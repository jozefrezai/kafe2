const endpoint="/ui13/organization/manager/offer-floor";
const id="manager-offer-floor";
const fa=new Intl.NumberFormat("fa-IR",{maximumFractionDigits:2});
function element(tag,attributes={},text=""){
    const node=document.createElement(tag);
    for(const [key,value] of Object.entries(attributes))node.setAttribute(key,value);
    node.textContent=text;
    return node;
}
function valid(value){
    return value && Number.isSafeInteger(value.revision) && value.revision>=0 &&
        typeof value.minimumPercent==="number"&&Number.isFinite(value.minimumPercent)&&
        value.minimumPercent>=.01&&value.minimumPercent<=100&&
        Math.abs(value.minimumPercent*100-Math.round(value.minimumPercent*100))<1e-8;
}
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
    panel.append(title,element("p",{},"تنظیم سراسری برای پیشنهادهای جدید است؛ سفارش‌های گذشته تغییر نمی‌کنند. تخفیف کامل فعلاً به معنی فعال بودن خرید با مبلغ صفر نیست."),
        current,form,refresh,status);
    nav.append(open);
    let epoch=0,controller,model=null,pending=null,busy=false;
    const active=token=>token===epoch&&!account.hidden;
    function interrupt(){epoch++;controller?.abort();controller=null;busy=false;refresh.disabled=false;}
    function clear(){model=null;pending=null;current.textContent="";field.value="";field.disabled=true;save.disabled=true;}
    function hide(){
        const focused=nav.contains(document.activeElement)||panel.contains(document.activeElement);
        interrupt();clear();status.textContent="";panel.hidden=true;open.setAttribute("aria-expanded","false");
        nav.remove();panel.remove();
        if(focused&&!account.hidden)account.querySelector("#portal-logout")?.focus();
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
    async function read(probe=false){
        interrupt();clear();
        if(account.hidden){hide();return;}
        const token=epoch;controller=new AbortController();
        status.textContent=probe?"":"در حال دریافت تنظیمات…";
        try{
            const r=await fetch(endpoint,{cache:"no-store",mode:"same-origin",redirect:"error",signal:controller.signal});
            if(!active(token)||denied(r))return;
            if(!r.ok)throw Error();
            const data=await r.json();
            if(!active(token)||!valid(data))throw Error();
            if(!nav.isConnected)account.append(nav,panel);
            show(data);status.textContent="";
        }catch{if(active(token)&&!panel.hidden)status.textContent="تنظیمات دریافت نشد؛ دوباره مقدار فعلی را دریافت کنید.";}
    }
    open.addEventListener("click",()=>{
        if(!panel.hidden){interrupt();clear();panel.hidden=true;open.setAttribute("aria-expanded","false");open.focus();return;}
        panel.hidden=false;open.setAttribute("aria-expanded","true");title.focus();void read();
    });
    refresh.addEventListener("click",()=>void read());
    form.addEventListener("submit",async event=>{
        event.preventDefault();
        if(!model||busy||account.hidden||!field.checkValidity())return;
        const percent=field.valueAsNumber;
        if(!valid({revision:model.revision,minimumPercent:percent}))return;
        if(!pending||pending.expectedRevision!==model.revision||pending.minimumPercent!==percent)
            pending={requestId:crypto.randomUUID(),expectedRevision:model.revision,minimumPercent:percent};
        const token=++epoch;controller?.abort();controller=new AbortController();
        busy=true;save.disabled=true;field.disabled=true;refresh.disabled=true;
        status.textContent="در حال ثبت…";
        try{
            const r=await fetch(endpoint,{method:"POST",cache:"no-store",mode:"same-origin",redirect:"error",
                headers:{"Content-Type":"application/json"},body:JSON.stringify(pending),signal:controller.signal});
            if(!active(token)||denied(r))return;
            if(r.status===409){clear();status.textContent="مقدار تغییر کرده است؛ مقدار فعلی را دوباره دریافت کنید.";return;}
            if(!r.ok)throw Error();
            const data=await r.json();
            if(!active(token)||!valid(data)||!["appended","unchanged","replayed"].includes(data.status))throw Error();
            show(data);status.textContent="کف تخفیف ثبت شد.";
        }catch{
            if(active(token))status.textContent="ثبت تأیید نشد؛ می‌توانید با همان مقدار دوباره تلاش کنید.";
        }finally{
            if(active(token)){busy=false;refresh.disabled=false;field.disabled=!model;save.disabled=!model;}
        }
    });
    new MutationObserver(()=>{if(account.hidden)hide();else void read(true);}).observe(account,{attributes:true,attributeFilter:["hidden"]});
    if(!account.hidden)void read(true);
}
