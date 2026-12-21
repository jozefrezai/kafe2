"use strict";
const form=document.querySelector("form");
const by=id=>document.getElementById(id);
const message=by("status");
const destinations=new Map([["manager","/admin/login"],["marketer","/marketer/login"],["owner","/owner/login"]]);
if(document.body.dataset.ready==="true" && location.protocol==="https:"){
    const submit=form.querySelector("button");
    form.addEventListener("submit",async event=>{
        event.preventDefault();
        if(submit.disabled)return;
        const code=by("code").value.replace(/[۰-۹٠-٩]/g,d=>String(d.charCodeAt(0)&15));
        if(!/^[0-9]{6}$/.test(code)){
            message.textContent="کد شش‌رقمی را وارد کنید.";
            by("code").focus();
            return;
        }
        submit.disabled=true;
        message.textContent="در حال بررسی ورود…";
        const proof={login:by("login").value.trim(),password:by("password").value,code,rememberBrowser:by("remember").checked};
        by("password").value="";
        by("code").value="";
        try{
            const response=await fetch("/ui13/organization/signin",{
                method:"POST",credentials:"same-origin",redirect:"error",cache:"no-store",
                headers:{"Content-Type":"application/json"},body:JSON.stringify(proof)
            });
            if(response.status===200){
                const destination=destinations.get((await response.json()).role);
                if(destination){location.replace(destination);return;}
            }
            message.textContent=response.status===429?"کمی صبر کنید و دوباره تلاش کنید.":"ورود انجام نشد. اطلاعات ورود را بررسی کنید.";
        }catch{
            message.textContent="ارتباط برقرار نشد. دوباره تلاش کنید.";
        }
        submit.disabled=false;
        by("password").focus();
    });
    form.hidden=false;
}else{
    message.textContent="ورود سازمانی در این محیط فعال نیست.";
}
