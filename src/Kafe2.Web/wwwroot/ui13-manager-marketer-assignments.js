"use strict";
(() => {
    if(document.body.dataset.role!=="manager")return;
    const by=id=>document.getElementById(id);
    const nav=by("manager-assignments-nav"), button=by("manager-assignments-toggle"),
        list=by("manager-assignments-list"), status=by("manager-assignments-status"), account=by("portal-account");
    const form=by("manager-assignments-filter"), query=by("manager-assignments-branch");
    const writer=by("manager-delegation-form"), branch=by("manager-delegation-branch"),
        user=by("manager-delegation-user"), permission=by("manager-delegation-permission"),
        action=by("manager-delegation-action"), confirm=by("manager-delegation-confirm"),
        feedback=by("manager-delegation-status");
    const endpoint="/ui13/organization/manager/marketer-assignments";
    const guid=/^(?!0{8}(?:-0{4}){3}-0{12}$)[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i;
    let running, write, retry, currentPrefix="";
    const listed=new Set();
    const available=()=>document.body.dataset.role==="manager"&&!account.hidden&&!document.hidden;
    const exact=(value,keys)=>value!==null&&typeof value==="object"&&!Array.isArray(value)&&
        Object.keys(value).sort().join(",")===keys;
    function lock(value){
        for(const control of writer.elements)control.disabled=value;
        form.querySelector("button").disabled=value;button.disabled=value;
    }
    function clearWriter(){
        write?.abort();write=undefined;retry=undefined;
        writer.reset();writer.hidden=true;listed.clear();branch.replaceChildren();feedback.textContent="";lock(false);
    }
    writer.addEventListener("input",e=>{if(e.target!==confirm&&!write){confirm.checked=false;retry=undefined;}});
    function clear(){
        running?.abort();running=undefined;
        nav.hidden=true;form.hidden=true;query.value="";button.setAttribute("aria-expanded","false");list.replaceChildren();status.textContent="";clearWriter();
    }
    async function refresh(expand=false,prefix="",notice=""){
        clear();
        if(!available())return;
        const request=new AbortController();running=request;
        const current=()=>running===request&&available();
        if(expand){nav.hidden=false;form.hidden=false;currentPrefix=prefix;query.value=prefix;button.setAttribute("aria-expanded","true");status.textContent=(notice?notice+" ":"")+"در حال دریافت واگذاری‌ها…";}
        try{
            const r=await fetch(endpoint+(expand?(prefix?"?"+new URLSearchParams({branch:prefix}):""):"?access"),{
                cache:"no-store",credentials:"same-origin",redirect:"error",signal:request.signal
            });
            if(!current())return;
            if(r.status===401||r.status===403){clear();return;}
            if(!expand){nav.hidden=r.status!==204;return;}
            if(r.status!==200)throw Error();
            const data=await r.json();
            if(!exact(data,"branches,truncated"))throw Error();
            const {branches,truncated}=data;
            if(!current())return;
            const count=x=>Number.isSafeInteger(x)&&x>=0&&x<=2147483647;
            if(typeof truncated!=="boolean"||!Array.isArray(branches)||branches.length>100||
                (truncated&&branches.length!==100)||
                !branches.every(b=>exact(b,"commission,draft,id,name")&&typeof b.id==="string"&&guid.test(b.id)&&typeof b.name==="string"&&
                    b.name.trim().length>0&&b.name.length<=160&&
                    !/[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069\ufeff]/.test(b.name)&&
                    count(b.draft)&&count(b.commission))||
                new Set(branches.map(b=>b.id.toLowerCase())).size!==branches.length)throw Error();
            if(branches.length===0){status.textContent=(notice?notice+" ":"")+"شعبه‌ای در محدودهٔ دسترسی شما پیدا نشد.";return;}
            branch.append(new Option("شعبه را انتخاب کنید",""));
            for(const b of branches){listed.add(b.id);branch.append(new Option(b.name,b.id));}
            writer.hidden=false;feedback.textContent=notice?notice+" گزارش شعبه به‌روز شد.":"";
            const number=n=>n.toLocaleString("fa-IR");
            list.replaceChildren(...branches.map(b=>{
                const li=document.createElement("li"), name=document.createElement("bdi");
                name.textContent=b.name;
                li.append(name,"؛ بازاریاب دارای مجوز پیش‌نویس: "+number(b.draft)+
                    "؛ بازاریاب دارای مجوز تنظیم پورسانت: "+number(b.commission));
                return li;
            }));
            status.textContent="مجوزهای فعلی همین شعبه، جدا از معرفی اولیهٔ کافه. منشأ مجوزها در این فهرست مشخص نیست. فقط واگذاری‌های ثبت‌شده از همین پنل قابل لغو هستند."+(truncated?" ۱۰۰ شعبهٔ اول نمایش داده شده‌اند.":"");
        }catch{if(current())status.textContent=(notice?notice+" ":"")+"دریافت واگذاری‌ها ممکن نشد. دوباره تلاش کنید.";}
    }
    form.addEventListener("submit",e=>{
        e.preventDefault();
        if(!form.hidden&&!write&&available()) {
            void refresh(true,query.value.trim());
            query.focus();
        }
    });
    writer.addEventListener("submit",async e=>{
        e.preventDefault();
        if(!available()||writer.hidden||write||!confirm.checked||!listed.has(branch.value)||!guid.test(branch.value)||!user.value.trim()||
            !["grant","revoke"].includes(action.value)||!["Offers.Draft","Commission.Configure"].includes(permission.value))return;
        const body={branchId:branch.value,userName:user.value.trim(),permission:permission.value,
            granted:action.value==="grant",confirm:true};
        const key=JSON.stringify(body), requestId=retry?.key===key?retry.id:crypto.randomUUID();
        retry={key,id:requestId};
        const issued=new AbortController();write=issued;lock(true);
        const current=()=>write===issued&&available()&&!writer.hidden;
        feedback.textContent="در حال ثبت…";
        try{
            const r=await fetch(endpoint+"/delegation",{method:"POST",cache:"no-store",credentials:"same-origin",
                redirect:"error",headers:{"Content-Type":"application/json"},body:JSON.stringify({...body,requestId}),signal:issued.signal});
            if(!current())return;
            if(r.status===401||r.status===403){clear();return;}
            if(r.ok){
                const result=await r.json();
                if(!current())return;
                // The normal writer returns a typed replay confirmation. A malformed
                // success must not discard the request ID or pretend a grant was stored.
                if(r.status!==200||!exact(result,"replay")||typeof result.replay!=="boolean")throw Error();
                await refresh(true,currentPrefix,"درخواست ثبت شد.");return;
            }
            if(r.status===404){retry=undefined;confirm.checked=false;feedback.textContent="شعبه یا واگذاری برای این حساب در دسترس نیست.";}
            else if(r.status===409){retry=undefined;confirm.checked=false;feedback.textContent="تغییر ثبت نشد. دوباره بررسی و تأیید کنید.";}
            else throw Error();
        }catch{if(current())feedback.textContent="نتیجه دریافت نشد. برای بررسی همان درخواست، دوباره ثبت را بزنید.";}
        finally{if(write===issued){write=undefined;lock(false);}}
    });
    new MutationObserver(()=>{if(!available())clear();}).observe(account,{attributes:true,attributeFilter:["hidden"]});
    new MutationObserver(()=>{if(!available())clear();else void refresh();}).observe(document.body,{attributes:true,attributeFilter:["data-role"]});
    window.KafeManagerAssignments={clear,refresh};
    button.addEventListener("click",()=>{if(!write&&available())void refresh(button.getAttribute("aria-expanded")!=="true");});
    window.addEventListener("pagehide",clear);
    window.addEventListener("pageshow",e=>{if(e.persisted)void refresh();});
    document.addEventListener("visibilitychange",()=>void refresh());
})();
