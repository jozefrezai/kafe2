"use strict";
(()=>{
    const $=id=>document.getElementById(id);
    const panel=$("app-tools"), opener=$("app-tools-open"), note=$("app-install-note");
    const install=$("app-install"), update=$("app-update");
    let captured=null,registration=null,acceptingUpdate=false,returnTo=null;
    const active=()=>matchMedia("(display-mode: standalone)").matches||navigator.standalone===true;
    function help(){
        install.hidden=!captured||active();
        if(registration?.waiting)note.textContent="نسخهٔ جدید آماده است. بعد از پایان رزرو آزمایشی، صفحه را به‌روز کنید.";
        else if(active())note.textContent="کافه‌یاب اکنون به‌شکل برنامه باز است.";
        else if(captured)note.textContent="برای اضافه کردن کافه‌یاب به صفحهٔ اصلی، نصب برنامه را بزنید.";
        else note.textContent="گزینهٔ نصب برنامه یا افزودن به صفحهٔ اصلی را در منوی مرورگر بررسی کنید.";
        update.hidden=!registration?.waiting;
    }
    function close(){
        panel.hidden=true;opener.setAttribute("aria-expanded","false");
        if(returnTo instanceof HTMLElement)returnTo.focus();
    }
    opener.addEventListener("click",()=>{
        if(!panel.hidden){close();return;}
        const account=$("account-access");if(!account.hidden)$("account-close").click();
        returnTo=opener;panel.hidden=false;opener.setAttribute("aria-expanded","true");
        help();$("app-tools-title").focus();
    });
    $("app-tools-close").addEventListener("click",close);
    for(const id of ["account-link","open-orders","open-favorites","purchase-auth"])
        $(id).addEventListener("click",()=>{if(!panel.hidden){panel.hidden=true;opener.setAttribute("aria-expanded","false");}});
    document.addEventListener("keydown",event=>{if(event.key==="Escape"&&!panel.hidden)close();});
    window.addEventListener("beforeinstallprompt",event=>{event.preventDefault();captured=event;help();});
    window.addEventListener("appinstalled",()=>{captured=null;help();});
    install.addEventListener("click",async()=>{
        if(!captured)return;
        const prompt=captured;captured=null;install.hidden=true;
        try{
            await prompt.prompt();
            const r=await prompt.userChoice;
            note.textContent=r.outcome==="accepted"?"درخواست نصب به مرورگر سپرده شد.":"نصب لغو شد؛ باز هم می‌توانید از خود سایت استفاده کنید.";
        }catch{help();}
    });
    update.addEventListener("click",()=>{
        if(!$("payment-options").hidden){note.textContent="اول پرداخت آزمایشی باز را تمام کنید؛ بعد صفحه را به‌روز کنید.";return;}
        if(!registration?.waiting){help();return;}
        acceptingUpdate=true;registration.waiting.postMessage({type:"ACTIVATE_PUBLIC_SHELL"});
        update.disabled=true;note.textContent="در حال بارگذاری نسخهٔ جدید…";
    });
    if("serviceWorker" in navigator&&window.isSecureContext){
        navigator.serviceWorker.addEventListener("controllerchange",()=>{if(acceptingUpdate)location.reload();});
        navigator.serviceWorker.register("/sw.js").then(r=>{
            registration=r;help();
            r.addEventListener("updatefound",()=>{
                const worker=r.installing;
                worker?.addEventListener("statechange",()=>{if(worker.state==="installed")setTimeout(help,30);});
            });
        }).catch(()=>help());
    }else help();
})();
