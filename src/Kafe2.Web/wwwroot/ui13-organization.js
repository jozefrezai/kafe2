"use strict";
(() => {
    const by=id=>document.getElementById(id);
    document.querySelectorAll(".role-auth input[required]").forEach(field=>{
        field.addEventListener("invalid",()=>{
            const label=field.labels[0]?.textContent.trim()||"این فیلد";
            field.setCustomValidity(field.validity.valueMissing ? label+" را وارد کنید." :
                field.validity.tooShort ? label+" باید دست‌کم "+field.minLength.toLocaleString("fa-IR")+" نویسه باشد." :
                label+" را بررسی کنید.");
        });
        field.addEventListener("input",()=>field.setCustomValidity(""));
    });
    const form=by("portal-form"),account=by("portal-account"),status=by("portal-status"),
        recovery=by("portal-recovery"),list=by("portal-sessions"),password=by("portal-password"),reveal=by("portal-reveal"),
        revoke=by("portal-revoke"),signout=by("portal-logout"),submit=by("portal-submit");
    const api="/ui13/organization/"+document.body.dataset.role;
    const time=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:"Asia/Tehran"});
    let pending=false;
    const post=(path,input={})=>fetch(api+path,{method:"POST",cache:"no-store",
        headers:{"Content-Type":"application/json"},body:JSON.stringify(input)});
    function showSecret(visible){
        password.type=visible?"text":"password";
        reveal.setAttribute("aria-pressed",String(visible));
        reveal.textContent=visible?"پنهان کردن رمز":"نمایش رمز";
    }
    function hideSecret(){showSecret(false);}
    reveal.addEventListener("click",()=>showSecret(password.type==="password"));
    const branches=by("portal-branches"),branchLinks=by("portal-branch-links"),branchInfo=by("portal-branch-info");
    let branchGeneration=0;
    async function readOwnerBranches(){
        if(document.body.dataset.role!=="owner")return;
        const generation=++branchGeneration;
        const response=await fetch(api+"/branches",{cache:"no-store"});
        if(generation!==branchGeneration||account.hidden)return;
        if(!response.ok){branches.hidden=true;return;}
        const items=await response.json();
        if(generation!==branchGeneration||account.hidden)return;
        branchLinks.replaceChildren(...items.map(item=>{
            const li=document.createElement("li"),button=document.createElement("button");
            button.type="button";button.className="secondary";button.textContent=item.name;
            button.addEventListener("click",async()=>{
                const selection=++branchGeneration;
                branchInfo.textContent="در حال دریافت اطلاعات…";
                try{
                    const detail=await fetch(api+"/branches/"+encodeURIComponent(item.id),{cache:"no-store"});
                    if(!detail.ok)throw Error();
                    const data=await detail.json();
                    if(selection===branchGeneration&&!account.hidden)
                        branchInfo.textContent=data.name+" · "+(data.isPublic?"منتشر شده":"هنوز منتشر نشده");
                }catch{
                    if(selection===branchGeneration&&!account.hidden)branchInfo.textContent="دریافت اطلاعات شعبه ممکن نیست.";
                }
            });
            li.append(button);return li;
        }));
        branchInfo.textContent=items.length?"":"شعبه‌ای برای این حساب ثبت نشده است.";
        branches.hidden=false;
    }
    const alternate=by("portal-alternate-roles"),rolesList=by("portal-role-links");
    let roleGeneration=0;
    async function readAlternateRoles(){
        const generation=++roleGeneration;
        alternate.hidden=true;rolesList.replaceChildren();
        const response=await fetch(api+"/alternate-roles",{cache:"no-store"});
        if(!response.ok)return;
        const paths=await response.json();
        if(generation!==roleGeneration||account.hidden)return;
        const title={ "/admin/login":"مدیر", "/marketer/login":"بازاریاب", "/owner/login":"کافه‌دار" };
        rolesList.replaceChildren(...paths.filter(p=>Object.hasOwn(title,p)).map(p=>{
            const li=document.createElement("li"),a=document.createElement("a");
            a.href=p;a.textContent="ورود "+title[p];li.append(a);return li;
        }));
        alternate.hidden=!rolesList.childElementCount;
    }
    function closed(){roleGeneration++;alternate.hidden=true;rolesList.replaceChildren();branchGeneration++;branches.hidden=true;branchLinks.replaceChildren();branchInfo.textContent="";account.hidden=true;form.hidden=false;recovery.hidden=false;list.replaceChildren();revoke.disabled=true;}
    async function read(){
        const r=await fetch(api+"/sessions",{cache:"no-store"});
        if(r.status===401){closed();return false;}
        if(!r.ok)throw Error();
        const {sessions,lastSuccessfulLoginUtc}=await r.json();
        if(!sessions.some(x=>x.isCurrent)){closed();return false;}
        const latest=by("portal-last-login");
        latest.dateTime=lastSuccessfulLoginUtc;latest.textContent=time.format(new Date(lastSuccessfulLoginUtc));
        list.replaceChildren(...sessions.map(s=>{
            const li=document.createElement("li");
            li.textContent=(s.isCurrent?"این نشست":"نشست دیگر")+" · ورود "+time.format(new Date(s.issuedUtc))+
                " · پایان "+time.format(new Date(s.expiresUtc));
            return li;
        }));
        revoke.disabled=!sessions.some(x=>!x.isCurrent);
        account.hidden=false;form.hidden=true;recovery.open=false;recovery.hidden=true;void readOwnerBranches().catch(()=>{branches.hidden=true;});
        void readAlternateRoles().catch(()=>{});return true;
    }
    form.addEventListener("submit",async e=>{
        e.preventDefault();if(pending)return;
        pending=true;submit.disabled=true;
        const code=by("portal-code");
        const body={login:by("portal-login").value.trim(),password:password.value,
            code:code.value.replace(/[۰-۹٠-٩]/g,c=>String(c.charCodeAt(0)%16)),rememberBrowser:form.elements.rememberBrowser.checked};
        password.value="";code.value="";hideSecret();
        status.textContent="در حال ورود…";
        try{
            const r=await post("/signin",body);
            if(r.status===401){status.textContent="ورود انجام نشد. اطلاعات حساب و کد را بررسی کنید.";return;}
            if(r.status===429){status.textContent="تلاش‌های زیادی انجام شد. چند لحظه بعد دوباره امتحان کنید.";return;}
            if(!r.ok||!await read())throw Error();
            status.textContent="وارد حساب شدید.";by("portal-account-title").focus();
        }catch{status.textContent="ورود تأیید نشد. دوباره تلاش کنید.";}
        finally{body.password="";body.code="";submit.disabled=false;pending=false;}
    });
    recovery.addEventListener("toggle",()=>{
        if(!recovery.open)return;
        hideSecret();
        const login=by("recovery-login");
        if(!login.value){
            login.value=by("portal-login").value;
            login.setCustomValidity("");
        }
    });
    by("portal-recovery-form").addEventListener("submit",async e=>{
        e.preventDefault();if(pending)return;
        pending=true;
        const button=by("recovery-submit"), backup=by("recovery-backup"),
            code=by("recovery-otp"), newPassword=by("recovery-password");
        const body={login:by("recovery-login").value.trim(),backupCode:backup.value.trim(),
            code:code.value.replace(/[۰-۹٠-٩]/g,c=>String(c.charCodeAt(0)%16)),newPassword:newPassword.value};
        button.disabled=true;submit.disabled=true;
        backup.value="";code.value="";newPassword.value="";
        status.textContent="در حال بررسی بازیابی…";
        try {
            const r=await post("/recover",body);
            if(r.status===429){status.textContent="تلاش‌های زیادی انجام شد. بعداً دوباره امتحان کنید.";return;}
            if(r.status===401){status.textContent="بازیابی تأیید نشد. اطلاعات حساب و هر دو کد را بررسی کنید.";return;}
            if(r.status!==204)throw Error();
            recovery.open=false;by("portal-login").value=body.login;by("portal-login").setCustomValidity("");
            status.textContent="رمز جدید ثبت شد. با رمز تازه و کد بعدی وارد شوید.";
            by("portal-password").focus();
        }catch{status.textContent="بازیابی تأیید نشد. دوباره تلاش کنید.";}
        finally{body.backupCode="";body.code="";body.newPassword="";button.disabled=false;submit.disabled=false;pending=false;}
    });
    revoke.addEventListener("click",async()=>{
        if(pending)return;
        pending=true;revoke.disabled=true;signout.disabled=true;
        try{
            const r=await post("/revoke-others");
            if(r.status===401){closed();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";return;}
            if(!r.ok||!await read())throw Error();
            status.textContent="نشست‌های دیگر بسته شدند.";
        }catch{status.textContent="خروج از نشست‌های دیگر تأیید نشد. صفحه را بازخوانی کنید.";}
        finally{pending=false;signout.disabled=false;}
    });
    signout.addEventListener("click",async()=>{
        if(pending)return;
        pending=true;signout.disabled=true;
        try{
            if(!(await post("/signout")).ok)throw Error();
            closed();form.reset();hideSecret();status.textContent="از حساب خارج شدید.";by("portal-login").focus();
        }catch{status.textContent="خروج تأیید نشد؛ دوباره تلاش کنید.";}
        finally{pending=false;signout.disabled=false;}
    });
    read().catch(()=>{status.textContent="وضعیت ورود دریافت نشد."});
})();
