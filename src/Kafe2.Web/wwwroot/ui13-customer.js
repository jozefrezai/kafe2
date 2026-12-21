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
    const phone=by("portal-customer-phone"), proof=by("portal-customer-code"), account=by("portal-customer-account");
    const mobile=by("customer-mobile"), code=by("customer-code"), status=by("customer-status");
    const api="/ui13/customer";
    const digits=s=>s.replace(/[۰-۹٠-٩]/g,c=>String(c.charCodeAt(0)%16));
    const post=(route,data={})=>fetch(api+route,{method:"POST",cache:"no-store",
        headers:{"Content-Type":"application/json"},body:JSON.stringify(data)});
    let challenge=null,challengeMobile=null,pending=false;
    function show(view){
        phone.hidden=view!==phone;proof.hidden=view!==proof;account.hidden=view!==account;
    }
    function activity(form,busy){pending=busy;form.querySelectorAll("button").forEach(button=>button.disabled=busy);}
    const stamp=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:"Asia/Tehran"});
    const revoke=by("customer-revoke"), list=by("customer-sessions");
    let otherActive=false;
    async function readSessions(){
        const r=await fetch(api+"/sessions",{cache:"no-store"});
        if(r.status===401){list.replaceChildren();otherActive=false;revoke.disabled=true;return false;}
        if(!r.ok)throw Error();
        const {sessions,lastSuccessfulLoginUtc}=await r.json();
        if(!sessions.some(x=>x.isCurrent))return false;
        const latest=by("customer-last-login");
        latest.dateTime=lastSuccessfulLoginUtc;latest.textContent=stamp.format(new Date(lastSuccessfulLoginUtc));
        list.replaceChildren(...sessions.map(s=>{
            const li=document.createElement("li"), time=document.createElement("time");
            li.append((s.isCurrent?"این نشست":"نشست دیگر")+" · ورود ");
            time.dateTime=s.issuedUtc;time.textContent=stamp.format(new Date(s.issuedUtc));li.append(time);
            return li;
        }));
        otherActive=sessions.some(s=>!s.isCurrent);revoke.disabled=!otherActive;
        return true;
    }
    revoke.addEventListener("click",async()=>{
        if(pending||!otherActive)return;
        pending=true;revoke.disabled=true;by("customer-logout").disabled=true;
        try{
            const r=await post("/revoke-others");
            if(r.status===401){otherActive=false;show(phone);status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";return;}
            if(!r.ok||!await readSessions())throw Error();
            status.textContent="نشست‌های دیگر بسته شدند.";
        }catch{status.textContent="خروج از نشست‌های دیگر تأیید نشد.";}
        finally{pending=false;revoke.disabled=!otherActive;by("customer-logout").disabled=false;}
    });
    phone.addEventListener("submit",async e=>{
        e.preventDefault();if(pending)return;
        let value=digits(mobile.value.trim()).replace(/[\s()-]/g,"");
        if(/^09[0-9]{9}$/.test(value))value="+98"+value.slice(1);
        else if(/^00[1-9][0-9]{8,14}$/.test(value))value="+"+value.slice(2);
        if(!/^\+[1-9][0-9]{8,14}$/.test(value)){status.textContent="شمارهٔ همراه را با ۰۹ یا با پیش‌شمارهٔ کشور وارد کنید.";mobile.focus();return;}
        activity(phone,true);status.textContent="در حال درخواست کد…";
        try{
            const r=await post("/challenge",{mobile:value});
            if(r.status===429){status.textContent="برای درخواست دوبارهٔ کد، کمی صبر کنید.";return;}
            if(r.status===422){status.textContent="امکان ورود با این شماره در این محیط وجود ندارد.";return;}
            if(!r.ok)throw Error();
            ({challengeId:challenge}=await r.json());
            challengeMobile=value;
            if(!challenge)throw Error();
            show(proof);status.textContent="کد شش‌رقمی را وارد کنید.";code.focus();
        }catch{status.textContent="درخواست کد کامل نشد. دوباره تلاش کنید.";}
        finally{activity(phone,false);}
    });
    const retrySession=by("customer-session-retry");
    async function finishSignIn(){
        retrySession.hidden=true;
        show(null);
        status.textContent="در حال بررسی نشست…";
        try{
            if(!await readSessions()){
                show(phone);
                status.textContent="نشست پایان یافته است. شمارهٔ همراه را دوباره وارد کنید.";
                mobile.focus();
                return;
            }
            show(account);
            status.textContent="به حساب مشتری وارد شدید.";
            by("customer-account-title").focus();
        }catch{
            status.textContent="بررسی نشست کامل نشد. بدون دریافت کد تازه، دوباره تلاش کنید.";
            retrySession.hidden=false;
            retrySession.focus();
        }
    }
    retrySession.addEventListener("click",async()=>{
        if(pending)return;
        pending=true;
        try{await finishSignIn();}finally{pending=false;}
    });
    proof.addEventListener("submit",async e=>{
        e.preventDefault();if(pending||!challenge)return;
        const value=digits(code.value.trim());code.value="";
        if(!/^[0-9]{6}$/.test(value)){status.textContent="کد باید شش رقم داشته باشد.";return;}
        activity(proof,true);status.textContent="در حال ورود…";
        try{
            const r=await post("/signin",{challengeId:challenge,mobile:challengeMobile,code:value,rememberBrowser:proof.elements.rememberBrowser.checked});
            if(r.status===401){status.textContent="کد نادرست یا منقضی است.";code.focus();return;}
            if(!r.ok)throw Error();
            challenge=null;challengeMobile=null;proof.reset();phone.reset();
            await finishSignIn();
        }catch{status.textContent="ورود کامل نشد. دوباره تلاش کنید.";}
        finally{activity(proof,false);}
    });
    by("customer-edit").addEventListener("click",()=>{challenge=null;proof.reset();show(phone);status.textContent="";mobile.focus();});
    by("customer-logout").addEventListener("click",async()=>{
        if(pending)return;activity(account,true);
        try{
            if(!(await post("/signout")).ok)throw Error();
            show(phone);status.textContent="از حساب خارج شدید.";mobile.focus();
        }catch{status.textContent="خروج کامل نشد. دوباره تلاش کنید.";}
        finally{activity(account,false);}
    });
    (async()=>{
        try{
            show(await readSessions()?account:phone);status.textContent="";
        }catch{show(phone);status.textContent="بررسی نشست کامل نشد. دوباره تلاش کنید.";}
    })();
})();
