"use strict";
(() => {
    const by=id=>document.getElementById(id);
    const open=by("ops-sessions-open"),panel=by("ops-sessions"),close=by("ops-sessions-close"),
        list=by("ops-sessions-list"),status=by("ops-sessions-status"),revoke=by("ops-sessions-revoke");
    const api="/api/discovery/ops/account/sessions";
    const date=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:"Asia/Tehran"});
    let role=null, revision=0;
    function clear(){
        revision++;list.replaceChildren();status.textContent="";revoke.disabled=true;
    }
    function dismiss(){
        if(panel.open)panel.close();
        clear();
    }
    document.addEventListener("kafe:ops-session",e=>{
        const next=e.detail?.role ?? null;
        if(next!==role)dismiss();
        role=next;open.hidden=!role;
    });
    async function read(version,notice=""){
        const response=await fetch(api,{cache:"no-store"});
        if(version!==revision)return;
        if(response.status===401){list.replaceChildren();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";return;}
        if(!response.ok)throw Error();
        const result=await response.json();
        if(version!==revision)return;
        const rows=result.sessions;
        if(!Array.isArray(rows)||!rows.some(x=>x.isCurrent)){
            list.replaceChildren();status.textContent="نشست جاری تأیید نشد؛ دوباره وارد شوید.";return;
        }
        list.replaceChildren(...rows.map(s=>{
            const li=document.createElement("li");
            li.textContent=(s.isCurrent?"این نشست":"نشست دیگر")+" · ورود "+date.format(new Date(s.issuedUtc))+
                " · پایان "+date.format(new Date(s.expiresUtc));
            return li;
        }));
        revoke.disabled=!rows.some(x=>!x.isCurrent);
        status.textContent=notice || (revoke.disabled?"نشست فعال دیگری ندارید.":"با خروج از نشست‌های دیگر، این نشست باز می‌ماند.");
    }
    open.addEventListener("click",()=>{
        if(!role||panel.open)return;
        clear();panel.showModal();close.focus();
        const now=revision;status.textContent="در حال خواندن نشست‌ها…";
        read(now).catch(()=>{if(now===revision)status.textContent="نشست‌ها دریافت نشدند. دوباره تلاش کنید.";});
    });
    close.addEventListener("click",dismiss);
    panel.addEventListener("cancel",e=>{e.preventDefault();dismiss();});
    panel.addEventListener("close",()=>{if(role&&!panel.open)open.focus();});
    revoke.addEventListener("click",async()=>{
        if(revoke.disabled||!panel.open)return;
        const now=++revision;revoke.disabled=true;status.textContent="در حال خروج از نشست‌های دیگر…";
        try{
            const r=await fetch(api+"/revoke-others",{method:"POST",cache:"no-store",
                headers:{"Content-Type":"application/json"},body:"{}"});
            if(now!==revision)return;
            if(r.status===401){list.replaceChildren();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";return;}
            if(!r.ok)throw Error();
            await read(now,"از نشست‌های دیگر خارج شدید.");
        }catch{if(now===revision)status.textContent="خروج تأیید نشد. پنجره را ببندید و دوباره وضعیت را بررسی کنید.";}
    });
})();
