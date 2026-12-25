const prefix="manager-ratings";
const base="/ui13/organization/manager/ratings/branches";
function el(tag,props={},text=""){
    const node=document.createElement(tag);
    for(const [key,value] of Object.entries(props))node.setAttribute(key,value);
    if(text)node.textContent=text;
    return node;
}
const isId=x=>typeof x==="string"&&/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(x)&&!/^[0-]+$/.test(x);
const exact=(value,keys)=>value!==null&&typeof value==="object"&&!Array.isArray(value)&&
    Object.keys(value).length===keys.length&&keys.every(key=>Object.hasOwn(value,key));
const options=Object.freeze({method:"GET",cache:"no-store",credentials:"same-origin",mode:"same-origin",redirect:"error"});
function validBranches(data){
    if(!exact(data,["branches","truncated"])||!Array.isArray(data.branches)||data.branches.length===0||data.branches.length>100||
        typeof data.truncated!=="boolean"||data.truncated&&data.branches.length!==100)return false;
    const ids=new Set();
    return data.branches.every(row=>{
        if(!exact(row,["id","name"])||!isId(row.id)||typeof row.name!=="string"||!row.name.trim()||row.name.length>160)return false;
        const id=row.id.toLowerCase();if(ids.has(id))return false;ids.add(id);return true;
    });
}
function validRatings(data,stars){
    return exact(data,["ratings"])&&Array.isArray(data.ratings)&&data.ratings.length<=100&&data.ratings.every(row=>
        exact(row,["stars","comment"])&&Number.isInteger(row.stars)&&row.stars>=1&&row.stars<=5&&
        (!stars||row.stars===Number(stars))&&(row.comment===null||typeof row.comment==="string"&&row.comment.length<=1800));
}
const number=new Intl.NumberFormat("fa-IR");

export function mount(account,onUnauthorized){
    if(!account||document.body.dataset.role!=="manager")return;
    const nav=el("nav",{"aria-label":"نظرهای خصوصی مشتریان"});
    const open=el("button",{id:prefix+"-open",type:"button",class:"secondary",
        "aria-controls":prefix+"-panel","aria-expanded":"false"},"نظرهای خصوصی مشتریان");
    const panel=el("section",{id:prefix+"-panel",hidden:"","aria-labelledby":prefix+"-title"});
    const title=el("h3",{id:prefix+"-title",tabindex:"-1"},"نظرهای خصوصی مشتریان به تفکیک شعبه");
    const scopeNote=el("p",{},"هر شعبه حداکثر ۱۰۰ ارزیابی اخیر را نشان می‌دهد. نام و شناسهٔ مشتری نمایش داده نمی‌شود.");
    const label=el("label",{for:prefix+"-branch"},"شعبه");
    const select=el("select",{id:prefix+"-branch"});
    const starFilter=el("select",{id:prefix+"-stars",disabled:""});
    starFilter.append(el("option",{value:""},"همهٔ امتیازها"),...Array.from({length:5},(_,i)=>
        el("option",{value:String(i+1)},number.format(i+1)+" از ۵ ستاره")));
    const starLabel=el("label",{for:starFilter.id},"فیلتر تعداد ستاره");
    const refresh=el("button",{id:prefix+"-refresh",type:"button",class:"secondary"},"به‌روزرسانی");
    const scope=el("p",{id:prefix+"-scope"});
    const status=el("p",{id:prefix+"-status",role:"status"});
    const rows=el("ul",{id:prefix+"-rows","aria-label":"ارزیابی‌های مجاز"});
    nav.append(open);panel.append(title,scopeNote,label,select,starLabel,starFilter,refresh,scope,status,rows);
    let epoch=0,inflight,pageHidden=false,known=new Set();
    const eligible=()=>!pageHidden&&!document.hidden&&!account.hidden&&document.body.dataset.role==="manager";
    function clear(){
        epoch++;inflight?.abort();known=new Set();select.replaceChildren();rows.replaceChildren();scope.textContent="";status.textContent="";
        panel.hidden=true;open.setAttribute("aria-expanded","false");
        select.disabled=true;starFilter.value="";starFilter.disabled=true;refresh.disabled=false;
    }
    function hide(restoreIfBody=false){
        const focused=nav.contains(document.activeElement)||panel.contains(document.activeElement)||(restoreIfBody&&document.activeElement===document.body);
        clear();nav.remove();panel.remove();
        if(focused&&eligible())account.querySelector("#portal-logout")?.focus();
    }
    function current(token){return epoch===token&&eligible();}
    function permission(response,token){
        if(!current(token))return false;
        if(response.status===401){hide(true);onUnauthorized();return false;}
        if(response.status===403){hide(true);return false;}
        return true;
    }
    async function readBranches(visibilityOnly=false){
        if(!eligible()){hide();return;}
        if(visibilityOnly)hide();
        else if(!nav.isConnected||!panel.isConnected)return;
        inflight?.abort();const signal=(inflight=new AbortController()).signal;
        const active=++epoch,prior=select.value;
        known=new Set();
        if(!visibilityOnly){
            rows.replaceChildren();select.replaceChildren();scope.textContent="";
            status.textContent="در حال دریافت شعبه‌ها…";select.disabled=true;starFilter.disabled=true;refresh.disabled=true;
        }
        try{
            const r=await fetch(base,{...options,signal});
            if(!permission(r,active))return;
            if(r.status!==200||r.redirected)throw Error();
            const data=await r.json();
            if(!current(active))return;
            if(!validBranches(data))throw Error();
            const branches=data.branches;
            if(!nav.isConnected)account.append(nav,panel);
            if(visibilityOnly)return;
            known=new Set(branches.map(b=>b.id.toLowerCase()));
            scope.textContent=data.truncated?"۱۰۰ شعبهٔ اول در محدودهٔ این حساب نمایش داده شده‌اند.":"";
            select.replaceChildren(el("option",{value:""},"شعبه را انتخاب کنید"),...branches.map(b=>el("option",{value:b.id},b.name)));
            const retained=branches.find(b=>b.id.toLowerCase()===prior.toLowerCase());
            if(retained)select.value=retained.id;
            else starFilter.value="";
            select.disabled=false;
            if(isId(select.value))await readRatings();
            else status.textContent="برای دیدن ارزیابی‌ها، شعبه را انتخاب کنید.";
        }catch{
            if(current(active)){if(visibilityOnly)hide(true);else status.textContent="فهرست شعبه‌ها دریافت نشد؛ دوباره تلاش کنید.";}
        }finally{if(current(active))refresh.disabled=false;}
    }
    async function readRatings(){
        if(!eligible()||!nav.isConnected||!panel.isConnected){hide();return;}
        inflight?.abort();const signal=(inflight=new AbortController()).signal;
        const active=++epoch,id=select.value,stars=starFilter.value,allowed=isId(id)&&known.has(id.toLowerCase());
        starFilter.disabled=!allowed;
        rows.replaceChildren();
        if(!allowed||stars&&!/^[1-5]$/.test(stars)){status.textContent="برای دیدن ارزیابی‌ها، شعبه را انتخاب کنید.";refresh.disabled=false;return;}
        status.textContent="در حال دریافت ارزیابی‌ها…";
        try{
            const url=base+"/"+encodeURIComponent(id)+(stars?"?"+new URLSearchParams({stars}):"");
            const r=await fetch(url,{...options,signal});
            if(!permission(r,active))return;
            if(r.status===404){select.value="";await readBranches();return;}
            if(r.status!==200||r.redirected)throw Error();
            const data=await r.json();
            if(!current(active))return;
            if(!validRatings(data,stars))throw Error();
            rows.replaceChildren(...data.ratings.map(r=>{
                const li=el("li");
                li.append(el("strong",{},number.format(r.stars)+" از ۵ ستاره"));
                if(r.comment)li.append(el("p",{dir:"auto"},r.comment));
                return li;
            }));
            status.textContent=data.ratings.length?"":stars?"ارزیابی‌ای با این تعداد ستاره پیدا نشد.":"هنوز ارزیابی‌ای برای این شعبه ثبت نشده است.";
        }catch{if(current(active))status.textContent="ارزیابی‌ها دریافت نشد؛ دوباره تلاش کنید.";}
        finally{if(current(active))refresh.disabled=false;}
    }
    const reevaluate=()=>void readBranches(true);
    new MutationObserver(reevaluate).observe(account,{attributes:true,attributeFilter:["hidden"]});
    new MutationObserver(reevaluate).observe(document.body,{attributes:true,attributeFilter:["data-role"]});
    document.addEventListener("visibilitychange",reevaluate);
    window.addEventListener("pagehide",()=>{pageHidden=true;hide();});
    window.addEventListener("pageshow",()=>{pageHidden=false;reevaluate();});
    void readBranches(true);
    open.addEventListener("click",()=>{
        if(!eligible()||!nav.isConnected){hide();return;}
        if(!panel.hidden){clear();open.focus();return;}
        panel.hidden=false;open.setAttribute("aria-expanded","true");title.focus();void readBranches();
    });
    refresh.addEventListener("click",()=>void readBranches());
    select.addEventListener("change",()=>{starFilter.value="";void readRatings();});
    starFilter.addEventListener("change",()=>void readRatings());
}
