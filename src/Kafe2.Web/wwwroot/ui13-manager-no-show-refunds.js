const base="/ui13/organization/manager/no-show-refunds";
const prefix="manager-no-show-refunds";
const statuses=new Map([[0,"در انتظار رسیدگی"],[1,"تأییدشده"],[2,"ردشده"]]);
const stateValues=["pending","accepted","rejected"];
const time=new Intl.DateTimeFormat("fa-IR-u-ca-persian",{timeZone:"Asia/Tehran",dateStyle:"short",timeStyle:"short"});


const exact=(value,keys)=>value!==null&&typeof value==="object"&&!Array.isArray(value)&&
    Object.keys(value).length===keys.length&&keys.every(key=>Object.hasOwn(value,key));
function dateTicks(value){
    if(typeof value!=="string")return null;
    const m=/^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.(\d{1,7}))?(Z|[+-]\d{2}:\d{2})$/.exec(value);
    if(!m||m[0]!==value)return null;
    const [y,mo,d,h,mi,s]=m.slice(1,7).map(Number),leap=y%4===0&&(y%100!==0||y%400===0);
    const days=[31,leap?29:28,31,30,31,30,31,31,30,31,30,31],zone=m[8];
    if(y<1||mo<1||mo>12||d<1||d>days[mo-1]||h>23||mi>59||s>59)return null;
    if(zone!=="Z"){const zh=Number(zone.slice(1,3)),zm=Number(zone.slice(4,6));if(zh>14||zm>59||zh===14&&zm!==0)return null;}
    const second=Date.parse(value.slice(0,19)+zone);
    return Number.isFinite(second)?BigInt(second)*10000n+BigInt((m[7]??"").padEnd(7,"0")):null;
}
function validQueue(data,selected){
    if(!exact(data,["cases","truncated"])||typeof data.truncated!=="boolean"||!Array.isArray(data.cases)||
        data.cases.length>100||data.truncated&&data.cases.length!==100)return false;
    return data.cases.every(row=>{
        if(!exact(row,["branchName","state","openedUtc","resolvedUtc"])||typeof row.branchName!=="string"||
            !row.branchName.trim()||row.branchName.length>160||!statuses.has(row.state)||(selected&&stateValues[row.state]!==selected))return false;
        const opened=dateTicks(row.openedUtc);
        if(opened===null||opened===-621355968000000000n)return false;
        if(row.state===0)return row.resolvedUtc===null;
        const resolved=dateTicks(row.resolvedUtc);
        return resolved!==null&&resolved>=opened;
    });
}

function el(tag,props={},text=""){
    const node=document.createElement(tag);
    for(const [name,value] of Object.entries(props))node.setAttribute(name,value);
    if(text)node.textContent=text;
    return node;
}

export function mount(account,onUnauthorized){
    if(!account||document.body.dataset.role!=="manager")return;
    const nav=el("nav",{"aria-label":"درخواست‌های عدم مراجعه"});
    const open=el("button",{id:prefix+"-open",type:"button",class:"secondary",
        "aria-controls":prefix+"-panel","aria-expanded":"false"},"درخواست‌های عدم مراجعه");
    const panel=el("section",{id:prefix+"-panel",hidden:"","aria-labelledby":prefix+"-title"});
    const title=el("h3",{id:prefix+"-title",tabindex:"-1"},"درخواست‌های بازگشت وجه عدم مراجعه");
    const refresh=el("button",{id:prefix+"-refresh",type:"button",class:"secondary"},"به‌روزرسانی فهرست");
    const form=el("form",{id:prefix+"-filters",role:"search","aria-label":"جست‌وجوی درخواست‌های عدم مراجعه"});
    const filter=el("select",{id:prefix+"-filter"});
    filter.append(el("option",{value:""},"همهٔ وضعیت‌ها"));
    for(const [key,label] of statuses)filter.append(el("option",{value:stateValues[key]},label));
    const search=el("input",{id:prefix+"-query",type:"search",maxlength:"80",autocomplete:"off"});
    const dateField=suffix=>el("input",{id:prefix+suffix,type:"text",maxlength:"10",inputmode:"numeric",dir:"ltr",placeholder:"۱۴۰۵/۰۱/۰۱",autocomplete:"off"});
    const from=dateField("-from"),through=dateField("-through");
    const apply=el("button",{id:prefix+"-apply",type:"submit",class:"secondary"},"اعمال فیلتر");
    form.append(el("label",{for:filter.id},"وضعیت درخواست"),filter,
        el("label",{for:search.id},"نام شعبه"),search,
        el("label",{for:from.id},"از تاریخ ثبت (شمسی)"),from,
        el("label",{for:through.id},"تا تاریخ ثبت (شمسی)"),through,apply);
    const status=el("p",{id:prefix+"-status",role:"status"});
    const queue=el("ul",{id:prefix+"-rows","aria-label":"درخواست‌های مجاز"});
    nav.append(open);
    panel.append(title,el("p",{},"فقط وضعیت درخواست نمایش داده می‌شود. هیچ بازپرداختی از این فهرست انجام نمی‌شود."),form,refresh,status,queue);
    let epoch=0,inflight,pageHidden=false;
    const eligible=()=>!pageHidden&&!document.hidden&&!account.hidden&&document.body.dataset.role==="manager";
    function clear(){
        epoch++;inflight?.abort();
        panel.hidden=true;open.setAttribute("aria-expanded","false");
        form.reset();queue.replaceChildren();status.textContent="";refresh.disabled=false;
    }
    function hide(restoreIfBody=false){
        const focused=nav.contains(document.activeElement)||panel.contains(document.activeElement)||(restoreIfBody&&document.activeElement===document.body);
        clear();nav.remove();panel.remove();
        if(focused&&eligible())account.querySelector("#portal-logout")?.focus();
    }
    function current(f){return epoch===f&&eligible();}
    function permission(r,f){
        if(!current(f))return false;
        if(r.status===401){hide(true);onUnauthorized();return false;}
        if(r.status===403){hide(true);return false;}
        return true;
    }
    async function read(visibilityOnly=false){
        if(!eligible()){hide();return;}
        if(visibilityOnly)hide();
        else if(!nav.isConnected||!panel.isConnected)return;
        inflight?.abort();
        const signal=(inflight=new AbortController()).signal;
        const active=++epoch,selected=filter.value,branch=search.value.trim();
        const params=new URLSearchParams();
        if(selected)params.set("status",selected);
        if(branch)params.set("q",branch);
        const first=from.value.trim(),last=through.value.trim(),hasDate=Boolean(first||last);
        if(!visibilityOnly&&hasDate){
            const valid=/^[0-9۰-۹٠-٩]{4}\/[0-9۰-۹٠-٩]{2}\/[0-9۰-۹٠-٩]{2}$/;
            if(!valid.test(first)||!valid.test(last)){
                queue.replaceChildren();
                status.textContent="برای فیلتر تاریخ، هر دو تاریخ شمسی را مانند ۱۴۰۵/۰۱/۰۱ وارد کنید.";
                refresh.disabled=false;return;
            }
            params.set("from",first);params.set("through",last);
        }
        if(!visibilityOnly){queue.replaceChildren();status.textContent="در حال دریافت درخواست‌ها…";refresh.disabled=true;}
        try{
            const url=visibilityOnly?base+"/access":params.size?base+"?"+params:base;
            const r=await fetch(url,{cache:"no-store",mode:"same-origin",redirect:"error",signal});
            if(!permission(r,active))return;
            if(visibilityOnly){if(r.status===204&&!r.redirected&&!nav.isConnected)account.append(nav,panel);else if(r.status!==204||r.redirected)hide(true);return;}
            if(r.status===400&&hasDate){
                status.textContent="بازهٔ تاریخ ثبت معتبر نیست.";
                return;
            }
            if(r.status!==200||r.redirected)throw Error();
            const data=await r.json();
            if(!current(active))return;
            if(!validQueue(data,selected))throw Error();
            queue.replaceChildren(...data.cases.map(row=>{
                const li=el("li");
                const timestamps="ثبت: "+time.format(new Date(row.openedUtc))+(row.resolvedUtc?" · رسیدگی: "+time.format(new Date(row.resolvedUtc)):"");
                li.append(el("strong",{dir:"auto"},row.branchName),el("p",{},statuses.get(row.state)),el("p",{},timestamps));
                return li;
            }));
            status.textContent=data.truncated?"۱۰۰ درخواست اول نمایش داده شده‌اند؛ درخواست‌های در انتظار در ابتدای فهرست هستند.":data.cases.length?"":selected||branch||hasDate?"درخواستی با این فیلتر در محدودهٔ حساب پیدا نشد.":"درخواستی در محدودهٔ این حساب ثبت نشده است.";
        }catch{
            if(current(active)){if(visibilityOnly)hide(true);else{queue.replaceChildren();status.textContent="درخواست‌ها دریافت نشد؛ دوباره تلاش کنید.";}}
        }finally{if(current(active))refresh.disabled=false;}
    }
    const reevaluate=()=>void read(true);
    new MutationObserver(reevaluate).observe(account,{attributes:true,attributeFilter:["hidden"]});
    new MutationObserver(reevaluate).observe(document.body,{attributes:true,attributeFilter:["data-role"]});
    document.addEventListener("visibilitychange",reevaluate);
    window.addEventListener("pagehide",()=>{pageHidden=true;hide();});
    window.addEventListener("pageshow",()=>{pageHidden=false;reevaluate();});
    void read(true);
    open.addEventListener("click",()=>{
        if(!eligible()||!nav.isConnected){hide();return;}
        if(!panel.hidden){clear();open.focus();return;}
        panel.hidden=false;open.setAttribute("aria-expanded","true");title.focus();void read();
    });
    const markDraft=()=>{
        epoch++;inflight?.abort();queue.replaceChildren();refresh.disabled=false;
        status.textContent="برای دیدن نتیجه، فیلتر را اعمال کنید.";
    };
    for(const input of [search,from,through])input.addEventListener("input",markDraft);
    filter.addEventListener("change",markDraft);
    form.addEventListener("submit",event=>{event.preventDefault();void read();});
    refresh.addEventListener("click",()=>form.requestSubmit());
}
