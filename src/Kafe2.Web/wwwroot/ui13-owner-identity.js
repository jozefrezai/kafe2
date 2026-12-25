// Mounted only within a verified pending invitation after profile save and
// after the server-side release gate is explicitly accepted. Never persists
// an OTP, initial password, TOTP key or user/branch identity in browser storage.
const api="/api/discovery/cafe-enrollment";
const id=/^(?!0{8}-0{4}-0{4}-0{4}-0{12}$)[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
const digits=s=>s.replace(/[۰-۹٠-٩]/g,c=>String(c.charCodeAt(0)%16));
function canonical(s){let value=digits((s??"").trim());if(/^09[0-9]{9}$/.test(value))value="+98"+value.slice(1);
    return /^\+[1-9][0-9]{8,14}$/.test(value)?value:null;}
const node=(tag,text)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;return n;};
const button=(text,type="button")=>{const b=node("button",text);b.type=type;return b;};
function field(form,name,label,options={}){
    const l=node("label",label),i=node("input");l.htmlFor=i.id="owner-identity-"+name;Object.assign(i,options);form.append(l,i);return i;
}
export function mountPendingOwnerIdentity(host,{phone,profileEvidence,isCurrent,onComplete,onUnauthorized,onVisibilityLost}={}){
    if(!(host instanceof HTMLElement)||document.body.dataset.role!=="owner"||
        typeof profileEvidence!=="string"||profileEvidence.length<1||profileEvidence.length>512||/[^A-Za-z0-9_-]/.test(profileEvidence)||
        typeof isCurrent!=="function"||!isCurrent()||document.hidden)return ()=>{};
    const mobile=canonical(phone),panel=node("section"),title=node("h3","تکمیل هویت و فعال‌سازی ورود مالک");
    const help=node("p","پس از تأیید شمارهٔ تماس و برنامهٔ احراز هویت، با همان نام کاربری و رمز اولیه وارد پنل مالک می‌شوید. تأیید مالک به معنی انتشار عمومی کافه نیست.");
    const status=node("p");status.setAttribute("role","status");
    const challengeButton=button("ارسال کد تأیید شماره");
    const phoneForm=node("form");phoneForm.method="post";phoneForm.hidden=true;
    const otp=field(phoneForm,"phone-code","کد پیامک",{required:true,minLength:6,maxLength:6,dir:"ltr",inputMode:"numeric",autocomplete:"one-time-code"});
    const verifyButton=button("تأیید کد پیامک","submit");phoneForm.append(verifyButton);
    const begin=button("فعال‌سازی برنامهٔ احراز هویت");begin.hidden=true;
    const pairing=node("section");pairing.hidden=true;
    const label=node("p","کلید زیر را فقط در برنامهٔ احراز هویت خود وارد کنید؛ آن را برای شخص دیگری نفرستید.");
    const key=node("bdi");key.id="owner-identity-pairing-key";key.dir="ltr";
    const finishForm=node("form");finishForm.method="post";
    const login=field(finishForm,"login","همان نام کاربری اولیه",{required:true,minLength:4,maxLength:48,dir:"ltr",autocomplete:"username"});
    const password=field(finishForm,"password","همان رمز عبور اولیه",{required:true,minLength:12,maxLength:128,dir:"ltr",type:"password",autocomplete:"current-password"});
    const code=field(finishForm,"totp","کد برنامهٔ احراز هویت",{required:true,minLength:6,maxLength:6,dir:"ltr",inputMode:"numeric",autocomplete:"one-time-code"});
    const checkLabel=node("label"),check=node("input");check.type="checkbox";check.required=true;
    checkLabel.append(check," مالکیت این پرونده و تکمیل حساب را تأیید می‌کنم.");
    const finishButton=button("تأیید مالکیت و تکمیل حساب","submit");finishForm.append(checkLabel,finishButton);
    pairing.append(label,key,finishForm);panel.append(title,help,status,challengeButton,phoneForm,begin,pairing);
    host.replaceChildren(panel);host.hidden=false;
    let active=true,busy=false,generation=0,controller,challengeId=null,enrollmentId=null,displayedEvidence=profileEvidence;
    const ready=()=>{
        if(!active)return false;
        if(!displayedEvidence||!isCurrent()||document.hidden){dispose();return false;}
        return true;
    };
    const live=g=>ready()&&g===generation&&!controller?.signal.aborted;
    function clearPair(){
        pairing.hidden=true;key.textContent="";finishForm.reset();enrollmentId=null;
    }
    function reset(message){
        controller?.abort();generation++;busy=false;challengeId=null;phoneForm.reset();phoneForm.hidden=true;begin.hidden=true;
        clearPair();challengeButton.hidden=false;challengeButton.textContent="ارسال کد تأیید شماره";challengeButton.disabled=!mobile;verifyButton.disabled=finishButton.disabled=begin.disabled=false;
        status.textContent=message;
    }
    if(!mobile){reset("شمارهٔ تماس باید در پرونده به‌صورت معتبر ذخیره شود.");}
    function start(){
        controller?.abort();controller=new AbortController();busy=true;
        challengeButton.disabled=verifyButton.disabled=begin.disabled=finishButton.disabled=true;
        return ++generation;
    }
    function finish(g){
        if(!live(g))return;
        busy=false;challengeButton.disabled=!mobile;verifyButton.disabled=begin.disabled=finishButton.disabled=false;
    }
    const post=(route,data)=>fetch(api+route,{method:"POST",cache:"no-store",credentials:"same-origin",mode:"same-origin",redirect:"error",
        signal:controller.signal,headers:{"Content-Type":"application/json"},body:JSON.stringify({...data,profileEvidence:displayedEvidence})});
    function denied(g,message="نشست اولیه پایان یافته است. دوباره وارد پرونده شوید."){
        if(!live(g))return;reset(message);
        displayedEvidence=null;challengeButton.disabled=true;onUnauthorized?.(message);
    }
    async function staleContext(r,g){
        if(r.status!==409)return false;
        let body;try{body=await r.json();}catch{}
        if(!live(g))return true;
        if(body?.error!=="profile_context_changed")return false;
        denied(g,"نشست این پرونده تغییر کرده است. دوباره وارد پرونده شوید.");
        return true;
    }
    challengeButton.onclick=async()=>{
        if(!ready()||busy||!mobile)return;
        clearPair();begin.hidden=true;phoneForm.hidden=true;challengeId=null;phoneForm.reset();
        const g=start();status.textContent="در حال درخواست کد…";
        try{
            const r=await post("/phone/challenge",{phone:mobile});if(!live(g))return;
            if(r.status===401){denied(g);return;}
            if(await staleContext(r,g)||!live(g))return;if(r.status===429){status.textContent="برای درخواست مجدد کمی صبر کنید.";return;}
            if(!r.ok)throw Error();
            const d=await r.json();if(!live(g))return;if(typeof d?.challengeId!=="string"||!id.test(d.challengeId))throw Error();
            challengeId=d.challengeId;phoneForm.hidden=false;challengeButton.textContent="درخواست کد تازه";
            status.textContent="کد پیامک را وارد کنید.";
        }catch{if(live(g))status.textContent="ارسال کد تأیید نشد. دوباره تلاش کنید.";}
        finally{finish(g);}
    };
    phoneForm.onsubmit=async e=>{
        e.preventDefault();if(!ready()||busy||!challengeId)return;const value=digits(otp.value.trim());otp.value="";
        if(!/^[0-9]{6}$/.test(value)){status.textContent="کد باید شش رقم باشد.";return;}
        const g=start();status.textContent="در حال بررسی کد…";
        try{
            const r=await post("/phone/verify",{phone:mobile,challengeId,code:value});if(!live(g))return;
            if(r.status===401){denied(g);return;}
            if(await staleContext(r,g)||!live(g))return;
            if(r.status!==204){status.textContent="کد تأیید نشد. کد را بررسی کنید.";return;}
            phoneForm.hidden=true;challengeButton.hidden=true;begin.hidden=false;status.textContent="شماره تأیید شد. احراز هویت را فعال کنید.";
        }catch{if(live(g))status.textContent="تأیید شماره کامل نشد. دوباره تلاش کنید.";}
        finally{finish(g);}
    };
    begin.onclick=async()=>{
        if(!ready()||busy||!challengeId)return;const g=start();status.textContent="در حال آماده‌سازی کلید احراز هویت…";
        try{
            const r=await post("/mfa/begin",{challengeId});if(!live(g))return;
            if(r.status===401){denied(g);return;}
            if(await staleContext(r,g)||!live(g))return;
            if(r.status===409||r.status===429){reset("کلید قبلی یا کد تأیید منقضی/مصرف شده است. در صورت نیاز پس از چند دقیقه دوباره کد بگیرید.");return;}
            if(!r.ok)throw Error();
            const d=await r.json();if(!live(g))return;
            if(typeof d?.enrollmentId!=="string"||!id.test(d.enrollmentId)||typeof d.pairingKey!=="string"||!/^([A-Z2-7]{32})$/.test(d.pairingKey))throw Error();
            enrollmentId=d.enrollmentId;key.textContent=d.pairingKey;pairing.hidden=false;begin.hidden=true;
            status.textContent="کلید را در برنامهٔ احراز هویت وارد کنید، سپس کد تازه و اطلاعات اولیه را ثبت کنید.";
        }catch{if(live(g)){clearPair();status.textContent="کلید تأیید نشد. اگر کلید صادر شده، برای درخواست تازه باید منتظر انقضا بمانید.";}
        }finally{finish(g);}
    };
    finishForm.onsubmit=async e=>{
        e.preventDefault();if(!ready()||busy||!enrollmentId||!check.checked)return;
        const loginValue=login.value,passwordValue=password.value,otpValue=digits(code.value.trim());password.value=code.value="";
        if(!/^[A-Za-z][A-Za-z0-9._-]{3,47}$/.test(loginValue)||passwordValue.length<12||passwordValue.length>128||!/^\d{6}$/.test(otpValue)){
            status.textContent="نام کاربری، رمز اولیه و کد شش‌رقمی را بررسی کنید.";return;}
        const g=start();status.textContent="در حال تکمیل حساب…";
        try{
            const r=await post("/mfa/complete",{enrollmentId,login:loginValue,password:passwordValue,code:otpValue,acceptOwner:true});
            if(!live(g))return;
            if(r.status===401){denied(g);return;}
            if(await staleContext(r,g)||!live(g))return;
            if(r.status===409){reset("درخواست تکمیل معتبر نیست یا منقضی شده. بررسی شماره را از نو انجام دهید.");return;}
            if(r.status!==204){status.textContent="تکمیل حساب تأیید نشد؛ همان اطلاعات اولیه و کد تازه را وارد کنید.";return;}
            reset("حساب مالک تکمیل شد. اکنون از ورودی اصلی با همان نام کاربری، رمز و کد تازه وارد شوید.");
            challengeButton.disabled=true;onComplete?.();
        }catch{if(live(g))status.textContent="تکمیل حساب تأیید نشد؛ وضعیت را بررسی کنید و دوباره تلاش کنید.";}
        finally{finish(g);}
    };
    function dispose(){
        if(!active)return;active=false;displayedEvidence=null;controller?.abort();clearPair();phoneForm.reset();host.replaceChildren();host.hidden=true;
        document.removeEventListener("visibilitychange",visibility);window.removeEventListener("pagehide",dispose);
    }
    function visibility(){if(document.hidden&&active){dispose();onVisibilityLost?.();}}
    document.addEventListener("visibilitychange",visibility);
    window.addEventListener("pagehide",dispose,{once:true});
    return dispose;
}
