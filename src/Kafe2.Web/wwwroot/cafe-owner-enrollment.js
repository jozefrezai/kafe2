"use strict";
(() => {
    const login=document.getElementById("enroll-login"),profile=document.getElementById("enroll-profile");
    const status=document.getElementById("enroll-status"),base="/api/discovery/cafe-enrollment";
    const reveal=document.getElementById("enroll-reveal"),secret=login.elements.password;
    function showSecret(visible){
        secret.type=visible?"text":"password";
        reveal.setAttribute("aria-pressed",String(visible));
    }
    reveal.addEventListener("click",()=>showSecret(secret.type==="password"));
    async function request(url,body){
        return fetch(base+url,body===undefined?{cache:"no-store"}:{cache:"no-store",method:"POST",
            headers:{"Content-Type":"application/json"},body:JSON.stringify(body)});
    }
    const workspace=document.createElement("a");
    workspace.href="/ops.html";
    workspace.className="secondary";
    workspace.textContent="ورود به پنل همین کافه";
    workspace.hidden=true;
    profile.append(workspace);
    function signedOut(){workspace.hidden=true;showSecret(false);secret.value="";profile.hidden=true;profile.reset();document.getElementById("enroll-cafe").textContent="";login.hidden=false;}
    function unavailable(){
        signedOut();login.hidden=true;
        status.textContent="سرویس امن تکمیل پرونده فعلاً در دسترس نیست. کمی بعد دوباره صفحه را باز کنید.";
    }
    async function read(){
        const r=await request("/profile");
        if(r.status===401){signedOut();return false;}
        if(!r.ok){unavailable();return false;}
        const d=await r.json();document.getElementById("enroll-cafe").textContent=d.cafeName;
        for(const k of ["ownerName","contactPhone","description"])profile.elements[k].value=d[k]??"";
        login.hidden=true;profile.hidden=false;workspace.hidden=!d.sharedJourney;return true;
    }
    login.addEventListener("submit",async e=>{
        e.preventDefault();const button=login.querySelector("button[type=submit]");
        button.disabled=true;status.textContent="در حال ورود…";
        const data={login:login.elements.login.value.trim(),password:login.elements.password.value};
        login.elements.password.value="";showSecret(false);
        try{
            const r=await request("/signin",data);
            if(r.status===503){unavailable();return;}
            if(r.ok&&!await read())return;
            status.textContent=r.ok?"وارد پروندهٔ کافه شدید.":r.status===429?
                "تلاش‌های زیادی انجام شده؛ یک دقیقه دیگر دوباره امتحان کنید.":"ورود انجام نشد. نام کاربری و رمز را بررسی کنید و از لینک ورود همان پنلی که حساب را ساخته استفاده کنید.";
        }catch{status.textContent="ارتباط با برنامه برقرار نشد.";}
        finally{data.password="";button.disabled=false;}
    });
    profile.addEventListener("submit",async e=>{
        e.preventDefault();const button=profile.querySelector("button[type=submit]");button.disabled=true;
        try{
            const r=await request("/profile",{ownerName:profile.elements.ownerName.value,
                contactPhone:profile.elements.contactPhone.value,description:profile.elements.description.value});
            if(r.status===503){status.textContent="سرویس در دسترس نیست. پیش‌نویس ذخیره نشد؛ دوباره تلاش کنید.";return;}
            if(r.status===401)signedOut();
            status.textContent=r.ok?"پیش‌نویس خصوصی ذخیره شد.":r.status===401?"نشست پایان یافته؛ دوباره وارد شوید.":"اطلاعات ذخیره نشد؛ فیلدها را بررسی کنید.";
        }catch{status.textContent="ارتباط با برنامه برقرار نشد.";}finally{button.disabled=false;}
    });
    document.getElementById("enroll-logout").addEventListener("click",async()=>{
        try{if(!(await request("/logout",{})).ok)throw Error();signedOut();status.textContent="از پرونده خارج شدید.";}
        catch{status.textContent="خروج تأیید نشد؛ دوباره تلاش کنید.";}
    });
    read().catch(()=>{status.textContent="اتصال به برنامه برقرار نشد.";});
})();