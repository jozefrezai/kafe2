// The issued credentials open only one pending enrollment profile, not an
// organizational session. No owner role/branch authority is inferred in the UI.
const api="/api/discovery/cafe-enrollment";
const guid=/^(?!0{8}-0{4}-0{4}-0{4}-0{12}$)[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
const isId=x=>typeof x==="string"&&guid.test(x);
const text=(x,max)=>typeof x==="string"&&x.length<=max;
function element(tag,value){const n=document.createElement(tag);if(value!==undefined)n.textContent=value;return n;}
function input(form,id,label,options){
    const l=element("label",label),i=element(options.multiline?"textarea":"input");
    l.htmlFor=i.id=id;
    i.maxLength=options.max; i.required=options.required===true;
    if(options.min)i.minLength=options.min;
    if(options.type)i.type=options.type;
    if(options.autocomplete)i.autocomplete=options.autocomplete;
    if(options.dir)i.dir=options.dir;
    form.append(l,i);return i;
}
export function attachOwnerInvitation(account,normalForm){
    if(document.body.dataset.role!=="owner"||!account||!normalForm)return ()=>{};
    const details=element("details"), summary=element("summary","ورود با حساب اولیهٔ معرفی‌شده");
    details.id="owner-invitation";
    const note=element("p","اگر بازاریاب برای شما نام کاربری و رمز اولیه تعیین کرده، برای تکمیل پرونده از این بخش استفاده کنید. این حساب هنوز دسترسی کامل مالک یا امکان انتشار ندارد.");
    const status=element("p");status.setAttribute("role","status");
    const signin=element("form");signin.method="post";signin.hidden=true;
    const login=input(signin,"owner-invite-login","نام کاربری اولیه",{max:48,min:4,required:true,autocomplete:"username",dir:"ltr"});
    login.pattern="[A-Za-z][A-Za-z0-9._\\-]{3,47}";
    const password=input(signin,"owner-invite-password","رمز عبور اولیه",{max:128,min:12,required:true,type:"password",autocomplete:"current-password",dir:"ltr"});
    const submit=element("button","ورود به پروندهٔ اولیه");submit.type="submit";signin.append(submit);
    const profile=element("form");profile.method="post";profile.hidden=true;
    const heading=element("h3");profile.append(heading);
    const owner=input(profile,"owner-invite-name","نام مالک",{max:160,min:2,required:true,autocomplete:"name"});
    const phone=input(profile,"owner-invite-phone","شماره تماس",{max:16,min:9,required:true,type:"tel",autocomplete:"tel",dir:"ltr"});
    const description=input(profile,"owner-invite-description","معرفی مجموعه",{max:800,multiline:true});
    const save=element("button","ذخیرهٔ پرونده");save.type="submit";
    const logout=element("button","خروج از حساب اولیه");logout.type="button";logout.className="secondary";
    profile.append(save,logout);
    const identityHost=element("section");identityHost.hidden=true;
    details.append(summary,note,status,signin,profile,identityHost);normalForm.after(details);
    let version=0,controller,branch=null,busy=false,identityDispose,identityGeneration=0;
    const fullSetup=()=>document.body.dataset.pendingOwnerOnboarding==="true";
    function clearIdentity(){
        identityGeneration++;identityDispose?.();identityDispose=undefined;identityHost.replaceChildren();identityHost.hidden=true;
    }
    async function refreshIdentity(savedPhone){
        clearIdentity();if(!fullSetup()||!visible()||!branch)return;
        const g=identityGeneration;
        try{
            const m=await import("/ui13-owner-identity.js");
            if(g!==identityGeneration||!visible()||!branch)return;
            identityDispose=m.mountPendingOwnerIdentity(identityHost,{phone:savedPhone,
                onUnauthorized:()=>{signInMessage("نشست اولیه پایان یافته است. دوباره وارد پرونده شوید.");},
                onComplete:()=>{reset();details.open=false;normalForm.hidden=false;
                    const normalStatus=document.getElementById("portal-status");
                    if(normalStatus)normalStatus.textContent="حساب مالک تکمیل شد. با همان نام کاربری، رمز و کد تازه وارد شوید.";
                }});
        }catch{if(g===identityGeneration&&visible())status.textContent="رابط تکمیل هویت بارگیری نشد.";}
    }
    phone.addEventListener("input",clearIdentity);
    const visible=()=>details.open&&!details.hidden&&account.hidden;
    const current=(n)=>n===version&&visible()&&!controller?.signal.aborted;
    function reset(){
        version++;controller?.abort();controller=undefined;busy=false;branch=null;clearIdentity();
        signin.reset();profile.reset();heading.textContent="";status.textContent="";
        signin.hidden=profile.hidden=true;submit.disabled=save.disabled=logout.disabled=false;
    }
    function begin(){
        controller?.abort();controller=new AbortController();busy=true;
        submit.disabled=save.disabled=logout.disabled=true;
        return ++version;
    }
    function finish(n){if(current(n)){busy=false;submit.disabled=save.disabled=logout.disabled=false;}}
    const get=()=>fetch(api+"/profile",{credentials:"same-origin",mode:"same-origin",redirect:"error",cache:"no-store",signal:controller.signal});
    const post=(route,data={})=>fetch(api+route,{method:"POST",credentials:"same-origin",mode:"same-origin",redirect:"error",
      cache:"no-store",signal:controller.signal,headers:{"Content-Type":"application/json"},body:JSON.stringify(data)});
    function signInMessage(message){
        branch=null;clearIdentity();profile.reset();heading.textContent="";profile.hidden=true;signin.hidden=false;status.textContent=message;
    }
    async function read(n,expected){
        const r=await get(); if(!current(n))return;
        if(r.status===401){signInMessage(expected?"نشست اولیه تأیید نشد. دوباره وارد شوید.":"اطلاعات ورود اولیه را وارد کنید.");return;}
        if(!r.ok)throw Error();
        const d=await r.json();if(!current(n))return;
        if(!isId(d?.branchId)||(expected&&expected!==d.branchId.toLowerCase())||!text(d.cafeName,160)||!d.cafeName.trim()||
           (d.ownerName!==null&&!text(d.ownerName,160))||(d.contactPhone!==null&&!text(d.contactPhone,16))||
           (d.description!==null&&!text(d.description,800)))throw Error();
        branch=d.branchId.toLowerCase();heading.textContent=d.cafeName;owner.value=d.ownerName??"";phone.value=d.contactPhone??"";
        description.value=d.description??"";signin.reset();signin.hidden=true;profile.hidden=false;
        status.textContent="در حال تکمیل پروندهٔ همین مجموعه هستید؛ هنوز منتشر نشده است.";
        void refreshIdentity(d.contactPhone);
    }
    async function open(){
        reset();if(!visible())return;
        const n=begin();status.textContent="در حال بررسی حساب اولیه…";
        try{await read(n);}catch{if(current(n))signInMessage("دریافت پرونده ممکن نشد. دوباره تلاش کنید.");}
        finally{finish(n);}
    }
    signin.addEventListener("submit",async e=>{
        e.preventDefault();if(busy||!visible())return;
        const credentials={login:login.value,password:password.value};password.value="";
        const n=begin();status.textContent="در حال ورود…";
        try{
            const r=await post("/signin",credentials);if(!current(n))return;
            if(r.status===401){signInMessage("نام کاربری یا رمز اولیه معتبر نیست.");return;}
            if(r.status===429){signInMessage("درخواست بیش از حد؛ کمی صبر کنید.");return;}
            if(!r.ok)throw Error();
            const d=await r.json();if(!current(n))return;
            if(!isId(d?.branchId))throw Error();
            await read(n,d.branchId.toLowerCase());
        }catch{if(current(n))signInMessage("ورود اولیه تأیید نشد. دوباره تلاش کنید.");}
        finally{credentials.password="";finish(n);}
    });
    profile.addEventListener("submit",async e=>{
        e.preventDefault();if(busy||!visible()||!branch)return;
        const n=begin();status.textContent="در حال ذخیره…";
        try{
            // The server-bound session, not a client branch ID, selects the draft.
            const r=await post("/profile",{ownerName:owner.value,contactPhone:phone.value,description:description.value});
            if(!current(n))return;
            if(r.status===401){signInMessage("نشست اولیه پایان یافته است.");return;}
            if(!r.ok){status.textContent="ذخیره تأیید نشد. اطلاعات را بررسی کنید.";return;}
            const d=await r.json();if(!current(n))return;
            if(d?.saved!==true)throw Error();
            status.textContent="اطلاعات پرونده ذخیره شد؛ برای انتشار هنوز تأیید لازم است.";
            void refreshIdentity(phone.value);
        }catch{if(current(n))status.textContent="ذخیره تأیید نشد. اطلاعات را بررسی کنید.";}
        finally{finish(n);}
    });
    logout.addEventListener("click",async()=>{
        if(busy||!visible())return;const n=begin();
        try{const r=await post("/logout");if(!current(n))return;
            if(!r.ok)throw Error();signInMessage("از حساب اولیه خارج شدید.");}
        catch{if(current(n))status.textContent="خروج تأیید نشد. دوباره تلاش کنید.";}
        finally{finish(n);}
    });
    details.addEventListener("toggle",()=>{if(visible())void open();else reset();});
    function sync(){
        details.hidden=!account.hidden;
        if(details.hidden){details.open=false;reset();}
    }
    const observer=new MutationObserver(sync);observer.observe(account,{attributes:true,attributeFilter:["hidden"]});
    window.addEventListener("pagehide",reset);
    sync();
    return ()=>{observer.disconnect();window.removeEventListener("pagehide",reset);reset();details.remove();};
}
const account=document.getElementById("portal-account"),normalForm=document.getElementById("portal-form");
attachOwnerInvitation(account,normalForm);
