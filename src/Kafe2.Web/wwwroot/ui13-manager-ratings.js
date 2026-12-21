const prefix="manager-ratings";
const base="/ui13/organization/manager/ratings/branches";
function el(tag,props={},text=""){
    const node=document.createElement(tag);
    for(const [key,value] of Object.entries(props))node.setAttribute(key,value);
    if(text)node.textContent=text;
    return node;
}
const isId=x=>typeof x==="string"&&/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(x);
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
    let epoch=0;
    function clear(){
        epoch++;select.replaceChildren();rows.replaceChildren();scope.textContent="";status.textContent="";
        panel.hidden=true;open.setAttribute("aria-expanded","false");
        select.disabled=true;starFilter.value="";starFilter.disabled=true;refresh.disabled=false;
    }
    function hide(restoreIfBody=false){
        const focused=nav.contains(document.activeElement)||panel.contains(document.activeElement)||(restoreIfBody&&document.activeElement===document.body);
        clear();nav.remove();panel.remove();
        if(focused&&!account.hidden)account.querySelector("#portal-logout")?.focus();
    }
    function current(token){return epoch===token&&!account.hidden;}
    function permission(response,token){
        if(!current(token))return false;
        if(response.status===401){onUnauthorized();return false;}
        if(response.status===403){hide(true);return false;}
        return true;
    }
    async function readBranches(visibilityOnly=false){
        if(account.hidden){hide();return;}
        const active=++epoch;
        const prior=select.value;
        if(!visibilityOnly){
            rows.replaceChildren();select.replaceChildren();scope.textContent="";
            status.textContent="در حال دریافت شعبه‌ها…";select.disabled=true;refresh.disabled=true;
        }
        try{
            const r=await fetch(base,{cache:"no-store"});
            if(!permission(r,active))return;
            if(!r.ok)throw Error();
            const data=await r.json();
            if(!current(active))return;
            const branches=data.branches;
            if(!Array.isArray(branches)||branches.length===0||branches.some(b=>!isId(b?.id)||typeof b.name!=="string"))throw Error();
            if(!nav.isConnected)account.append(nav,panel);
            if(visibilityOnly)return;
            scope.textContent=data.truncated?"۱۰۰ شعبهٔ اول در محدودهٔ این حساب نمایش داده شده‌اند.":"";
            select.replaceChildren(el("option",{value:""},"شعبه را انتخاب کنید"),...branches.map(b=>el("option",{value:b.id},b.name)));
            if(branches.some(b=>b.id===prior))select.value=prior;
            select.disabled=false;
            if(isId(select.value))await readRatings();
            else status.textContent="برای دیدن ارزیابی‌ها، شعبه را انتخاب کنید.";
        }catch{
            if(current(active)&&!visibilityOnly)status.textContent="فهرست شعبه‌ها دریافت نشد؛ دوباره تلاش کنید.";
        }finally{if(current(active))refresh.disabled=false;}
    }
    async function readRatings(){
        const active=++epoch,id=select.value,stars=starFilter.value;
        starFilter.disabled=!isId(id);
        rows.replaceChildren();
        if(!isId(id)){status.textContent="برای دیدن ارزیابی‌ها، شعبه را انتخاب کنید.";refresh.disabled=false;return;}
        status.textContent="در حال دریافت ارزیابی‌ها…";
        try{
            const url=base+"/"+encodeURIComponent(id)+(stars?"?"+new URLSearchParams({stars}):"");
            const r=await fetch(url,{cache:"no-store"});
            if(!permission(r,active))return;
            if(r.status===404){select.value="";await readBranches();return;}
            if(!r.ok)throw Error();
            const data=await r.json();
            if(!current(active))return;
            if(!Array.isArray(data.ratings)||data.ratings.some(r=>!Number.isInteger(r.stars)||r.stars<1||r.stars>5||
                (stars&&r.stars!==Number(stars))||(r.comment!==null&&typeof r.comment!=="string")))throw Error();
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
    new MutationObserver(()=>void readBranches(true)).observe(account,{attributes:true,attributeFilter:["hidden"]});
    void readBranches(true);
    open.addEventListener("click",()=>{
        if(!panel.hidden){clear();open.focus();return;}
        panel.hidden=false;open.setAttribute("aria-expanded","true");title.focus();void readBranches();
    });
    refresh.addEventListener("click",()=>void readBranches());
    select.addEventListener("change",()=>{starFilter.value="";void readRatings();});
    starFilter.addEventListener("change",()=>void readRatings());
}
