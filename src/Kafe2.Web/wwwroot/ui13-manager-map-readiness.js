const base="/ui13/organization/manager/map-readiness";
const prefix="manager-map-readiness";
const statuses=new Map([
    ["pending","در انتظار بررسی موقعیت"],["accepted","موقعیت تأییدشده"],["rejected","موقعیت رد شده"],
    ["needsChanges","موقعیت نیازمند اصلاح"],["unknown","وضعیت نامشخص"]
]);
function el(tag,props={},text=""){
    const node=document.createElement(tag);
    for(const [name,value] of Object.entries(props))node.setAttribute(name,value);
    if(text)node.textContent=text;
    return node;
}
export function mount(account,onUnauthorized){
    if(!account||document.body.dataset.role!=="manager")return;
    const nav=el("nav",{"aria-label":"بررسی موقعیت شعبه‌ها"});
    const open=el("button",{id:prefix+"-open",type:"button",class:"secondary",
        "aria-controls":prefix+"-panel","aria-expanded":"false"},"وضعیت موقعیت شعبه‌ها");
    const panel=el("section",{id:prefix+"-panel",hidden:"","aria-labelledby":prefix+"-title"});
    const title=el("h3",{id:prefix+"-title",tabindex:"-1"},"وضعیت بررسی موقعیت شعبه‌ها");
    const refresh=el("button",{id:prefix+"-refresh",type:"button",class:"secondary"},"به‌روزرسانی فهرست");
    const form=el("form",{id:prefix+"-filters",role:"search","aria-label":"جست‌وجوی وضعیت موقعیت شعبه"});
    const search=el("input",{id:prefix+"-query",type:"search",maxlength:"80",autocomplete:"off"});
    const apply=el("button",{id:prefix+"-apply",type:"submit",class:"secondary"},"جست‌وجو");
    form.append(el("label",{for:search.id},"نام شعبه"),search,apply);
    const status=el("p",{id:prefix+"-status",role:"status"});
    const list=el("ul",{id:prefix+"-rows","aria-label":"شعبه‌های مجاز"});
    nav.append(open);
    panel.append(title,el("p",{},"این فهرست فقط خواندنی است. معتبر بودن مقادیر مختصات به معنای تأیید موقعیت یا انتشار شعبه نیست."),
        form,refresh,status,list);
    let epoch=0,inflight;
    function clear(){
        epoch++;inflight?.abort();
        panel.hidden=true;open.setAttribute("aria-expanded","false");
        form.reset();list.replaceChildren();status.textContent="";refresh.disabled=false;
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
        const active=++epoch,query=search.value.trim();
        if(!visibilityOnly){list.replaceChildren();status.textContent="در حال دریافت وضعیت شعبه‌ها…";refresh.disabled=true;}
        try{
            const url=visibilityOnly?base+"/access":query?base+"?"+new URLSearchParams({q:query}):base;
            const r=await fetch(url,{cache:"no-store",mode:"same-origin",redirect:"error",signal});
            if(!current(active))return;
            if(r.status===401){hide(true);onUnauthorized();return;}
            if(r.status===403){hide(true);return;}
            if(visibilityOnly){if(r.status===204&&!nav.isConnected)account.append(nav,panel);return;}
            if(!r.ok)throw Error();
            const data=await r.json();
            if(!current(active))return;
            if(!Array.isArray(data.branches)||data.branches.length>100||data.branches.some(row=>
                !row||typeof row.branchName!=="string"||!statuses.has(row.mapStatus)||typeof row.hasValidCoordinates!=="boolean")
                ||typeof data.truncated!=="boolean")throw Error();
            list.replaceChildren(...data.branches.map(row=>{
                const li=el("li");
                li.append(el("strong",{dir:"auto"},row.branchName),el("p",{},statuses.get(row.mapStatus)),
                    el("p",{},row.hasValidCoordinates?"مقادیر مختصات معتبر است.":"مختصات ثبت نشده یا نامعتبر است."));
                return li;
            }));
            status.textContent=data.truncated?"۱۰۰ شعبهٔ اول در محدودهٔ این حساب نمایش داده شده‌اند.":data.branches.length?"":query?"شعبه‌ای با این نام در محدودهٔ حساب پیدا نشد.":"شعبه‌ای در محدودهٔ این حساب وجود ندارد.";
        }catch{
            if(current(active)&&!visibilityOnly){list.replaceChildren();status.textContent="وضعیت شعبه‌ها دریافت نشد؛ دوباره تلاش کنید.";}
        }finally{if(current(active))refresh.disabled=false;}
    }
    new MutationObserver(()=>void read(true)).observe(account,{attributes:true,attributeFilter:["hidden"]});
    void read(true);
    open.addEventListener("click",()=>{
        if(!panel.hidden){clear();open.focus();return;}
        panel.hidden=false;open.setAttribute("aria-expanded","true");title.focus();void read();
    });
    search.addEventListener("input",()=>{
        epoch++;inflight?.abort();list.replaceChildren();refresh.disabled=false;
        status.textContent="برای دیدن نتیجه، جست‌وجو را انجام دهید.";
    });
    form.addEventListener("submit",event=>{event.preventDefault();void read();});
    refresh.addEventListener("click",()=>form.requestSubmit());
}
