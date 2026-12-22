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
    const nav=by("customer-mobile-nav");
    const sessionRequest=Object.freeze({method:"GET",cache:"no-store",credentials:"same-origin",redirect:"error"});
    let sessionRevision=0, navigationRevision=0, navProof=null, navController=null, navModule=null;
    let pageActive=document.visibilityState!=="hidden", needsSessionRefresh=false;
    function clearNavigation(){
        navigationRevision++;
        navProof=null;
        navController?.clear();navController=null;
        if(nav){nav.replaceChildren();nav.hidden=true;}
    }
    function clearSessionDetails(){
        list.replaceChildren();otherActive=false;revoke.disabled=true;
        const latest=by("customer-last-login");
        latest.removeAttribute("datetime");latest.textContent="";
    }
    function resetSessionData(){
        sessionRevision++;clearNavigation();clearSessionDetails();
        return sessionRevision;
    }
    function readNavModule(){
        if(!navModule)navModule=import("/ui13-step09-mobile-nav.mjs").catch(()=>{navModule=null;return null;});
        return navModule;
    }
    async function renderNavigation(){
        const proof=navProof,ticket=navigationRevision;
        const current=()=>nav&&navProof===proof&&ticket===navigationRevision&&
            proof?.revision===sessionRevision&&pageActive&&!account.hidden;
        if(!current()||proof.rendering)return;
        proof.rendering=true;
        let candidate=null;
        try{
            const module=await readNavModule();
            if(!module||!current())return;
            let used=false;
            // The navigation controller revalidates the SAME successful session reply
            // that the account page just consumed. Never issue a second or stale GET,
            // retain the account data, or infer access from the link destination.
            candidate=module.createMobileNavigation("customer",async(path,options)=>{
                if(used||!current()||path!==api+"/sessions"||
                    options.method!=="GET"||options.cache!=="no-store"||
                    options.credentials!=="same-origin"||options.redirect!=="error")throw Error();
                used=true;
                return {status:200,json:async()=>({sessions:proof.currentFlags.map(isCurrent=>({isCurrent}))})};
            });
            const snapshot=await candidate.refresh();
            if(!current()||!snapshot.entries.length){candidate.clear();return;}
            const links=snapshot.entries.map(entry=>{
                const link=document.createElement("a");
                link.textContent=entry.label;link.href=entry.href;
                if(entry.id==="account")link.setAttribute("aria-current","page");
                link.addEventListener("click",event=>{
                    if(!current()){event.preventDefault();return;}
                    candidate.remember(entry.id);
                    if(entry.id==="account") {event.preventDefault();by("customer-account-title").focus();}
                });
                return link;
            });
            navController?.clear();navController=candidate;
            nav.replaceChildren(...links);nav.hidden=false;
        }catch{candidate?.clear();if(current())clearNavigation();}
    }
    function show(view){
        phone.hidden=view!==phone;proof.hidden=view!==proof;account.hidden=view!==account;
        if(view!==account){resetSessionData();needsSessionRefresh=false;}
        else if(pageActive&&navProof)void renderNavigation();
        else {clearNavigation();needsSessionRefresh=true;resumeAccount();}
    }
    function activity(form,busy){pending=busy;form.querySelectorAll("button").forEach(button=>button.disabled=busy);if(!busy)resumeAccount();}
    const stamp=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:"Asia/Tehran"});
    const revoke=by("customer-revoke"), list=by("customer-sessions");
    let otherActive=false;
    async function readSessions(){
        const revision=resetSessionData(), navTicket=navigationRevision;
        needsSessionRefresh=false;
        try{
            const r=await fetch(api+"/sessions",sessionRequest);
            if(revision!==sessionRevision)return null;
            if(r.status===401||r.status===403)return false;
            if(r.status!==200)throw Error();
            const payload=await r.json();
            if(revision!==sessionRevision)return null;
            const {sessions,lastSuccessfulLoginUtc}=payload??{};
            if(!Array.isArray(sessions)||!sessions.every(s=>s&&typeof s.isCurrent==="boolean"))
                throw Error();
            if(sessions.filter(s=>s.isCurrent).length!==1)return false;
            const validDate=value=>typeof value==="string"&&Number.isFinite(Date.parse(value));
            if(!validDate(lastSuccessfulLoginUtc)||!sessions.every(s=>validDate(s.issuedUtc)))throw Error();
            const latest=by("customer-last-login");
            latest.dateTime=lastSuccessfulLoginUtc;latest.textContent=stamp.format(new Date(lastSuccessfulLoginUtc));
            list.replaceChildren(...sessions.map(s=>{
                const li=document.createElement("li"), time=document.createElement("time");
                li.append((s.isCurrent?"این نشست":"نشست دیگر")+" · ورود ");
                time.dateTime=s.issuedUtc;time.textContent=stamp.format(new Date(s.issuedUtc));li.append(time);
                return li;
            }));
            otherActive=sessions.some(s=>!s.isCurrent);revoke.disabled=!otherActive;
            if(pageActive&&navTicket===navigationRevision)
                navProof={revision,currentFlags:Object.freeze(sessions.map(s=>s.isCurrent)),rendering:false};
            else needsSessionRefresh=true;
            return true;
        }catch(e){if(revision!==sessionRevision)return null;clearNavigation();throw e;}
    }
    function suspendAccount(){
        pageActive=false;
        if(!account.hidden){resetSessionData();needsSessionRefresh=true;}
        else clearNavigation();
    }
    function resumeAccount(){
        if(!pageActive||pending||account.hidden||!needsSessionRefresh)return;
        needsSessionRefresh=false;
        void revalidateAccount();
    }
    async function revalidateAccount(){
        try{
            const result=await readSessions();
            if(result===null)return;
            if(!result){show(phone);status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";return;}
            show(account);
        }catch{
            show(null);status.textContent="بررسی نشست کامل نشد. بدون دریافت کد تازه، دوباره تلاش کنید.";
            retrySession.hidden=false;
        }
    }
    revoke.addEventListener("click",async()=>{
        if(pending||!otherActive)return;
        pending=true;clearNavigation();revoke.disabled=true;by("customer-logout").disabled=true;
        try{
            const r=await post("/revoke-others");
            if(r.status===401||r.status===403){show(phone);status.textContent=r.status===401?"نشست پایان یافته؛ دوباره وارد شوید.":"دسترسی به نشست تأیید نشد؛ دوباره وارد شوید.";return;}
            if(!r.ok)throw Error();
            const result=await readSessions();
            if(result===null)return;
            if(!result){show(phone);status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";return;}
            show(account);status.textContent="نشست‌های دیگر بسته شدند.";
        }catch{status.textContent="خروج از نشست‌های دیگر تأیید نشد.";}
        finally{pending=false;revoke.disabled=!otherActive;by("customer-logout").disabled=false;resumeAccount();}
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
            const result=await readSessions();
            if(result===null)return;
            if(!result){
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
        try{await finishSignIn();}finally{pending=false;resumeAccount();}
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
        if(pending)return;activity(account,true);resetSessionData();
        try{
            const r=await post("/signout");
            if(!r.ok)throw Error();
            show(phone);status.textContent="از حساب خارج شدید.";mobile.focus();
        }catch{status.textContent="خروج کامل نشد. دوباره تلاش کنید.";}
        finally{activity(account,false);revoke.disabled=!otherActive;}
    });
    window.addEventListener("pagehide",suspendAccount);
    window.addEventListener("pageshow",event=>{
        if(event.persisted){pageActive=document.visibilityState!=="hidden";resumeAccount();}
    });
    document.addEventListener("visibilitychange",()=>{
        if(document.visibilityState==="hidden")suspendAccount();
        else {pageActive=true;resumeAccount();}
    });
    (async()=>{
        try{
            const result=await readSessions();
            if(result===null)return;
            show(result?account:phone);status.textContent="";
        }catch{show(phone);status.textContent="بررسی نشست کامل نشد. دوباره تلاش کنید.";}
    })();
})();
