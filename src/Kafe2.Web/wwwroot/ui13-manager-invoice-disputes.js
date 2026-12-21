const base="/ui13/organization/manager/invoice-disputes";
const prefix="manager-invoice-disputes";
const statuses=new Map([
    ["pending","در انتظار رسیدگی روی فاکتور جاری"],["needsReview","وضعیت پرونده نیازمند بررسی است"],
    ["resolved","رسیدگی‌شده"],["rejected","اعتراض رد شده"],["unknown","وضعیت نامشخص"]
]);
const time=new Intl.DateTimeFormat("fa-IR-u-ca-persian",{timeZone:"Asia/Tehran",dateStyle:"short",timeStyle:"short"});
function el(tag,props={},text=""){
    const node=document.createElement(tag);
    for(const [name,value] of Object.entries(props))node.setAttribute(name,value);
    if(text)node.textContent=text;
    return node;
}
export function mount(account,onUnauthorized){
    if(!account||document.body.dataset.role!=="manager")return;
    const nav=el("nav",{"aria-label":"اعتراض‌های فاکتور"});
    const open=el("button",{id:prefix+"-open",type:"button",class:"secondary",
        "aria-controls":prefix+"-panel","aria-expanded":"false"},"اعتراض‌های فاکتور");
    const panel=el("section",{id:prefix+"-panel",hidden:"","aria-labelledby":prefix+"-title"});
    const title=el("h3",{id:prefix+"-title",tabindex:"-1"},"وضعیت اعتراض‌های فاکتور");
    const refresh=el("button",{id:prefix+"-refresh",type:"button",class:"secondary"},"به‌روزرسانی فهرست");
    const filter=el("select",{id:prefix+"-filter"});
    filter.append(el("option",{value:""},"همهٔ وضعیت‌ها"));
    for(const [key,label] of statuses)filter.append(el("option",{value:key},label));
    const filterLabel=el("label",{for:prefix+"-filter"},"فیلتر وضعیت اعتراض");
    const searchForm=el("form",{id:prefix+"-search",role:"search","aria-label":"جست‌وجوی اعتراض‌های فاکتور"});
    const search=el("input",{id:prefix+"-query",type:"search",maxlength:"80",autocomplete:"off"});
    const apply=el("button",{id:prefix+"-apply",type:"submit",class:"secondary"},"جست‌وجو");
    const dateField=suffix=>el("input",{id:prefix+suffix,type:"text",maxlength:"10",inputmode:"numeric",dir:"ltr",placeholder:"۱۴۰۵/۰۱/۰۱",autocomplete:"off"});
    const from=dateField("-from"),through=dateField("-through");
    searchForm.append(el("label",{for:search.id},"نام شعبه"),search,
        el("label",{for:from.id},"از تاریخ ثبت (شمسی)"),from,
        el("label",{for:through.id},"تا تاریخ ثبت (شمسی)"),through,apply);
    const status=el("p",{id:prefix+"-status",role:"status"});
    const queue=el("ul",{id:prefix+"-rows","aria-label":"اعتراض‌های مجاز"});
    nav.append(open);
    panel.append(title,el("p",{},"این فهرست فقط برای مشاهدهٔ وضعیت اعتراض‌هاست و فاکتور یا پرداخت را تغییر نمی‌دهد."),
        filterLabel,filter,searchForm,refresh,status,queue);
    let epoch=0,inflight;
    function clear(){
        epoch++;inflight?.abort();
        panel.hidden=true;open.setAttribute("aria-expanded","false");
        filter.value="";searchForm.reset();queue.replaceChildren();status.textContent="";refresh.disabled=false;
    }
    function hide(restoreIfBody=false){
        const focused=nav.contains(document.activeElement)||panel.contains(document.activeElement)||(restoreIfBody&&document.activeElement===document.body);
        clear();nav.remove();panel.remove();
        if(focused&&!account.hidden)account.querySelector("#portal-logout")?.focus();
    }
    function current(f){return epoch===f&&!account.hidden;}
    async function read(visibilityOnly=false){
        if(account.hidden){hide();return;}
        inflight?.abort();
        const signal=(inflight=new AbortController()).signal;
        const active=++epoch,selected=filter.value,branch=search.value.trim();
        const params=new URLSearchParams();
        if(selected)params.set("status",selected);
        if(branch)params.set("q",branch);
        const first=from.value.trim(),last=through.value.trim(),hasDate=Boolean(first||last);
        if(!visibilityOnly&&hasDate){
            const formDate=/^[0-9۰-۹٠-٩]{4}\/[0-9۰-۹٠-٩]{2}\/[0-9۰-۹٠-٩]{2}$/;
            if(!formDate.test(first)||!formDate.test(last)){
                queue.replaceChildren();refresh.disabled=false;
                status.textContent="برای فیلتر تاریخ، هر دو تاریخ شمسی را مانند ۱۴۰۵/۰۱/۰۱ وارد کنید.";
                return;
            }
            params.set("from",first);params.set("through",last);
        }
        if(!visibilityOnly){queue.replaceChildren();status.textContent="در حال دریافت اعتراض‌ها…";refresh.disabled=true;}
        try{
            const url=visibilityOnly?base+"/access":params.size?base+"?"+params:base;
            const r=await fetch(url,{cache:"no-store",mode:"same-origin",redirect:"error",signal});
            if(!current(active))return;
            if(r.status===401){hide(true);onUnauthorized();return;}
            if(r.status===403){hide(true);return;}
            if(visibilityOnly){if(r.status===204&&!nav.isConnected)account.append(nav,panel);return;}
            if(r.status===400&&hasDate){status.textContent="بازهٔ تاریخ ثبت معتبر نیست؛ حداکثر یک سال انتخاب کنید.";return;}
            if(!r.ok)throw Error();
            const data=await r.json();
            if(!current(active))return;
            if(!Array.isArray(data.cases)||data.cases.some(x=>typeof x.branchName!=="string"||!statuses.has(x.status)||(selected&&x.status!==selected))
                ||typeof data.truncated!=="boolean")throw Error();
            queue.replaceChildren(...data.cases.map(row=>{
                const li=el("li");
                const timestamps="ثبت: "+time.format(new Date(row.openedUtc))+(row.resolvedUtc?" · رسیدگی: "+time.format(new Date(row.resolvedUtc)):"");
                li.append(el("strong",{dir:"auto"},row.branchName),el("p",{},statuses.get(row.status)),el("p",{},timestamps));
                return li;
            }));
            status.textContent=data.truncated?"۱۰۰ اعتراض اول نمایش داده شده‌اند. پرونده‌های باز در ابتدای فهرست هستند.":
                data.cases.length?"":branch||hasDate?"اعتراضی با این فیلتر در محدودهٔ این حساب پیدا نشد.":selected?"اعتراضی با این وضعیت در محدودهٔ این حساب ثبت نشده است.":"اعتراضی در محدودهٔ این حساب ثبت نشده است.";
        }catch{
            if(current(active)&&!visibilityOnly){queue.replaceChildren();status.textContent="اعتراض‌ها دریافت نشد؛ دوباره تلاش کنید.";}
        }finally{if(current(active))refresh.disabled=false;}
    }
    new MutationObserver(()=>void read(true)).observe(account,{attributes:true,attributeFilter:["hidden"]});
    void read(true);
    open.addEventListener("click",()=>{
        if(!panel.hidden){clear();open.focus();return;}
        panel.hidden=false;open.setAttribute("aria-expanded","true");title.focus();void read();
    });
    refresh.addEventListener("click",()=>void read());
    filter.addEventListener("change",()=>void read());
    for(const input of [search,from,through])input.addEventListener("input",()=>{
        epoch++;inflight?.abort();
        queue.replaceChildren();refresh.disabled=false;
        status.textContent="برای دیدن نتیجه، جست‌وجو را بزنید.";
    });
    searchForm.addEventListener("submit",event=>{event.preventDefault();void read();});
}
