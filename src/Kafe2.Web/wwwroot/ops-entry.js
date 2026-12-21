"use strict";
(() => {
    const params=new URLSearchParams(location.search);
    const key=params.get("panel");
    const roles={owner:"Owner",marketer:"Marketer",manager:"Manager"};
    if(!Object.hasOwn(roles,key))return;
    const selected=roles[key];
    const roleName=key==="owner"?"کافه‌دار":key==="manager"?"مدیر":"بازاریاب";
    document.body.dataset.dedicated=key;
    document.title="کافه‌یاب | پنل "+roleName;
    const $=id=>document.getElementById(id);
    const screen=$("role-signin"), form=$("role-login"), secret=$("role-password"), message=$("role-login-message");
    const submit=$("role-submit"), reveal=$("role-reveal"), google=$("role-google");
    $("role-login-title").textContent="ورود "+roleName;
    $("role-story-title").textContent=key==="owner"?"کافه‌ات را یکجا مدیریت کن":"از معرفی کافه تا اولین تخفیف";
    $("role-story-copy").textContent=key==="owner"?"رزروها، منو، میزها و تسویه‌های هر شعبه در یک صفحه.":"پرونده‌ها، تخفیف‌ها و پورسانتت را در یک صفحه دنبال کن.";
    $("role-session-name").textContent="پنل "+roleName;
    screen.hidden=false;
    if(key==="manager"){
        $("role-story-title").textContent="بررسی و انتشار کافه‌ها";
        $("role-story-copy").textContent="پروندهٔ کافه و پیشنهاد آن را از این پنل بررسی کن.";
    }
    reveal.addEventListener("click",()=>{
        const visible=secret.type==="password";secret.type=visible?"text":"password";
        reveal.textContent=visible?"پنهان":"نمایش";reveal.setAttribute("aria-pressed",String(visible));
    });
    if(key==="marketer"){
        fetch("/api/discovery/ops/google/status",{cache:"no-store"}).then(r=>r.ok?r.json():null).then(cfg=>{
            if(cfg?.enabled){google.href="/api/discovery/ops/google/start";google.hidden=false;}
        }).catch(()=>{});
    }
    let signing=false;
    document.addEventListener("kafe:ops-session",event=>{
        const active=event.detail?.role===selected;
        screen.hidden=active;
        if(!active&&document.body.dataset.wasSigned){
            delete document.body.dataset.wasSigned;
            $("role-username").focus();
        }
        if(active)document.body.dataset.wasSigned="1";
    });
    form.addEventListener("submit",async e=>{
        e.preventDefault();if(signing)return;
        signing=true;submit.disabled=true;
        const body={role:selected,username:$("role-username").value.trim(),password:secret.value};
        secret.value="";secret.type="password";reveal.textContent="نمایش";reveal.setAttribute("aria-pressed","false");
        message.textContent="در حال ورود…";
        try{
            const r=await fetch("/api/discovery/ops/signin",{method:"POST",cache:"no-store",
                headers:{"Content-Type":"application/json"},body:JSON.stringify(body)});
            if(r.status===401){message.textContent="نام کاربری یا رمز عبور درست نیست.";secret.focus();return;}
            if(!r.ok||((await r.json()).role!==selected))throw Error();
            await window.kafeOpsRead();
            if(!screen.hidden)throw Error();
            message.textContent="";
            $("role-title").focus();
        }catch{message.textContent="ورود انجام نشد. دوباره تلاش کن.";}
        finally{body.password="";submit.disabled=false;signing=false;}
    });
})();

