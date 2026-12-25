"use strict";
const form=document.querySelector("form");
const by=id=>document.getElementById(id);
const message=by("status");
const destinations=new Map([["manager","/admin/login"],["marketer","/marketer/login"],["owner","/owner/login"]]);
// The map and dedicated portals share this non-secret color preference.
const themeKey="kafe2-color-mode";
function chooseTheme(value){
    document.documentElement.dataset.theme=value==="light"||value==="dark"?value:"auto";
}
try{chooseTheme(localStorage.getItem(themeKey));}catch{chooseTheme(null);}
window.addEventListener("storage",event=>{
    if(event.key===themeKey||event.key===null)chooseTheme(event.key===null?null:event.newValue);
});
const entrances=by("role-entrances");
if(document.body.dataset.ready==="true" && location.protocol==="https:"){
    const submit=form.querySelector("button[type=submit]"),password=by("password"),reveal=by("password-reveal");
    function showSecret(visible){
        password.type=visible?"text":"password";
        reveal.setAttribute("aria-pressed",String(visible));
        reveal.textContent=visible?"پنهان کردن رمز":"نمایش رمز";
    }
    const remask=()=>showSecret(false);
    reveal.addEventListener("click",()=>{if(!submit.disabled)showSecret(password.type==="password");});
    form.addEventListener("invalid",remask,true);
    window.addEventListener("pagehide",remask);
    window.addEventListener("blur",remask);
    document.addEventListener("visibilitychange",()=>{if(document.hidden)remask();});
    remask();
    form.addEventListener("submit",async event=>{
        event.preventDefault();
        if(submit.disabled)return;
        remask();
        const code=by("code").value.replace(/[۰-۹٠-٩]/g,d=>String(d.charCodeAt(0)&15));
        if(!/^[0-9]{6}$/.test(code)){
            message.textContent="کد شش‌رقمی را وارد کنید.";
            by("code").focus();
            return;
        }
        submit.disabled=true;reveal.disabled=true;form.setAttribute("aria-busy","true");
        message.textContent="در حال بررسی ورود…";
        const proof={login:by("login").value.trim(),password:by("password").value,code,rememberBrowser:by("remember").checked};
        by("password").value="";
        by("code").value="";
        let navigating=false;
        try{
            const response=await fetch("/ui13/organization/signin",{
                method:"POST",credentials:"same-origin",redirect:"error",cache:"no-store",
                headers:{"Content-Type":"application/json"},body:JSON.stringify(proof)
            });
            if(response.status===200){
                // The server contract is exactly one role string. Check the raw shape too:
                // JSON.parse alone silently accepts duplicate keys and escaped aliases.
                const media=response.headers.get("content-type")?.split(";")[0].trim().toLowerCase();
                const body=await response.text();
                const match=media==="application/json"&&body.length<=128
                    ?/^[ \t\r\n]*\{[ \t\r\n]*"role"[ \t\r\n]*:[ \t\r\n]*"(manager|marketer|owner)"[ \t\r\n]*\}[ \t\r\n]*$/.exec(body):null;
                const destination=match?destinations.get(match[1]):undefined;
                if(destination){location.replace(destination);navigating=true;return;}
                message.textContent="نوع حساب به‌صورت خودکار تأیید نشد. از ورودی مخصوص نقش خود استفاده کنید.";
                entrances.open=true;message.focus();return;
            }
            if(response.status===401||response.status===403){
                // 401/403 intentionally does not distinguish invalid credentials from
                // valid factors with multiple eligible roles. Reveal only the same
                // three generic dedicated role links; never infer or disclose eligibility.
                message.textContent="ورود خودکار تأیید نشد. اطلاعات ورود را بررسی کنید یا از ورودی مخصوص نقش خود استفاده کنید.";
                entrances.open=true;
                by("password").focus();return;
            }
            if(response.status===429){
                message.textContent="کمی صبر کنید و دوباره تلاش کنید.";message.focus();return;
            }
            message.textContent="ورود تأیید نشد. برای بررسی نشست می‌توانید از ورودی مخصوص نقش استفاده کنید.";
            entrances.open=true;message.focus();
        }catch{
            message.textContent="ارتباط کامل نشد. برای بررسی نشست می‌توانید از ورودی مخصوص نقش استفاده کنید.";
            entrances.open=true;message.focus();
        }finally{
            proof.password="";proof.code="";
            if(!navigating){submit.disabled=false;reveal.disabled=false;form.setAttribute("aria-busy","false");}
        }
    });
    form.hidden=false;entrances.hidden=false;
}else{
    message.textContent="ورود سازمانی در این محیط فعال نیست.";
}
