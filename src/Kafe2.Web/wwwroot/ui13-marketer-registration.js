// Isolated UI candidate. The normal portal must not mount it until the
// pending-owner registration + verified identity SQL acceptance is complete.
const root="/ui13/organization/marketer/registration";
const guid=/^(?!0{8}-0{4}-0{4}-0{4}-0{12}$)[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
const isId=x=>typeof x==="string"&&guid.test(x);
const node=(tag,text)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;return n;};
const makeButton=(text,type="button")=>{const b=node("button",text);b.type=type;return b;};
function appendInput(parent,id,label,options={}){
    const l=node("label",label),i=node("input");l.htmlFor=i.id=id;
    Object.assign(i,options);parent.append(l,i);return i;
}
const digit=s=>s.replace(/[۰-۹٠-٩]/g,c=>String(c.charCodeAt(0)%16)).replace(/٫/g,".").replace(/−/g,"-");
const coord=(s,limit)=>{const clean=digit(s.trim());if(!/^-?\d{1,3}(?:\.\d{1,6})?$/.test(clean))return null;
    const value=Number(clean);return Number.isFinite(value)&&Math.abs(value)<=limit?value:null;};
const safeText=(s,max)=>typeof s==="string"&&s.trim().length>0&&s.length<=max&&!/[\u0000-\u001f\u007f]/.test(s);
export function mountMarketerRegistration(account){
    if(document.body.dataset.role!=="marketer"||!(account instanceof HTMLElement)||account.hidden)return ()=>{};
    const details=node("details"), summary=node("summary","ثبت اولیهٔ کافه"), status=node("p");
    details.id="marketer-registration";status.setAttribute("role","status");
    const help=node("p","پرونده ابتدا خصوصی و در انتظار تکمیل مالک است. رمز اولیه فقط برای پروندهٔ دعوت استفاده می‌شود.");
    const retry=makeButton("دریافت دوبارهٔ شهرها");retry.hidden=true;
    const form=node("form");form.method="post";form.hidden=true;
    const steps=node("div");steps.setAttribute("aria-live","polite");
    const venue=node("fieldset"), identity=node("fieldset"), review=node("fieldset");
    venue.append(node("legend","مشخصات و موقعیت"));identity.append(node("legend","حساب اولیهٔ مالک"));review.append(node("legend","بازبینی و ارسال"));
    const cityLabel=node("label","شهر"),city=node("select");cityLabel.htmlFor=city.id="registration-city";city.required=true;venue.append(cityLabel,city);
    const name=appendInput(venue,"registration-name","نام کافه",{required:true,maxLength:160,autocomplete:"off"});
    const address=appendInput(venue,"registration-address","نشانی",{required:true,maxLength:600,autocomplete:"off"});
    const lat=appendInput(venue,"registration-latitude","عرض جغرافیایی",{required:true,maxLength:14,inputMode:"decimal",dir:"ltr"});
    const lon=appendInput(venue,"registration-longitude","طول جغرافیایی",{required:true,maxLength:14,inputMode:"decimal",dir:"ltr"});
    const map=makeButton("انتخاب موقعیت روی نقشه");map.setAttribute("aria-haspopup","dialog");venue.append(map);
    const manual=node("p","اگر نقشه یا نشانی خودکار در دسترس نبود، مختصات و نشانی را دستی وارد کنید.");venue.append(manual);
    const next=makeButton("مرحلهٔ بعد");venue.append(next);
    const login=appendInput(identity,"registration-login","نام کاربری اولیه",{required:true,minLength:4,maxLength:48,dir:"ltr",autocomplete:"off"});
    login.pattern="[A-Za-z][A-Za-z0-9._\\-]{3,47}";
    const password=appendInput(identity,"registration-password","رمز عبور اولیه",{required:true,minLength:12,maxLength:128,type:"password",dir:"ltr",autocomplete:"new-password"});
    const back=makeButton("بازگشت"), nextReview=makeButton("بازبینی");identity.append(back,nextReview);
    const description=node("p"), checkLabel=node("label"),check=node("input");check.type="checkbox";checkLabel.append(check," اطلاعات و ایجاد پروندهٔ خصوصی را تأیید می‌کنم.");
    const reviewBack=makeButton("ویرایش مشخصات"),send=makeButton("ثبت و صدور حساب اولیه","submit");
    const retryLabel=node("label","برای تلاش دوباره، همان رمز اولیه را وارد کنید");
    const retrySecret=node("input");retrySecret.type="password";retrySecret.autocomplete="new-password";retrySecret.maxLength=128;
    retryLabel.htmlFor=retrySecret.id="registration-retry-password";retryLabel.hidden=retrySecret.hidden=true;
    review.append(description,checkLabel,reviewBack,retryLabel,retrySecret,send);
    form.append(steps,venue,identity,review);details.append(summary,help,status,retry,form);account.append(details);
    const dialog=node("dialog"),title=node("h3","انتخاب موقعیت"),mapHost=node("div"),mapStatus=node("p");
    title.id="registration-map-title";dialog.setAttribute("aria-labelledby",title.id);mapHost.className="neighborhood-map-host";
    const apply=makeButton("تأیید موقعیت"),cancel=makeButton("انصراف");apply.disabled=true;dialog.append(title,mapHost,mapStatus,apply,cancel);details.append(dialog);
    let cities=new Map(),active=true,busy=false,mapPoint,mapAbort,requestAbort,currentStep=1,requestId=null,locked=null,generation=0;
    let invalidVenueField,invalidVenueMessage;
    const visible=()=>active&&details.open&&!account.hidden;
    function setStep(s){
        currentStep=s;venue.hidden=s!==1;identity.hidden=s!==2;review.hidden=s!==3;
        for(const [i,panel] of [venue,identity,review].entries())panel.disabled=i!==s-1;
        steps.textContent="مرحلهٔ "+new Intl.NumberFormat("fa-IR").format(s)+" از ۳";
    }
    function clear(){
        clearVenueError();
        generation++;requestAbort?.abort();mapAbort?.abort();if(dialog.open)dialog.close();
        form.reset();description.textContent="";password.value=retrySecret.value="";locked=null;requestId=null;busy=false;
        cities.clear();city.replaceChildren();form.hidden=true;retry.hidden=true;status.textContent="";
        setStep(1);reviewBack.disabled=false;check.disabled=send.disabled=false;retryLabel.hidden=retrySecret.hidden=true;
    }
    function api(path,options={}){
        return fetch(root+path,{cache:"no-store",credentials:"same-origin",mode:"same-origin",redirect:"error",...options});
    }
    async function load(){
        clear();if(!visible())return;const g=++generation;requestAbort=new AbortController();
        status.textContent="در حال دریافت شهرهای مجاز…";retry.hidden=true;
        try{
            const r=await api("/cities",{signal:requestAbort.signal});if(g!==generation||!visible())return;
            if(r.status===401||r.status===403){status.textContent="اجازهٔ ثبت کافه یا نشست معتبر ندارید.";return;}
            if(!r.ok)throw Error();
            const d=await r.json();if(g!==generation||!visible())return;
            if(!Array.isArray(d?.cities)||d.cities.length>100||typeof d.truncated!=="boolean")throw Error();
            const options=[];
            for(const item of d.cities){
                if(!isId(item?.id)||!safeText(item.name,100)||cities.has(item.id.toLowerCase()))throw Error();
                const id=item.id.toLowerCase(),o=node("option",item.name);o.value=id;cities.set(id,item.name);options.push(o);
            }
            if(!cities.size){status.textContent="برای این حساب شهر مجازی ثبت نشده است.";return;}
            const empty=node("option","شهر را انتخاب کنید");empty.value="";city.replaceChildren(empty,...options);
            form.hidden=false;status.textContent=d.truncated?"۱۰۰ شهر اول نمایش داده شده‌اند.":"شهر مجاز و مشخصات کافه را وارد کنید.";
        }catch{if(g===generation&&visible()){form.hidden=true;cities.clear();status.textContent="دریافت شهرها ممکن نشد.";retry.hidden=false;}}
    }
    function detailsValue(){
        const latitude=coord(lat.value,90),longitude=coord(lon.value,180);
        if(!cities.has(city.value)||!safeText(name.value,160)||!safeText(address.value,600)||latitude===null||longitude===null)return null;
        return {cityId:city.value,name:name.value.trim(),address:address.value.trim(),latitude,longitude};
    }
    function credentialsValid(secret){
        return /^[A-Za-z][A-Za-z0-9._-]{3,47}$/.test(login.value)&&secret.length>=12&&secret.length<=128&&
            !/[\u0000-\u001f\u007f\ud800-\udfff]/.test(secret)&&secret.trim().length>0;
    }
    function clearVenueError(){
        if(invalidVenueField){invalidVenueField.removeAttribute("aria-invalid");invalidVenueField=undefined;}
        invalidVenueMessage=undefined;
    }
    function clearOwnVenueFeedback(){
        const message=invalidVenueMessage;clearVenueError();
        if(message&&status.textContent===message)status.textContent="";
    }
    function explainVenueError(){
        clearVenueError();
        const issue=[
            [city,!cities.has(city.value),"یک شهر مجاز انتخاب کنید."],
            [name,!safeText(name.value,160),"نام کافه را با حداکثر ۱۶۰ نویسهٔ معتبر وارد کنید."],
            [address,!safeText(address.value,600),"نشانی را با حداکثر ۶۰۰ نویسهٔ معتبر وارد کنید."],
            [lat,coord(lat.value,90)===null,"عرض جغرافیایی معتبر از منفی ۹۰ تا ۹۰، با حداکثر شش رقم اعشار وارد کنید."],
            [lon,coord(lon.value,180)===null,"طول جغرافیایی معتبر از منفی ۱۸۰ تا ۱۸۰، با حداکثر شش رقم اعشار وارد کنید."]
        ].find(([,invalid])=>invalid);
        if(!issue){status.textContent="شهر، نام، نشانی و مختصات معتبر را کامل کنید.";return;}
        invalidVenueField=issue[0];invalidVenueField.setAttribute("aria-invalid","true");
        invalidVenueMessage=issue[2];status.textContent=invalidVenueMessage;invalidVenueField.focus();
    }
    for(const field of [city,name,address,lat,lon]){
        field.addEventListener(field===city?"change":"input",()=>{
            if(invalidVenueField===field)clearOwnVenueFeedback();
        });
    }
    next.onclick=()=>{if(!visible())return;const d=detailsValue();if(!d){explainVenueError();return;}
        clearVenueError();setStep(2);status.textContent="اطلاعات حساب اولیهٔ مالک را وارد کنید.";login.focus();};
    back.onclick=()=>{password.value="";setStep(1);name.focus();};
    nextReview.onclick=()=>{
        if(!visible()||!detailsValue()||!credentialsValid(password.value)){status.textContent="نام کاربری و رمز اولیهٔ معتبر (حداقل ۱۲ نویسه) وارد کنید.";return;}
        const d=detailsValue();description.textContent=d.name+" · "+cities.get(d.cityId)+" · "+d.address+" · "+d.latitude+"، "+d.longitude+" · نام کاربری "+login.value;
        setStep(3);check.checked=false;status.textContent="پرونده تا تکمیل مالک و تأیید مدیر منتشر نمی‌شود.";check.focus();
    };
    reviewBack.onclick=()=>{if(locked||busy)return;description.textContent="";password.value="";requestId=null;setStep(1);name.focus();};
    retry.onclick=()=>void load();
    map.onclick=()=>{
        if(!visible()||cities.get(city.value)!=="بوشهر"||!window.KafeNeighborhoodMap){
            status.textContent="نقشهٔ محلی این شهر در دسترس نیست؛ مختصات را دستی وارد کنید.";lat.focus();return;}
        mapAbort?.abort();mapAbort=new AbortController();const ticket=mapAbort;mapPoint=null;apply.disabled=true;
        mapStatus.textContent="نقطه را انتخاب و تأیید کنید.";mapHost.replaceChildren();dialog.showModal();
        void window.KafeNeighborhoodMap.render(mapHost,ticket.signal,p=>{
            if(ticket!==mapAbort||ticket.signal.aborted||!dialog.open)return;mapPoint=p;apply.disabled=false;
            mapStatus.textContent="مختصات انتخاب شد؛ برای انتقال به فرم تأیید کنید.";
        });
    };
    apply.onclick=()=>{
        if(!mapPoint||!dialog.open)return;
        lat.value=mapPoint.latitude.toFixed(6);lon.value=mapPoint.longitude.toFixed(6);
        dialog.close();
        status.textContent=address.value.trim()
            ?"مختصات انتخاب‌شده به فرم منتقل شد؛ نشانی تغییر نکرد. درستی نشانی را بررسی کنید."
            :"مختصات انتخاب‌شده به فرم منتقل شد؛ نشانی را دستی وارد کنید.";
        map.focus();
    };
    cancel.onclick=()=>{dialog.close();map.focus();};
    dialog.addEventListener("close",()=>{
        mapAbort?.abort();mapPoint=null;mapHost.replaceChildren();apply.disabled=true;
        if((invalidVenueField===lat&&coord(lat.value,90)!==null)||(invalidVenueField===lon&&coord(lon.value,180)!==null)){
            clearOwnVenueFeedback();
        }
    });
    form.addEventListener("submit",async e=>{
        e.preventDefault();if(!visible()||busy||currentStep!==3||!check.checked)return;
        const secret=locked?retrySecret.value:password.value;
        if(!credentialsValid(secret)){status.textContent="همان رمز اولیه را وارد کنید.";return;}
        const values=locked??{...detailsValue(),ownerLogin:login.value};
        if(!values.cityId)return;
        requestId??=crypto.randomUUID();locked=values;password.value=retrySecret.value="";
        busy=true;send.disabled=reviewBack.disabled=check.disabled=true;const g=++generation;
        requestAbort?.abort();requestAbort=new AbortController();status.textContent="در حال ثبت…";
        try{
            const r=await api("",{method:"POST",headers:{"Content-Type":"application/json"},signal:requestAbort.signal,
                body:JSON.stringify({requestId,...values,ownerPassword:secret})});
            if(g!==generation||!visible())return;
            if(r.status===401||r.status===403){clear();status.textContent="نشست یا مجوز ثبت معتبر نیست.";return;}
            if(!r.ok)throw Error(r.status===409?"conflict":"unconfirmed");
            const d=await r.json();if(g!==generation||!visible())return;
            if(!isId(d?.branchId)||d.state!=="pending"||typeof d.replay!=="boolean")throw Error("unconfirmed");
            clear();status.textContent="پروندهٔ اولیه ثبت شد؛ در انتظار تکمیل مالک و تأیید مدیر است.";
        }catch(err){
            if(g!==generation||!visible())return;
            status.textContent=err.message==="conflict"?"تداخل در ثبت. پیش از تلاش مجدد همان پرونده را بررسی کنید.":
                "ثبت تأیید نشد. برای تلاش دوباره همان درخواست و رمز اولیه را وارد کنید.";
            retryLabel.hidden=retrySecret.hidden=false;retrySecret.focus();check.disabled=false;send.disabled=false;
        }finally{if(g===generation)busy=false;}
    });
    details.addEventListener("toggle",()=>{if(visible())void load();else clear();});
    const observer=new MutationObserver(()=>{if(account.hidden){details.open=false;clear();}});
    observer.observe(account,{attributes:true,attributeFilter:["hidden"]});
    window.addEventListener("pagehide",clear);
    return ()=>{active=false;observer.disconnect();window.removeEventListener("pagehide",clear);clear();details.remove();};
}

// No automatic mounting until the server explicitly marks the release gate.
const registrationAccount=document.getElementById("portal-account");
if(document.body.dataset.role==="marketer"&&document.body.dataset.pendingOwnerOnboarding==="true"&&registrationAccount){
    let dispose;
    const sync=()=>{
        if(registrationAccount.hidden){dispose?.();dispose=undefined;}
        else dispose??=mountMarketerRegistration(registrationAccount);
    };
    new MutationObserver(sync).observe(registrationAccount,{attributes:true,attributeFilter:["hidden"]});
    window.addEventListener("pagehide",()=>{dispose?.();dispose=undefined;});
    window.addEventListener("pageshow",sync);sync();
}
